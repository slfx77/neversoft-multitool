using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.WinUI.Workflows;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Dispatching;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.WinUI.Operations;

namespace NeversoftMultitool;

/// <summary>Adapts script inputs to shared job execution and drains accepted exports before retirement.</summary>
internal sealed class ScriptDecompilerTabExporter : IAsyncDisposable
{
    private readonly ExclusiveWorkflowOperation _operation;
    private readonly Action<string, object?[]> _reportStatus;
    private readonly Action<ExploreSourceLifetime, double> _reportProgress;
    private static readonly RetainedWorkflowOperationMessages InputMessages = new(
        "No script export action owns input retirement.",
        "The script export action has already drained.",
        "Script export input preparation failed.",
        "Script export and input cleanup failed.",
        "Script export cleanup reporting failed.",
        "Script export input retirement failed.",
        "Script export input retirement failed.");
    private readonly RetainedWorkflowOperation _inputs;
    // The persistent owner captures the writer during construction; later async actions consume
    // the same instance slot under outer exclusive admission, so this cannot be action-local.
#pragma warning disable S1450 // The constructor-captured callback and async consumer share this slot.
    private Exception? _reportedInputFailure;
#pragma warning restore S1450
    private CancellationTokenSource? _cancellation;
    private long _jobGeneration;
    private bool _disposed;

    /// <summary>Borrows presentation callbacks; admission and retirement run on the UI context.</summary>
    /// <param name="refresh">Refreshes command availability when admission changes.</param>
    /// <param name="reportStatus">Displays a localized job status and its arguments.</param>
    /// <param name="reportProgress">Restores the original starting and terminal percentage for the captured source only.</param>
    public ScriptDecompilerTabExporter(Action refresh, Action<string, object?[]> reportStatus,
        Action<ExploreSourceLifetime, double> reportProgress)
    {
        _reportStatus = reportStatus;
        _reportProgress = reportProgress;
        _operation = new ExclusiveWorkflowOperation(refresh, refresh,
            error => _reportStatus("Status.ScriptExportFailed", [error.Message]));
        // Outer admission serializes this error-policy slot; no source or owner is rebound.
        // Cleanup is reported only at the original preterminal trace boundary below.
        _inputs = RetainedWorkflowOperation.CreateBatchProjected(ScriptExportOperation.GetRetirement, static () => { },
            error => _reportedInputFailure = error, static () => { }, InputMessages);
    }

    /// <summary>Whether an accepted export still owns processing or completion callbacks.</summary>
    public bool IsBusy => _operation.IsBusy;

