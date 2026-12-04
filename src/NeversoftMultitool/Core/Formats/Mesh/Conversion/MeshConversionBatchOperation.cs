using System.Collections.ObjectModel;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Adapts the existing mesh converter to Shared sequencing while retaining results before observer cancellation.</summary>
/// <remarks>One sequential caller executes each captured occurrence once. Source ownership remains with its workflow.</remarks>
internal sealed class MeshConversionBatchOperation : IExecutableOperation<int, MeshConversionItemResult>
{
    private readonly Func<int, CancellationToken, Action<MeshExportResult>, MeshExportResult> _convert;
    private readonly Action<Exception>? _captureInputFailure;
    private readonly SequentialOperationItemResult<int, MeshConversionItemResult>?[] _results;

    /// <summary>Captures the existing converter and reserves result slots for the exact ordered input occurrences.</summary>
    /// <param name="count">The captured number of input occurrences, including distinct rows with equal names.</param>
    /// <param name="convert">Executes the original converter and output plan for one occurrence.</param>
    /// <param name="captureInputFailure">Retains failed input prerequisites before an error becomes a result or cancellation; ownership stays with the admitted workflow.</param>
    internal MeshConversionBatchOperation(int count, Func<int, CancellationToken, MeshExportResult> convert,
        Action<Exception>? captureInputFailure = null)
        : this(count, (index, token, _) => convert(index, token), captureInputFailure)
    {
        ArgumentNullException.ThrowIfNull(convert);
    }

    /// <summary>Captures a converter that reports confirmed writer returns before later writes can fail.</summary>
    /// <param name="count">The captured number of ordered input occurrences.</param>
    /// <param name="convert">Executes the original output plan and synchronously reports each confirmed writer result.</param>
    /// <param name="captureInputFailure">Retains failed input prerequisites after confirmed-output receipts are saved and before interruption propagates.</param>
    /// <remarks>The converter invokes its publication callback on the current converter thread and must not retain it.</remarks>
    /// <exception cref="ArgumentNullException">The converter is null.</exception>
    internal MeshConversionBatchOperation(int count,
        Func<int, CancellationToken, Action<MeshExportResult>, MeshExportResult> convert,
        Action<Exception>? captureInputFailure = null)
    {
        ArgumentNullException.ThrowIfNull(convert);
        _convert = convert;
        _captureInputFailure = captureInputFailure;
        _results = new SequentialOperationItemResult<int, MeshConversionItemResult>?[count];
        Results = Array.AsReadOnly(_results);
    }

    /// <summary>Gets results in input order; unstarted occurrences and cancellations without published output remain null.</summary>
    /// <remarks>Read after execution drains. Confirmed paths and diagnostics survive later writer failures, cancellation and failing observers.</remarks>
    internal IReadOnlyList<SequentialOperationItemResult<int, MeshConversionItemResult>?> Results { get; }

    /// <summary>Runs and records one conversion before Shared's post-handler cancellation or observer checks.</summary>
    /// <param name="index">The original input occurrence index.</param>
    /// <param name="cancellationToken">The owning job token passed unchanged to the original converter.</param>
    /// <returns>Confirmed paths, diagnostics and triangle accounting, including earlier publications before per-item failure.</returns>
    /// <exception cref="OperationCanceledException">The job is canceled before admission or its converter is interrupted.</exception>
    /// <exception cref="Exception">A native process still owns prerequisites and prevents the next conversion.</exception>
    public Task<MeshConversionItemResult> ExecuteAsync(int index, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        List<string> publishedPaths = [];
        List<string> publishedWarnings = [];
        MeshConversionItemResult result;
        try
        {
            var exported = _convert(index, cancellationToken,
                published =>
                {
                    publishedPaths.AddRange(published.OutputPaths);
                    publishedWarnings.AddRange(published.Warnings);
                });
            if (exported.OutputPaths.Count == 0)
            {
                throw new InvalidOperationException("Mesh conversion produced no output.");
            }

            result = new(exported.Triangles, null)
            {
                OutputPaths = SnapshotStrings(exported.OutputPaths),
                // A normal combined return already includes each writer's diagnostics. Callback snapshots are
                // reserved for interruption, so successful Both exports do not repeat those same warnings.
                Warnings = SnapshotStrings(exported.Warnings)
            };
        }
        catch (Exception error)
        {
            result = new(0, error)
            {
                OutputPaths = SnapshotStrings(publishedPaths),
                Warnings = SnapshotStrings(publishedWarnings)
            };
            var canceled = error is OperationCanceledException && cancellationToken.IsCancellationRequested;
            var pendingWorker = error.Data[MediaInputRetirement.ProcessRetirementDataKey] is IAsyncDisposable;
            if (publishedPaths.Count > 0 || pendingWorker && !canceled)
            {
                _results[index] = new(index, index, result);
            }
            _captureInputFailure?.Invoke(error);
            if (canceled || pendingWorker)
            {
                throw;
            }
        }

        _results[index] = new(index, index, result);
        return Task.FromResult(result);
    }

    /// <summary>Copies confirmed paths or complete diagnostics without retaining mutable writer-owned collections.</summary>
    /// <param name="values">The original path or diagnostic strings, in confirmed writer order.</param>
    /// <returns>An independent read-only snapshot without deduplication or diagnostic truncation.</returns>
    private static ReadOnlyCollection<string> SnapshotStrings(IEnumerable<string> values)
    {
        return Array.AsReadOnly(values.ToArray());
    }
}
