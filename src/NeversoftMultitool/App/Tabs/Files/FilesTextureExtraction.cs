// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Texture;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Operations;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>
///     The Textures view's export, run for the checked texture files (<see cref="FilesExtractionRules.Split" />):
///     the same requests to the same parallel texture batch (at most four files at once), the same check that no two
///     image outputs share a name, the window progress and the inline bar with its terminal percentage. Each file's
///     outcome goes to the Extract's results (<see cref="FilesExtractionResults" />), which end the Extract with one
///     summary for all its parts. An accepted export holds the leases of its files until its workers drain, so it
///     finishes after Explore replaces the source; a marked texture input whose cleanup failed is retired before those
///     leases are released, as the Textures view retired it before its source lease.
/// </summary>
/// <remarks>Use on the UI thread. One export runs at a time.</remarks>
internal sealed class FilesTextureExtraction : IAsyncDisposable
{
    private static readonly RetainedWorkflowOperationMessages InputMessages = new(
        "No texture extraction action owns input retirement.",
        "The texture extraction action has already drained.",
        "Texture extraction input preparation failed.",
        "Texture extraction and input cleanup failed.",
        "Texture extraction cleanup reporting failed.",
        "Texture export input cleanup failed.",
        "Texture export input cleanup failed.");

    private readonly RetainedWorkflowOperation _inputs;
    private readonly ExclusiveWorkflowOperation _operation;
    private readonly ProgressBar _progress;
    private readonly TextBlock _statusText;
    private CancellationTokenSource? _cts;
    private bool _disposed;
    private NativeExportJobStatus? _jobStatus;
    private LocalizationController? _localization;
    private long? _presented;
    private Exception? _reportedInputFailure;
    private ScopedWindowWorkflowServices? _reporting;
    private FilesExtractionResults? _results;
    private long _revision;

    /// <summary>Connects the page's progress bar and status text; nothing runs until <see cref="RunAsync" />.</summary>
    /// <param name="progress">The page's progress bar.</param>
    /// <param name="statusText">The text under it.</param>
    /// <param name="changed">Refreshes Extract and Cancel when an export starts or ends.</param>
    internal FilesTextureExtraction(ProgressBar progress, TextBlock statusText, Action changed)
    {
        _progress = progress;
        _statusText = statusText;
        _operation = new ExclusiveWorkflowOperation(changed, changed, error =>
        {
            Trace.TraceError("Texture extraction failed: {0}", error);
            _results?.Fault("Status.TextureExtractionFailed", error.Message);
        });
        _inputs = RetainedWorkflowOperation.CreateBatchProjected(TextureSourceDecoding.GetInputRetirement,
            static () => { }, error => _reportedInputFailure = error, static () => { }, InputMessages);
    }

    /// <summary>Whether an export runs.</summary>
    internal bool IsBusy => _operation.IsBusy;

    /// <summary>Uses the window's language for the progress text, once.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization)
    {
        if (!_disposed && _jobStatus is null)
        {
            _localization = localization;
            _jobStatus = new NativeExportJobStatus(_progress, _statusText, localization);
        }
    }

    /// <summary>
    ///     Starts an export unless one runs; its progress goes to the pane's lasting status while it is the newest, and
    ///     each file's outcome to the Extract's results.
    /// </summary>
    /// <param name="export">The planned export.</param>
    /// <param name="paneStatus">The pane's first status, which outlives the source.</param>
    /// <param name="results">The Extract's results, which each file and a failure of the whole export go to.</param>
    /// <returns>Completion after the export and its presentation settle.</returns>
    internal Task RunAsync(FilesTextureExport export, ScopedWindowWorkflowServices paneStatus,
        FilesExtractionResults results)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(paneStatus);
        ArgumentNullException.ThrowIfNull(results);
        if (_disposed || _operation.IsBusy)
        {
            return Task.CompletedTask;
        }

