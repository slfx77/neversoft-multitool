// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Operations;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>
///     The Audio view's conversion, run for the checked audio files (<see cref="FilesExtractionRules.Split" />): the
///     files the Audio view's scans listed (<see cref="FilesAudioExport.AdmitAsync" />) are converted to WAV in turn by
///     the same operation (<see cref="AudioConverterTabConversionOperation" />), under the stems its planner gave its
///     checked rows, with that view's window progress. A bank writes each of its sounds, a file of several channels
///     each channel. Each file's outcome goes to the Extract's results (<see cref="FilesExtractionResults" />), which
///     end the Extract with one summary for all its parts. A conversion takes the leases of its files, which the page
///     holds from the moment Extract is pressed, and keeps them until it drains, so it runs to the end after Explore
///     replaces the source; a marked input whose cleanup failed is retired before those leases are released, as the
///     Audio view retired it before its source.
/// </summary>
/// <remarks>
///     Use on the UI thread. One conversion runs at a time. It shares the page's bar and text with the other parts;
///     the page runs them one after the other.
/// </remarks>
internal sealed class FilesAudioExtraction : IAsyncDisposable
{
    private static readonly RetainedWorkflowOperationMessages InputMessages = new(
        "No audio conversion action owns input retirement.",
        "The audio conversion action has already drained.",
        "Audio conversion input preparation failed.",
        "Audio conversion and cleanup failed.",
        "Audio conversion cleanup reporting failed.",
        "Audio conversion input retirement failed again.",
        "Audio conversion retirement failed.");

    private readonly SequentialOperation<AudioConverterTabConversionInput, AudioConvertResult> _batch =
        new(new AudioConverterTabConversionOperation());

    private readonly RetainedWorkflowOperation _inputs;
    private readonly ExclusiveWorkflowOperation _operation;
    private readonly ProgressBar _progress;
    private readonly TextBlock _statusText;
    private CancellationTokenSource? _cts;
    private bool _disposed;
    private NativeExportJobStatus? _jobStatus;
    private long? _presented;
    private Exception? _reportedInputFailure;
    private FilesExtractionResults? _results;
    private long _revision;

    /// <summary>Connects the page's progress bar and status text; nothing runs until <see cref="RunAsync" />.</summary>
    /// <param name="progress">The page's progress bar.</param>
    /// <param name="statusText">The text under it.</param>
    /// <param name="changed">Refreshes Extract and Cancel when a conversion starts or ends.</param>
    internal FilesAudioExtraction(ProgressBar progress, TextBlock statusText, Action changed)
    {
        _progress = progress;
        _statusText = statusText;
        _operation = new ExclusiveWorkflowOperation(changed, changed, error =>
        {
            Trace.TraceError("Audio conversion failed: {0}", error);
            _results?.Fault("Status.AudioConversionFailed", error.Message);
        });
        _inputs = RetainedWorkflowOperation.CreateBatchProjected(AudioSourceInput.GetRetirement, static () => { },
            error => _reportedInputFailure = error, () => _cts?.Cancel(), InputMessages);
    }

    /// <summary>Whether a conversion runs.</summary>
    internal bool IsBusy => _operation.IsBusy;

    /// <summary>Uses the window's language for the progress text, once.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization)
    {
        if (!_disposed && _jobStatus is null)
        {
            _jobStatus = new NativeExportJobStatus(_progress, _statusText, localization);
        }
    }

    /// <summary>
    ///     Starts a conversion unless one runs; its progress goes to the pane's lasting status while it is the newest,
    ///     each file's outcome to the Extract's results. It takes the leases: they go after it drains, or at once if
    ///     refused.
    /// </summary>
    /// <param name="export">The planned conversion.</param>
    /// <param name="leases">The leases of every file of the conversion, held by the caller until now.</param>
    /// <param name="paneStatus">The pane's first status, which outlives the source.</param>
    /// <param name="shown">
    ///     Whether the source the conversion was planned for is still the one the page shows. It is asked as the
    ///     conversion starts: one that starts after another source was opened runs without the page's bar and text.
    /// </param>
    /// <param name="results">The Extract's results, which each file and a failure of the conversion go to.</param>
    /// <returns>Completion after the conversion and its presentation settle.</returns>
    internal async Task RunAsync(FilesAudioExport export, BrowseLeaseSet leases,
        ScopedWindowWorkflowServices paneStatus, Func<bool> shown, FilesExtractionResults results)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(leases);
        ArgumentNullException.ThrowIfNull(paneStatus);
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(results);
        var started = false;
        if (!_disposed && !_operation.IsBusy)
        {
            var revision = ++_revision;
            var status = paneStatus.WithStatusAuthority(() => !_disposed && revision == _revision,
                token: CancellationToken.None);
            _results = results;
            await _operation.RunAsync(async () =>
            {
                started = true;
                await ConvertAsync(export, leases, status, revision, shown, results);
            });
        }

