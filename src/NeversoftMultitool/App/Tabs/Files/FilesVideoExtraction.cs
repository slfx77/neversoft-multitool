// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Operations;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>
///     The Video view's conversion, run for the checked video files (<see cref="FilesExtractionRules.Split" />): the
///     files the Video view's scans listed are converted to MP4 in turn by the same operation
///     (<see cref="FilesVideoConversionOperation" />), under the stems its planner gave its checked rows
///     (<see cref="FilesVideoExport" />), with that view's window progress (each file's own progress included). Each
///     file's outcome goes to the Extract's results (<see cref="FilesExtractionResults" />), which end the Extract with
///     one summary for all its parts. A conversion takes the leases of its files, which the page holds from the moment
///     Extract is pressed, and keeps them until it drains, so it runs to the end after Explore replaces the source; a
///     marked input whose cleanup failed is retired before those leases are released, as the Video view retired it
///     before its source.
/// </summary>
/// <remarks>
///     Use on the UI thread. One conversion runs at a time. It shares the page's bar and text with the texture export
///     and the bitmap conversion; the page runs them one after the other.
/// </remarks>
internal sealed class FilesVideoExtraction : IAsyncDisposable
{
    private static readonly RetainedWorkflowOperationMessages InputMessages = new(
        "No video conversion action owns input retirement.",
        "The video conversion action has already drained.",
        "Video conversion input preparation failed.",
        "Video conversion and cleanup failed.",
        "Video conversion cleanup reporting failed.",
        "Video conversion input retirement failed again.",
        "Video conversion retirement failed.");

    private readonly SequentialOperation<FilesVideoConversionInput, SfdConvertResult> _batch =
        new(new FilesVideoConversionOperation());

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
    internal FilesVideoExtraction(ProgressBar progress, TextBlock statusText, Action changed)
    {
        _progress = progress;
        _statusText = statusText;
        _operation = new ExclusiveWorkflowOperation(changed, changed, error =>
        {
            Trace.TraceError("Video conversion failed: {0}", error);
            _results?.Fault("Status.VideoConversionFailed", error.Message);
        });
        // A gate's read cursor that did not close is retired like a conversion's own inputs.
        _inputs = RetainedWorkflowOperation.CreateBatchProjected(
            static error => VideoConversionOperation.GetRetirement(error) ?? ArchiveVideoAdmission.GetRetirement(error),
            static () => { }, error => _reportedInputFailure = error, () => _cts?.Cancel(), InputMessages);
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
    ///     Starts a conversion unless one runs or ffmpeg is missing; its progress goes to the pane's lasting status
    ///     while it is the newest, each file's outcome to the Extract's results (each fails, saying why, without
    ///     ffmpeg or a file the gates admit). It takes the leases: they go after it drains, or at once if refused.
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
    internal async Task RunAsync(FilesVideoExport export, BrowseLeaseSet leases,
        ScopedWindowWorkflowServices paneStatus, Func<bool> shown, FilesExtractionResults results)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(leases);
        ArgumentNullException.ThrowIfNull(paneStatus);
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(results);
        var started = false;
        var refusal = SfdConverter.FindFfmpeg() is null ? "Files.Extraction.Video.FfmpegMissing.Message" : null;
        if (refusal is null && !_disposed && !_operation.IsBusy)
        {
            var revision = ++_revision;
            var status = paneStatus.WithStatusAuthority(() => !_disposed && revision == _revision,
                token: CancellationToken.None);
            _results = results;
            await _operation.RunAsync(async () =>
            {
                started = true;
                refusal = await ConvertAsync(export, leases, status, revision, shown, results)
                    ? null : "Files.Extract.NoVideos";
            });
        }

        if (!started)
        {
            // Refused, or no ffmpeg: nothing reads the files, so their leases go now.
            await leases.DisposeAsync();
        }

        if (refusal is not null)
        {
            results.Refused(export.Files, refusal);
        }
    }

    /// <summary>Asks the running conversion to stop; its current file stops, the outputs so far remain.</summary>
    internal void Cancel() => _cts?.Cancel();