        var revision = ++_revision;
        var status = paneStatus.WithStatusAuthority(() => !_disposed && revision == _revision,
            token: CancellationToken.None);
        _reporting = status;
        _results = results;
        return _operation.RunAsync(() => ExtractAsync(export, status, revision, results));
    }

    /// <summary>Asks the running export to stop; its workers drain and its outputs so far remain.</summary>
    internal void Cancel()
    {
        var status = _reporting;
        _cts?.Cancel();
        status?.SetStatusResource("Status.TextureExtractionCancelling");
    }

    /// <summary>
    ///     Shows a message on the page in place of the last export's progress, as BMT's page shows its result line: an
    ///     Extract refused or stopped before its export started. The caller also writes it to the window status.
    /// </summary>
    /// <param name="key">The catalog key.</param>
    /// <param name="arguments">The message's values.</param>
    /// <remarks>A failure to show it is traced, not thrown: the window status already has the message.</remarks>
    internal void ShowMessage(string key, params object?[] arguments)
    {
        if (_disposed || _localization is not { } localization)
        {
            return;
        }

        _presented = null;
        try
        {
            _jobStatus?.Clear();
            localization.Bind(_statusText, TextBlock.TextProperty, key, arguments);
            _statusText.Visibility = Visibility.Visible;
        }
        catch (Exception error)
        {
            Trace.TraceError("The Files extraction page could not show {0}: {1}", key, error);
        }
    }

    /// <summary>
    ///     Hides the progress of the source being replaced without stopping its export, then retries any texture input
    ///     whose cleanup failed earlier.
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
            throw new AggregateException("Texture export presentation could not be cleared.", failures);
        }
    }

    /// <summary>Cancels and drains the export, then retires its inputs and progress; failures are rethrown together.</summary>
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
            throw new AggregateException("The Files texture export could not be retired.", failures);
        }
    }

    /// <summary>
    ///     Holds the files' leases, checks the image names, runs the batch and shows its outcome, as the Textures view's
    ///     ExtractAsync did for its captured rows, and reports each file as it ends.
    /// </summary>
    /// <param name="export">The planned export.</param>
    /// <param name="status">This export's status authority.</param>
    /// <param name="revision">This export's admission.</param>
    /// <param name="results">The Extract's results.</param>
    /// <returns>Completion after the outputs and the presentation settle.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "MediaInputLease.Own takes the lease set; the retained operation releases it after the action drains.")]
    private async Task ExtractAsync(FilesTextureExport export, ScopedWindowWorkflowServices status, long revision,
        FilesExtractionResults results)
    {
        await _inputs.RetryRetainedInputsAsync();
        if (_disposed || _jobStatus is not { } jobStatus)
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        var token = cts.Token;
        var held = false;
        var workerStarted = false;
        long nativeRevision = 0;
        IReadOnlyList<SequentialOperationItemResult<TextureExtractionRequest, TextureExtractionAttempt>> completed = [];
        Exception? operationFailure = null;
        List<Exception> presentationFailures = [];
        _reportedInputFailure = null;
        await _inputs.RunAsync(() =>
        {
            // Taken on this thread before the action yields; a file whose scope already closed stops the export.
            var leases = new BrowseLeaseSet();
            held = export.Files.All(file => leases.Hold(file, export.Tree));
            return MediaInputLease.Own(leases);
        }, async () =>
        {
            var captureInputFailure = _inputs.CaptureInputFailure();
            if (!held || _disposed)
            {
                return;
            }

            if (export.ImageOutputsOverlap())
            {
                // Refused before any worker starts: each texture file says why in the Extract's results.
                results.Refused(export.Files, "Files.Extract.CheckedNamesOverlap");
                return;
            }

            workerStarted = true;
            _presented = revision;
            using var scope = status.BeginProgressResource("Progress.TextureExtracting");
            try
            {
                _cts = cts;
                nativeRevision = jobStatus.Begin(export.Requests.Count, presentationFailures.Add);
                try
                {
                    if (CanPresent(revision))
                    {
                        _statusText.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        // A source change reentered meanwhile; the accepted export keeps its leases.
                        jobStatus.Clear();
                    }
                }
                catch (Exception error)
                {
                    presentationFailures.Add(error);
                }

                var total = export.Requests.Count;
                var request = new ParallelOperationRequest<TextureExtractionRequest, TextureExtractionAttempt>(
                    export.Requests, Math.Min(Environment.ProcessorCount, 4),
                    completed: item =>
                    {
                        if (item.Result.Failure is { } itemFailure)
                        {
                            captureInputFailure(itemFailure);
                            Trace.TraceError("Texture export failed for {0}: {1}", item.Input.RelativePath,
                                itemFailure);
                        }

                        Report(results, export.Files[item.Index].Path, item.Result);
                    },
                    progress: count =>
                    {
                        scope.Report(count, total);
                        jobStatus.Report(nativeRevision, count);
                    });
                var result = await ApplicationOperations.Create()
                    .ExecuteAsync<ParallelOperationRequest<TextureExtractionRequest, TextureExtractionAttempt>,
                        ParallelOperationResult<TextureExtractionRequest, TextureExtractionAttempt>>(
                        TextureExtractionOperations.ParallelBatchId, request, token);
                completed = result.Results;
                if (result.ExecutionFailure is { } executionFailure)
                {
                    ExceptionDispatchInfo.Throw(executionFailure);
                }
            }
            catch (OperationCanceledException error) when (token.IsCancellationRequested)
            {
                // Completed outputs remain; the leases are released after every worker stopped.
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
        if (!workerStarted)
        {
            if (inputFailure is not null)
            {
                ExceptionDispatchInfo.Throw(inputFailure);
            }

            return;
        }

        if (inputFailure is not null)
        {
            operationFailure = operationFailure is null
                ? inputFailure
                : new AggregateException("Texture extraction and input cleanup failed.", operationFailure, inputFailure);
        }

        // The Extract's one summary, of every part, follows its last part (FilesExtractionRun).
        ShowOutcome(jobStatus, nativeRevision, revision, completed, token, operationFailure, presentationFailures);
    }

    /// <summary>
    ///     Reports one texture file as it ends: written, or failed with its reason. A file the exporter skipped (it
    ///     holds no texture, or its outputs were already there and are kept) wrote nothing, so it fails, as BMT fails a
    ///     converter without output and an existing destination.
    /// </summary>
    /// <param name="results">The Extract's results.</param>
    /// <param name="path">The file's tree path.</param>
    /// <param name="attempt">The file's outcome.</param>
    private static void Report(FilesExtractionResults results, string path, TextureExtractionAttempt attempt)
    {
        if (attempt.Result.Skipped)
        {
            results.Failed(path, DocumentText.Resource("Files.Extract.Skipped"));
        }
        else if (attempt.Result.Success)
        {
            results.Written(path);
        }
        else
        {
            results.Failed(path, attempt.Failure?.Message ?? attempt.Result.ErrorMessage);
        }
    }

    /// <summary>
    ///     Completes the inline progress with the Textures view's terminal percentage (100 after a normal end, else where
    ///     it stopped), then throws the export's failure with any presentation failure.
    /// </summary>
    /// <param name="jobStatus">The page's progress owner.</param>
    /// <param name="nativeRevision">The progress owner's revision for this export.</param>
    /// <param name="revision">This export's admission.</param>
    /// <param name="completed">The items that finished.</param>
    /// <param name="token">This export's cancellation.</param>
    /// <param name="operationFailure">The export's failure, or null; thrown with any presentation failure.</param>
    /// <param name="presentationFailures">Failures of the progress controls.</param>
    private void ShowOutcome(NativeExportJobStatus jobStatus, long nativeRevision, long revision,
        IReadOnlyList<SequentialOperationItemResult<TextureExtractionRequest, TextureExtractionAttempt>> completed,
        CancellationToken token, Exception? operationFailure, List<Exception> presentationFailures)
    {
        var terminalPercent = 0.0;
        try
        {
            if (CanPresent(revision))
            {
                terminalPercent = 100.0 * _progress.Value / _progress.Maximum;
            }
        }
        catch (Exception error)
        {
            presentationFailures.Add(error);
        }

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
            jobStatus.Complete(nativeRevision, completed.Count,
                completed.Count(static item => item.Result.Result is { Success: true, Skipped: false }), outcome,
                operationFailure?.Message ?? presentationFailures.FirstOrDefault()?.Message);
        }
        catch (Exception error)
        {
            presentationFailures.Add(error);
        }

        try
        {
            // Shared hides a terminal bar; the Textures view kept its percentage on screen.
            var normal = operationFailure is null && presentationFailures.Count == 0 && !token.IsCancellationRequested;
            Present(revision, () => _progress.Maximum = 100);
            Present(revision, () => _progress.Value = normal ? 100 : terminalPercent);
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
                : new AggregateException("Texture export presentation failed.", presentationFailures);
        }

        if (operationFailure is not null)
        {
            ExceptionDispatchInfo.Throw(operationFailure);
        }
    }

    /// <summary>Whether this export's progress is still the one shown: no newer export and no source change since.</summary>
    /// <param name="revision">The export's admission.</param>
    /// <returns>True while it may change the bar and the text.</returns>
    private bool CanPresent(long revision) => !_disposed && _presented == revision;

    /// <summary>Changes one progress property while this export's progress is shown.</summary>
    /// <param name="revision">The export's admission.</param>
    /// <param name="change">The change.</param>
    private void Present(long revision, Action change)
    {
        if (CanPresent(revision))
        {
            change();
        }
    }
}