        if (!started)
        {
            // Refused: nothing reads the files, so their leases go now.
            await leases.DisposeAsync();
        }
    }

    /// <summary>Asks the running conversion to stop; its current file stops, the outputs so far remain.</summary>
    internal void Cancel() => _cts?.Cancel();

    /// <summary>
    ///     Hides the progress of the source being replaced without stopping its conversion, then retries any audio
    ///     input whose cleanup failed earlier.
    /// </summary>
    /// <returns>Completion after the retry.</returns>
    internal async Task ResetAsync()
    {
        _presented = null;
        List<Exception> failures = [];
        try
        {
            _jobStatus?.Clear();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        if (!_disposed)
        {
            _statusText.Visibility = Visibility.Collapsed;
        }

        try
        {
            await _inputs.RetryRetainedInputsAsync();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("Audio conversion presentation could not be cleared.", failures);
        }
    }

    /// <summary>Cancels and drains the conversion, then retires inputs and progress; failures go together.</summary>
    /// <returns>Completion after every owner was visited.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        List<Exception> failures = [];
        try
        {
            if (_cts is { } running)
            {
                await running.CancelAsync();
            }
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        foreach (var step in new Func<ValueTask>[] { _operation.DisposeAsync, _inputs.DisposeAsync })
        {
            try
            {
                await step();
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }

        try
        {
            _jobStatus?.Dispose();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("The Files audio conversion could not be retired.", failures);
        }
    }

    /// <summary>Runs the conversion under the retained input owner, which takes the leases.</summary>
    /// <param name="export">The planned conversion.</param>
    /// <param name="leases">The files' leases, released here when they were not handed over.</param>
    /// <param name="status">This conversion's status authority.</param>
    /// <param name="revision">This conversion's admission.</param>
    /// <param name="shown">Whether its source is still the one the page shows.</param>
    /// <param name="results">The Extract's results.</param>
    /// <returns>Completion after the conversion settled.</returns>
    private async Task ConvertAsync(FilesAudioExport export, BrowseLeaseSet leases,
        ScopedWindowWorkflowServices status, long revision, Func<bool> shown, FilesExtractionResults results)
    {
        var handedOver = false;
        try
        {
            await RunHeldAsync(export, leases, status, revision, shown, results, () => handedOver = true);
        }
        finally
        {
            if (!handedOver)
            {
                await leases.DisposeAsync();
            }
        }
    }

    /// <summary>
    ///     Hands the leases to the retained input owner, runs the admitted files in turn and shows the outcome, as the
    ///     Audio view's conversion did for its checked rows.
    /// </summary>
    /// <param name="export">The planned conversion.</param>
    /// <param name="leases">The files' leases.</param>
    /// <param name="status">This conversion's status authority.</param>
    /// <param name="revision">This conversion's admission.</param>
    /// <param name="shown">Whether its source is still the one the page shows; asked once, as the files start.</param>
    /// <param name="results">The Extract's results, which each file goes to as it ends.</param>
    /// <param name="handedOver">Called when the input owner has taken the leases.</param>
    /// <returns>Completion after the conversion and its presentation settled.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "MediaInputLease.Own takes the lease set; the retained operation releases it after the drain.")]
    private async Task RunHeldAsync(FilesAudioExport export, BrowseLeaseSet leases,
        ScopedWindowWorkflowServices status, long revision, Func<bool> shown, FilesExtractionResults results,
        Action handedOver)
    {
        await _inputs.RetryRetainedInputsAsync();
        if (_disposed || _jobStatus is not { } jobStatus)
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        var token = cts.Token;
        var total = export.Count;
        var workerStarted = false;
        var processed = 0;
        var written = 0;
        long nativeRevision = 0;
        Exception? operationFailure = null;
        List<Exception> presentationFailures = [];
        _reportedInputFailure = null;
        await _inputs.RunAsync(() =>
        {
            // Called on this thread before the action yields; from here the input owner releases the leases.
            handedOver();
            return MediaInputLease.Own(leases);
        }, async () =>
        {
            var captureInputFailure = _inputs.CaptureInputFailure();
            if (_disposed)
            {
                return;
            }

            workerStarted = true;
            // Started after the person opened another source: the window status and progress still follow it.
            _presented = shown() ? revision : null;
            using var scope = status.BeginProgressResource("Progress.AudioConverting");
            try
            {
                _cts = cts;
                nativeRevision = jobStatus.Begin(total, presentationFailures.Add);
                try
                {
                    if (CanPresent(revision))
                    {
                        _statusText.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        // A source change reentered meanwhile; the accepted conversion keeps its leases.
                        jobStatus.Clear();
                    }
                }
                catch (Exception error)
                {
                    presentationFailures.Add(error);
                }

                var batch = export.CreateBatch(captureInputFailure);
                var request = new SequentialOperationRequest<AudioConverterTabConversionInput, AudioConvertResult>(
                    Enumerable.Range(0, export.Count).Select(index =>
                        new AudioConverterTabConversionInput(batch, index, static () => { })),
                    completed: item =>
                    {
                        var done = Interlocked.Increment(ref processed);
                        var path = export.PathOf(item.Input.Index); // the file's tree path, or its sound's
                        if (item.Result is { Success: true, Skipped: false })
                        {
                            Interlocked.Increment(ref written);
                            results.Written(path);
                        }
                        else
                        {
                            // A file passed over as not its extension's format says why, as the Audio view did.
                            var reason = item.Result.ErrorMessage ?? item.Result.Notice;
                            Trace.TraceError("Audio conversion failed for {0}: {1}", path, reason);
                            results.Failed(path, reason);
                        }

                        scope.Report(done, total);
                        jobStatus.Report(nativeRevision, done);
                    });
                await _batch.ExecuteAsync(request, token);
            }
            catch (OperationCanceledException error) when (token.IsCancellationRequested)
            {
                // Completed outputs remain; the leases are released after the current file stopped.
                captureInputFailure(error);
            }
            catch (Exception error)
            {
                captureInputFailure(error);
                operationFailure = error;
            }
            finally
            {
                if (ReferenceEquals(_cts, cts))
                {
                    _cts = null;
                }
            }
        });
        var inputFailure = _reportedInputFailure;
        _reportedInputFailure = null;
        if (inputFailure is not null)
        {
            operationFailure = operationFailure is null
                ? inputFailure
                : new AggregateException("Audio conversion and input retirement failed.", operationFailure,
                    inputFailure);
        }

        if (!workerStarted)
        {
            if (operationFailure is not null)
            {
                ExceptionDispatchInfo.Throw(operationFailure);
            }

            return;
        }

        // The Extract's one summary, of every part, follows its last part (FilesExtractionRun).
        ShowOutcome(jobStatus, nativeRevision, revision, (total, processed, written), token, operationFailure,
            presentationFailures);
    }

    /// <summary>
    ///     Completes the inline progress and keeps the bar on screen at the share of files done, as the Audio view kept
    ///     its final batch position visible, then throws the conversion's failure with any presentation failure.
    /// </summary>
    /// <param name="jobStatus">The page's progress owner.</param>
    /// <param name="nativeRevision">The progress owner's revision for this conversion.</param>
    /// <param name="revision">This conversion's admission.</param>
    /// <param name="tally">The files planned, done and converted.</param>
    /// <param name="token">This conversion's cancellation.</param>
    /// <param name="operationFailure">The conversion's failure, or null; thrown with any presentation failure.</param>
    /// <param name="presentationFailures">Failures of the progress controls.</param>
    private void ShowOutcome(NativeExportJobStatus jobStatus, long nativeRevision, long revision,
        (int Planned, int Processed, int Written) tally, CancellationToken token, Exception? operationFailure,
        List<Exception> presentationFailures)
    {
        var outcome = OperationJobOutcome.Completed;
        if (operationFailure is not null || presentationFailures.Count > 0)
        {
            outcome = OperationJobOutcome.Faulted;
        }
        else if (token.IsCancellationRequested)
        {
            outcome = OperationJobOutcome.Canceled;
        }

        try
        {
            jobStatus.Complete(nativeRevision, tally.Processed, tally.Written, outcome,
                operationFailure?.Message ?? presentationFailures.FirstOrDefault()?.Message);
        }
        catch (Exception error)
        {
            presentationFailures.Add(error);
        }

        try
        {
            // Shared hides a terminal bar; the Audio view kept its final position on screen.
            Present(revision, () => _progress.Maximum = 100);
            Present(revision, () => _progress.Value = 100.0 * tally.Processed / Math.Max(tally.Planned, 1));
            Present(revision, () => _progress.Visibility = Visibility.Visible);
        }
        catch (Exception error)
        {
            presentationFailures.Add(error);
        }

        if (presentationFailures.Count > 0)
        {
            if (operationFailure is not null)
            {
                presentationFailures.Insert(0, operationFailure);
            }

            operationFailure = presentationFailures.Count == 1 ? presentationFailures[0]
                : new AggregateException("Audio export presentation failed.", presentationFailures);
        }

        if (operationFailure is not null)
        {
            ExceptionDispatchInfo.Throw(operationFailure);
        }
    }

    /// <summary>Whether this conversion's progress is still the one shown: no newer export, no source change.</summary>
    /// <param name="revision">The conversion's admission.</param>
    /// <returns>True while it may change the bar and the text.</returns>
    private bool CanPresent(long revision) => !_disposed && _presented == revision;

    /// <summary>Changes one progress property while this conversion's progress is shown.</summary>
    /// <param name="revision">The conversion's admission.</param>
    /// <param name="change">The change.</param>
    private void Present(long revision, Action change)
    {
        if (CanPresent(revision))
        {
            change();
        }
    }
}