    /// <summary>
    ///     Hides the progress of the source being replaced without stopping its conversion, then retries any video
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
            throw new AggregateException("Video conversion presentation could not be cleared.", failures);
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
            throw new AggregateException("The Files video conversion could not be retired.", failures);
        }
    }

    /// <summary>Runs the conversion under the retained input owner, which takes the leases.</summary>
    /// <param name="export">The planned conversion.</param>
    /// <param name="leases">The files' leases, released here when they were not handed over.</param>
    /// <param name="status">This conversion's status authority.</param>
    /// <param name="revision">This conversion's admission.</param>
    /// <param name="shown">Whether its source is still the one the page shows.</param>
    /// <param name="results">The Extract's results.</param>
    /// <returns>False when the gates admitted none of the files, so nothing was converted; else true.</returns>
    private async Task<bool> ConvertAsync(FilesVideoExport export, BrowseLeaseSet leases,
        ScopedWindowWorkflowServices status, long revision, Func<bool> shown, FilesExtractionResults results)
    {
        var handedOver = false;
        try
        {
            return await RunHeldAsync(export, leases, status, revision, shown, results, () => handedOver = true);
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
    ///     Hands the leases to the retained input owner, keeps the files the gates admit and names their outputs, runs
    ///     them in turn and shows the outcome, as the Video view's conversion did for its checked rows.
    /// </summary>
    /// <param name="export">The planned conversion.</param>
    /// <param name="leases">The files' leases.</param>
    /// <param name="status">This conversion's status authority.</param>
    /// <param name="revision">This conversion's admission.</param>
    /// <param name="shown">Whether its source is still the one the page shows; asked once, as the files start.</param>
    /// <param name="results">The Extract's results, which each file goes to as it ends.</param>
    /// <param name="handedOver">Called when the input owner has taken the leases.</param>
    /// <returns>False when the gates admitted none of the files, so nothing was converted; else true.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "MediaInputLease.Own takes the lease set; the retained operation releases it after the drain.")]
    private async Task<bool> RunHeldAsync(FilesVideoExport export, BrowseLeaseSet leases,
        ScopedWindowWorkflowServices status, long revision, Func<bool> shown, FilesExtractionResults results,
        Action handedOver)
    {
        await _inputs.RetryRetainedInputsAsync();
        if (_disposed || _jobStatus is not { } jobStatus)
        {
            return true;
        }

        using var cts = new CancellationTokenSource();
        var token = cts.Token;
        var total = export.Files.Count;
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
            using var scope = status.BeginProgressResource("Progress.VideoConverting");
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

                // The gates read the files, so they run here, under the leases. A file the Video view never listed
                // leaves the count, which a shown bar begins again with; with none left the caller says why.
                var requests = await Task.Run(() => export.CreateRequestsAsync(token), token);
                total = requests.Count;
                if (total == 0)
                {
                    workerStarted = false;
                    Present(revision, jobStatus.Clear);
                    return;
                }

                if (total != export.Files.Count && CanPresent(revision))
                {
                    nativeRevision = jobStatus.Begin(total, presentationFailures.Add);
                }

                var request = new SequentialOperationRequest<FilesVideoConversionInput, SfdConvertResult>(
                    requests.Select((item, index) => new FilesVideoConversionInput(item with
                    {
                        Progress = new VideoConversionProgress(fraction =>
                        {
                            // Only the file being converted moves the window's bar, as in the Video view.
                            if (!token.IsCancellationRequested && Volatile.Read(ref processed) == index)
                            {
                                scope.Report((index + fraction) / Math.Max(total, 1));
                            }
                        })
                    }, captureInputFailure)),
                    completed: item =>
                    {
                        var done = Interlocked.Increment(ref processed);
                        var path = item.Input.Request.RelativePath; // the file's tree path
                        if (item.Result.Success)
                        {
                            Interlocked.Increment(ref written);
                            results.Written(path);
                        }
                        else
                        {
                            Trace.TraceError("Video conversion failed for {0}: {1}", path, item.Result.ErrorMessage);
                            results.Failed(path, item.Result.ErrorMessage);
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
                : new AggregateException("Video conversion and input retirement failed.", operationFailure,
                    inputFailure);
        }

        if (!workerStarted)
        {
            if (operationFailure is not null)
            {
                ExceptionDispatchInfo.Throw(operationFailure);
            }

            return total != 0;
        }

        // The Extract's one summary, of every part, follows its last part (FilesExtractionRun).
        ShowOutcome(jobStatus, nativeRevision, revision, (total, processed, written), token, operationFailure,
            presentationFailures);
        return true;
    }

    /// <summary>
    ///     Completes the inline progress and keeps the bar on screen at the share of files done, as the Video view kept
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
            // Shared hides a terminal bar; the Video view kept its final position on screen.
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
                : new AggregateException("Video export presentation failed.", presentationFailures);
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