    /// <summary>Stops admission and cancels the worker before awaiting its full continuation.</summary>
    /// <returns>Completion after the accepted export releases its captured sources.</returns>
    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        var drain = _operation.DisposeAsync();
        List<Exception> failures = [];
        try
        {
            if (_cancellation is { } cancellation)
            {
                await cancellation.CancelAsync();
            }
        }
        catch (Exception error) { failures.Add(error); }
        try { await drain; }
        catch (Exception error) { failures.Add(error); }
        // Keep the Shared input reporter live until the complete outer action has drained.
        try { await _inputs.DisposeAsync(); }
        catch (Exception error) { failures.Add(error); }
        if (failures.Count > 0)
        {
            throw new AggregateException("Script export retirement failed.", failures);
        }
    }

    /// <summary>Requests cancellation without releasing inputs while the parser or writer is using them.</summary>
    public void Cancel() => _cancellation?.Cancel();

    /// <summary>Captures the original rows, cached parses and output plan before asynchronous work begins.</summary>
    /// <param name="parentFiles">All source rows when export was requested, independent of visibility-only filters.</param>
    /// <param name="outputDir">The destination, independent of later navigation.</param>
    /// <param name="dispatcher">The owning UI queue.</param>
    /// <param name="source">The completed scan owner retained independently by the accepted export.</param>
    /// <param name="isCurrentSource">Rejects presentation after source replacement.</param>
    /// <param name="progressTitle">Immutable independent job label captured before admission.</param>
    /// <param name="presentation">The borrowed native display; it does not own admission, cancellation or inputs.</param>
    /// <param name="status">The admitted window services, retained independently of later source navigation.</param>
    /// <returns>The complete operation, or immediate completion if busy or retired.</returns>
    public Task ExportAsync(IReadOnlyList<IListEntry> parentFiles, string outputDir,
        DispatcherQueue dispatcher, ExploreSourceLifetime source, Func<bool> isCurrentSource, DocumentText progressTitle,
        NativeExportJobStatus? presentation, ScopedWindowWorkflowServices? status) =>
        _operation.RunAsync(() => ExportCapturedAsync(parentFiles, outputDir, dispatcher, source, isCurrentSource,
            progressTitle, presentation, status));

    /// <summary>Runs the existing name policy and shared sequential processor off the UI thread.</summary>
    /// <param name="parentFiles">Rows captured synchronously before the first await.</param>
    /// <param name="outputDir">The captured output directory.</param>
    /// <param name="dispatcher">Queue for guarded row presentation updates.</param>
    /// <param name="source">The original completed scan, never replaced by later navigation.</param>
    /// <param name="isCurrentSource">Tests the caller's source generation.</param>
    /// <param name="progressTitle">The immutable independent progress expression resolved by the retained window.</param>
    /// <param name="presentation">The caller's independently invalidatable native display.</param>
    /// <param name="status">The admitted window services, retained independently of later source navigation.</param>
    /// <returns>Completion after processing and cleanup; successful files and original job outcomes are preserved.</returns>
    private async Task ExportCapturedAsync(IReadOnlyList<IListEntry> parentFiles, string outputDir,
        DispatcherQueue dispatcher, ExploreSourceLifetime source, Func<bool> isCurrentSource, DocumentText progressTitle,
        NativeExportJobStatus? presentation, ScopedWindowWorkflowServices? status)
    {
        if (_disposed || parentFiles.Count == 0 || string.IsNullOrEmpty(outputDir))
        {
            return;
        }
        var entries = parentFiles.Cast<ScriptFileEntry>().ToArray();
        var paths = ScriptOutputPathPlanner.Plan(entries.Select(entry => new ScriptOutputPathInput(
            entry.FilePath, entry switch
            {
                QbFileEntry => ScriptOutputKind.Qb,
                TrgFileEntry => ScriptOutputKind.Trg,
                GbcThps1ScriptFileEntry => ScriptOutputKind.GbcThps1,
                GbcThps2ScriptFileEntry => ScriptOutputKind.GbcThps2,
                _ => throw new InvalidOperationException($"Unsupported script entry type '{entry.GetType().Name}'.")
            })).ToArray());
        var requests = entries.Select((entry, index) => entry switch
        {
            QbFileEntry qb => new ScriptExportRequest(qb.Source, ScriptAssetKind.Qb, Path.Combine(outputDir, paths[index]))
                { ParsedQb = qb.CachedParsedFile },
            TrgFileEntry trg => new ScriptExportRequest(trg.Source, ScriptAssetKind.Trg, Path.Combine(outputDir, paths[index]))
                { ParsedTrg = trg.CachedParsedFile },
            GbcThps1ScriptFileEntry gbc => new ScriptExportRequest(gbc.Source, ScriptAssetKind.GbcThps1,
                Path.Combine(outputDir, paths[index]))
            {
                ParsedGbcThps1 = gbc.CachedParsedFile
            },
            GbcThps2ScriptFileEntry gbc => new ScriptExportRequest(gbc.Source, ScriptAssetKind.GbcThps2,
                Path.Combine(outputDir, paths[index]))
            {
                ParsedGbcThps2 = gbc.CachedParsedFile
            },
            _ => throw new InvalidOperationException($"Unsupported script entry type '{entry.GetType().Name}'.")
        }).ToArray();
        var progressStatus = status
            ?? throw new InvalidOperationException("Configure script window services before export.");
        using var cancellation = new CancellationTokenSource();
        long generation = 0;
        var stopwatch = new Stopwatch();
        var processed = 0;
        var failures = 0;
        var outcomes = new ScriptExportOutcome?[entries.Length];
        var activeIndex = -1;
        SequentialOperationItemResult<ScriptExportRequest, ScriptExportOutcome>? confirmedCanceledItem = null;
        var outcome = OperationJobOutcome.Completed;
        Exception? processingError = null;
        long? displayRevision = null;
        List<Exception> presentationFailures = [];
        var actionStarted = false;
        long terminalGeneration = 0;
        Exception? escapedError = null;
        _reportedInputFailure = null;
        _cancellation = cancellation;
        try
        {
            // Keep cancellation registered while prior cleanup fences the next captured source lease.
            try
            {
                await _inputs.RetryRetainedInputsAsync();
                cancellation.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                if (!_disposed)
                {
                    _reportStatus("Status.ScriptExportCanceled", []);
                }
                return;
            }
            if (_disposed)
            {
                return;
            }
            await _inputs.RunAsync(source.AcquireLease, async () =>
            {
                actionStarted = true;
                var captureInputFailure = _inputs.CaptureInputFailure();
                generation = ++_jobGeneration;
                stopwatch.Start();
                try
                {
                    try
                    {
                        foreach (var entry in entries)
                        {
                            if (!IsPresentationCurrent(generation, isCurrentSource)) { break; }
                            entry.Status = ExtractionStatus.Pending;
                            if (!IsPresentationCurrent(generation, isCurrentSource)) { break; }
                            entry.ExportError = "";
                        }
                        if (IsPresentationCurrent(generation, isCurrentSource))
                        {
                            _reportProgress(source, 0);
                            // The original native callback may replace the source before display admission.
                            if (presentation is not null && IsPresentationCurrent(generation, isCurrentSource))
                            {
                                try { displayRevision = presentation.Begin(entries.Length, presentationFailures.Add); }
                                catch (Exception error) { presentationFailures.Add(error); }
                            }
                        }
                        cancellation.Token.ThrowIfCancellationRequested();
                        using var scope = progressStatus.BeginProgress(progressTitle);
                        var operations = ApplicationOperations.Create();
                        var request = new SequentialOperationRequest<ScriptExportRequest, ScriptExportOutcome>(requests,
                            starting: (index, _) =>
                            {
                                activeIndex = index;
                                dispatcher.TryEnqueue(() =>
                                {
                                    if (IsPresentationCurrent(generation, isCurrentSource))
                                    {
                                        entries[index].Status = ExtractionStatus.Processing;
                                    }
                                });
                            },
                            completed: item =>
                            {
                                outcomes[item.Index] = item.Result;
                                var done = ++processed;
                                if (!item.Result.Success)
                                {
                                    failures++;
                                }
                                scope.Report(done, entries.Length);
                                if (displayRevision is { } revision)
                                {
                                    presentation!.Report(revision, done);
                                }
                                dispatcher.TryEnqueue(() =>
                                {
                                    if (!IsPresentationCurrent(generation, isCurrentSource)) { return; }
                                    entries[item.Index].Status = item.Result.Success ? ExtractionStatus.Done : ExtractionStatus.Error;
                                    if (!IsPresentationCurrent(generation, isCurrentSource)) { return; }
                                    entries[item.Index].ExportError = item.Result.ErrorMessage ?? "";
                                    if (displayRevision is null && IsPresentationCurrent(generation, isCurrentSource))
                                    {
                                        _reportProgress(source, 100.0 * done / entries.Length);
                                    }
                                });
                            });
                        await Task.Run(() => operations.ExecuteAsync<SequentialOperationRequest<ScriptExportRequest, ScriptExportOutcome>,
                            IReadOnlyList<SequentialOperationItemResult<ScriptExportRequest, ScriptExportOutcome>>>(
                            ScriptExportOperations.BatchId, request, cancellation.Token), cancellation.Token);
                        // The captured status callback retains job authority independently of the displayed source.
                        if (!_disposed)
                        {
                            _reportStatus("Status.ScriptExportComplete", [processed - failures, failures, stopwatch.Elapsed.TotalSeconds]);
                        }
                    }
                    catch (OperationCanceledException canceled) when (cancellation.IsCancellationRequested)
                    {
                        captureInputFailure(canceled);
                        // A confirmed current item is presentation evidence, separate from original completed-callback accounting.
                        confirmedCanceledItem = ScriptExportPublishedResult.TryGetConfirmedItem(canceled, requests);
                        outcome = OperationJobOutcome.Canceled;
                        if (!_disposed)
                        {
                            try { _reportStatus("Status.ScriptExportCanceled", []); }
                            catch (Exception error) { presentationFailures.Add(error); }
                        }
                    }
                    catch (Exception error)
                    {
                        captureInputFailure(error);
                        outcome = OperationJobOutcome.Faulted;
                        processingError = error;
                        if (activeIndex >= 0 && outcomes[activeIndex] is null
                            && ScriptExportOperation.GetRetirement(error) is not null)
                        {
                            // Keep the failed row's original text without fabricating a completed callback or count.
                            outcomes[activeIndex] = new ScriptExportOutcome(false, error.Message);
                        }
                        if (_disposed || !isCurrentSource())
                        {
                            Trace.TraceError("Script export failed during source retirement: {0}", error);
                        }
                        if (!_disposed)
                        {
                            try { _reportStatus("Status.ScriptExportFailed", [error.Message]); }
                            catch (Exception statusError) { presentationFailures.Add(statusError); }
                        }
                    }
                }
                catch (Exception error)
                {
                    // Preserve callback failures that previously escaped through the original finally.
                    // They must not be reclassified as cleanup-only errors by the input owner.
                    escapedError = error;
                }
                finally
                {
                    // Fence queued worker updates before Shared source retirement can yield to the UI.
                    terminalGeneration = ++_jobGeneration;
                }
            });
        }
        finally
        {
            // Covers failed retry, canceled/disposed pre-admission, and actions refused by the input owner.
            _cancellation = null;
        }
        var inputFailure = _reportedInputFailure;
        _reportedInputFailure = null;
        if (!actionStarted)
        {
            // Acquisition originally escaped before any rows, progress or terminal callbacks ran.
            if (inputFailure is not null)
            {
                ExceptionDispatchInfo.Throw(inputFailure);
            }
            return;
        }
        if (inputFailure is not null)
        {
            // Cleanup alone remains a trace-only diagnostic, including during requested shutdown.
            Trace.TraceError("Script export input retirement failed: {0}", inputFailure);
        }
        try
        {
            for (var index = 0; index < entries.Length; index++)
            {
                if (!IsPresentationCurrent(terminalGeneration, isCurrentSource)) { break; }
                var result = outcomes[index] ?? (confirmedCanceledItem is { } confirmed && confirmed.Index == index
                    ? confirmed.Result : null);
                entries[index].Status = result switch
                {
                    null => ExtractionStatus.Pending,
                    { Success: true } => ExtractionStatus.Done,
                    _ => ExtractionStatus.Error
                };
                if (!IsPresentationCurrent(terminalGeneration, isCurrentSource)) { break; }
                entries[index].ExportError = result?.ErrorMessage ?? "";
            }
        }
        catch (Exception error) { presentationFailures.Add(error); }
        // Counts and terminal percentages retain completed-callback accounting. A separately confirmed
        // canceled current item affects only its original row, not processed/global/CLI/native job counts.
        if (displayRevision is { } revision && IsPresentationCurrent(terminalGeneration, isCurrentSource))
        {
            try
            {
                presentation!.Complete(revision, processed, outcomes.Count(result => result?.Success == true),
                    outcome, processingError?.Message);
            }
            catch (Exception error) { presentationFailures.Add(error); }
        }
        if (IsPresentationCurrent(terminalGeneration, isCurrentSource))
        {
            try { _reportProgress(source, 100.0 * processed / entries.Length); }
            catch (Exception error) { presentationFailures.Add(error); }
        }
        if (escapedError is not null)
        {
            ExceptionDispatchInfo.Throw(escapedError);
        }
        if (presentationFailures.Count > 0)
        {
            // Existing processing failures stay handled unless another failure must also be retained.
            if (processingError is not null) { presentationFailures.Insert(0, processingError); }
            var presentationError = presentationFailures.Count == 1 ? presentationFailures[0]
                : new AggregateException("Script export presentation failed.", presentationFailures);
            ExceptionDispatchInfo.Capture(presentationError).Throw();
        }
    }

    /// <summary>Fences each row or native callback by its original job and source after possible reentry.</summary>
    /// <param name="generation">The job or terminal-reconciliation generation.</param>
    /// <param name="isCurrentSource">Tests the original source, never a replacement owner.</param>
    /// <returns>Whether this job still owns presentation after the source predicate returns.</returns>
    private bool IsPresentationCurrent(long generation, Func<bool> isCurrentSource)
    {
        if (_disposed || _jobGeneration != generation || !isCurrentSource())
        {
            return false;
        }
        return !_disposed && _jobGeneration == generation;
    }

}
