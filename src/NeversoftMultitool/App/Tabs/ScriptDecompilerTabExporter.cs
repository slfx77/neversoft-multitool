using System.Diagnostics;
using Microsoft.UI.Dispatching;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Core.Workflows;

namespace NeversoftMultitool;

/// <summary>Adapts script inputs to shared job execution and drains accepted exports before retirement.</summary>
internal sealed class ScriptDecompilerTabExporter : IAsyncDisposable
{
    private readonly ExclusiveWorkflowOperation _operation;
    private readonly Action<string, object?[]> _reportStatus;
    private readonly Action<double> _reportProgress;
    private readonly List<MediaInputLease> _failedJobLeases = [];
    private CancellationTokenSource? _cancellation;
    private long _jobGeneration;
    private bool _disposed;

    /// <summary>Borrows presentation callbacks; admission and retirement run on the UI context.</summary>
    /// <param name="refresh">Refreshes command availability when admission changes.</param>
    /// <param name="reportStatus">Displays a localized job status and its arguments.</param>
    /// <param name="reportProgress">Displays progress for the current source only.</param>
    public ScriptDecompilerTabExporter(Action refresh, Action<string, object?[]> reportStatus,
        Action<double> reportProgress)
    {
        _reportStatus = reportStatus;
        _reportProgress = reportProgress;
        _operation = new ExclusiveWorkflowOperation(refresh, refresh,
            error => _reportStatus("Status.ScriptExportFailed", [error.Message]));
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
        try { await RetireFailedJobLeasesAsync(); }
        catch (Exception error) { failures.Add(error); }
        if (failures.Count > 0)
        {
            throw new AggregateException("Script export retirement failed.", failures);
        }
    }

    /// <summary>Requests cancellation without releasing inputs while the parser or writer is using them.</summary>
    public void Cancel() => _cancellation?.Cancel();

    /// <summary>Captures the original rows, cached parses and output plan before asynchronous work begins.</summary>
    /// <param name="parentFiles">Rows visible when export was requested.</param>
    /// <param name="outputDir">The destination, independent of later navigation.</param>
    /// <param name="dispatcher">The owning UI queue.</param>
    /// <param name="source">The completed scan owner retained independently by the accepted export.</param>
    /// <param name="isCurrentSource">Rejects presentation after source replacement.</param>
    /// <param name="progressTitle">Localized independent job title.</param>
    /// <returns>The complete operation, or immediate completion if busy or retired.</returns>
    public Task ExportAsync(IReadOnlyList<IListEntry> parentFiles, string outputDir,
        DispatcherQueue dispatcher, ExploreSourceLifetime source, Func<bool> isCurrentSource, string progressTitle) =>
        _operation.RunAsync(() => ExportCapturedAsync(parentFiles, outputDir, dispatcher, source, isCurrentSource, progressTitle));

