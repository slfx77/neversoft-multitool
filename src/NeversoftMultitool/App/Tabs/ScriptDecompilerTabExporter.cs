using System.Diagnostics;
using Microsoft.UI.Dispatching;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Script;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Core.Workflows;

namespace NeversoftMultitool;

/// <summary>Adapts script inputs to shared job execution and drains accepted exports before retirement.</summary>
internal sealed class ScriptDecompilerTabExporter : IAsyncDisposable
{
    private readonly ExclusiveWorkflowOperation _operation;
    private readonly Action<string, object?[]> _reportStatus;
    private readonly Action<double> _reportProgress;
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
    public ValueTask DisposeAsync()
    {
        _disposed = true;
        var drain = _operation.DisposeAsync();
        _cancellation?.Cancel();
        return drain;
    }

    /// <summary>Requests cancellation without releasing inputs while the parser or writer is using them.</summary>
    public void Cancel() => _cancellation?.Cancel();

    /// <summary>Captures the original rows, cached parses and output plan before asynchronous work begins.</summary>
    /// <param name="parentFiles">Rows visible when export was requested.</param>
    /// <param name="outputDir">The destination, independent of later navigation.</param>
    /// <param name="dispatcher">The owning UI queue.</param>
    /// <param name="isCurrentSource">Rejects presentation after source replacement.</param>
    /// <param name="progressTitle">Localized independent job title.</param>
    /// <returns>The complete operation, or immediate completion if busy or retired.</returns>
    public Task ExportAsync(IReadOnlyList<IListEntry> parentFiles, string outputDir,
        DispatcherQueue dispatcher, Func<bool> isCurrentSource, string progressTitle) =>
        _operation.RunAsync(() => ExportCapturedAsync(parentFiles, outputDir, dispatcher, isCurrentSource, progressTitle));

    /// <summary>Runs the existing name policy and shared sequential processor off the UI thread.</summary>
    /// <param name="parentFiles">Rows captured synchronously before the first await.</param>
    /// <param name="outputDir">The captured output directory.</param>
    /// <param name="dispatcher">Queue for guarded presentation updates.</param>
    /// <param name="isCurrentSource">Tests the caller's source generation.</param>
    /// <param name="progressTitle">The localized independent progress title.</param>
    /// <returns>Completion after processing and status publication; earlier successful files are preserved.</returns>
    private async Task ExportCapturedAsync(IReadOnlyList<IListEntry> parentFiles, string outputDir,
        DispatcherQueue dispatcher, Func<bool> isCurrentSource, string progressTitle)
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
            if (!_disposed && isCurrentSource())
            {
                _reportStatus("Status.ScriptExportComplete", [processed - failures, failures, stopwatch.Elapsed.TotalSeconds]);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!_disposed && isCurrentSource())
            {
                _reportStatus("Status.ScriptExportCanceled", []);
            }
        }
        catch (Exception error)
        {
            if (!_disposed && isCurrentSource())
            {
                _reportStatus("Status.ScriptExportFailed", [error.Message]);
            }
            else
            {
                Trace.TraceError("Script export failed during source retirement: {0}", error);
            }
        }
        finally
        {
            _cancellation = null;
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
}