    /// <summary>Runs the existing name policy and shared sequential processor off the UI thread.</summary>
    /// <param name="parentFiles">Rows captured synchronously before the first await.</param>
    /// <param name="outputDir">The captured output directory.</param>
    /// <param name="dispatcher">Queue for guarded presentation updates.</param>
    /// <param name="source">The original completed scan, never replaced by later navigation.</param>
    /// <param name="isCurrentSource">Tests the caller's source generation.</param>
    /// <param name="progressTitle">The localized independent progress title.</param>
    /// <returns>Completion after processing and status publication; earlier successful files are preserved.</returns>
    private async Task ExportCapturedAsync(IReadOnlyList<IListEntry> parentFiles, string outputDir,
        DispatcherQueue dispatcher, ExploreSourceLifetime source, Func<bool> isCurrentSource, string progressTitle)
    {
        if (_disposed || parentFiles.Count == 0 || string.IsNullOrEmpty(outputDir))
        {
            return;
        }
        var entries = parentFiles.Cast<ScriptFileEntry>().ToArray();
        var paths = ScriptOutputPathPlanner.Plan(entries.Select(entry => new ScriptOutputPathInput(
            entry.FilePath, entry is QbFileEntry ? ScriptOutputKind.Qb : ScriptOutputKind.Trg)).ToArray());
        var requests = entries.Select((entry, index) => entry switch
        {
            QbFileEntry qb => new ScriptExportRequest(qb.Source, ScriptAssetKind.Qb, Path.Combine(outputDir, paths[index]))
                { ParsedQb = qb.CachedParsedFile },
            TrgFileEntry trg => new ScriptExportRequest(trg.Source, ScriptAssetKind.Trg, Path.Combine(outputDir, paths[index]))
                { ParsedTrg = trg.CachedParsedFile },
            _ => throw new InvalidOperationException($"Unsupported script entry type '{entry.GetType().Name}'.")
        }).ToArray();
        var lease = source.AcquireLease();
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        var generation = ++_jobGeneration;
        var stopwatch = Stopwatch.StartNew();
        var processed = 0;
        var failures = 0;
        var outcomes = new ScriptExportOutcome?[entries.Length];
        try
        {
            foreach (var entry in entries)
            {
                entry.Status = ExtractionStatus.Pending;
                entry.ExportError = "";
            }
            _reportProgress(0);
            await RetireFailedJobLeasesAsync();
            cancellation.Token.ThrowIfCancellationRequested();
            using var scope = GlobalProgress.Begin(progressTitle);
            var operation = new SequentialOperation<ScriptExportRequest, ScriptExportOutcome>(new ScriptExportOperation());
            var request = new SequentialOperationRequest<ScriptExportRequest, ScriptExportOutcome>(requests,
                starting: (index, _) => dispatcher.TryEnqueue(() =>
                {
                    if (!_disposed && _jobGeneration == generation && isCurrentSource())
                    {
                        entries[index].Status = ExtractionStatus.Processing;
                    }
                }),
                completed: item =>
                {
                    outcomes[item.Index] = item.Result;
                    var done = ++processed;
                    if (!item.Result.Success)
                    {
                        failures++;
                    }
                    scope.Report(done, entries.Length);
                    dispatcher.TryEnqueue(() =>
                    {
                        if (_disposed || _jobGeneration != generation || !isCurrentSource())
                        {
                            return;
                        }
                        entries[item.Index].Status = item.Result.Success ? ExtractionStatus.Done : ExtractionStatus.Error;
                        entries[item.Index].ExportError = item.Result.ErrorMessage ?? "";
                        _reportProgress(100.0 * done / entries.Length);
                    });
                });
            await Task.Run(() => operation.ExecuteAsync(request, cancellation.Token), cancellation.Token);
            // The captured status callback retains job authority independently of the displayed source.
            if (!_disposed)
            {
                _reportStatus("Status.ScriptExportComplete", [processed - failures, failures, stopwatch.Elapsed.TotalSeconds]);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!_disposed)
            {
                _reportStatus("Status.ScriptExportCanceled", []);
            }
        }
        catch (Exception error)
        {
            if (_disposed || !isCurrentSource())
            {
                Trace.TraceError("Script export failed during source retirement: {0}", error);
            }
            if (!_disposed)
            {
                _reportStatus("Status.ScriptExportFailed", [error.Message]);
            }
        }
        finally
        {
            _cancellation = null;
            try
            {
                await lease.DisposeAsync();
            }
            catch (Exception error)
            {
                _failedJobLeases.Add(lease);
                Trace.TraceError("Script export input retirement failed: {0}", error);
            }
            // Retire queued callbacks, then settle rows from the completed worker snapshot.
            // A canceled parser must not leave a row displaying an active export indefinitely.
            _jobGeneration++;
            if (!_disposed && isCurrentSource())
            {
                for (var index = 0; index < entries.Length; index++)
                {
                    var result = outcomes[index];
                    entries[index].Status = result switch
                    {
                        null => ExtractionStatus.Pending,
                        { Success: true } => ExtractionStatus.Done,
                        _ => ExtractionStatus.Error
                    };
                    entries[index].ExportError = result?.ErrorMessage ?? "";
                }
                _reportProgress(100.0 * processed / entries.Length);
            }
        }
    }

    /// <summary>Retries failed input retirement without losing its original cleanup handles.</summary>
    /// <returns>Completion after every retained lease has been visited; failures remain retryable.</returns>
    private async Task RetireFailedJobLeasesAsync()
    {
        List<Exception> failures = [];
        foreach (var lease in _failedJobLeases.ToArray())
        {
            try { await lease.DisposeAsync(); _failedJobLeases.Remove(lease); }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Script export input retirement failed.", failures);
        }
    }
}
