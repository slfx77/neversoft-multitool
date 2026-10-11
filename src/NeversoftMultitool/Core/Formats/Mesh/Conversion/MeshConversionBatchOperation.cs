using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Adapts the existing mesh converter to Shared sequencing while retaining results before observer cancellation.</summary>
/// <remarks>One sequential caller executes each captured occurrence once. Source ownership remains with its workflow.</remarks>
internal sealed class MeshConversionBatchOperation : IExecutableOperation<int, MeshConversionItemResult>
{
    private readonly Func<int, CancellationToken, MeshExportResult> _convert;
    private readonly Action<Exception>? _captureInputFailure;
    private readonly SequentialOperationItemResult<int, MeshConversionItemResult>?[] _results;

    /// <summary>Captures the existing converter and reserves result slots for the exact ordered input occurrences.</summary>
    /// <param name="count">The captured number of input occurrences, including distinct rows with equal names.</param>
    /// <param name="convert">Executes the original converter and output plan for one occurrence.</param>
    /// <param name="captureInputFailure">Retains failed input prerequisites before an error becomes a result or cancellation; ownership stays with the admitted workflow.</param>
    internal MeshConversionBatchOperation(int count, Func<int, CancellationToken, MeshExportResult> convert,
        Action<Exception>? captureInputFailure = null)
    {
        _convert = convert;
        _captureInputFailure = captureInputFailure;
        _results = new SequentialOperationItemResult<int, MeshConversionItemResult>?[count];
        Results = Array.AsReadOnly(_results);
    }

    /// <summary>Gets confirmed results in input order; interrupted and unstarted occurrences remain null.</summary>
    /// <remarks>Read after execution drains. Returned successes survive cancellation and failing observers.</remarks>
    internal IReadOnlyList<SequentialOperationItemResult<int, MeshConversionItemResult>?> Results { get; }

    /// <summary>Runs and records one conversion before Shared's post-handler cancellation or observer checks.</summary>
    /// <param name="index">The original input occurrence index.</param>
    /// <param name="cancellationToken">The owning job token passed unchanged to the original converter.</param>
    /// <returns>Confirmed triangle accounting or the original recoverable per-item failure.</returns>
    /// <exception cref="OperationCanceledException">The job is canceled before admission or its converter is interrupted.</exception>
    public Task<MeshConversionItemResult> ExecuteAsync(int index, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        MeshConversionItemResult result;
        try
        {
            var exported = _convert(index, cancellationToken);
            if (exported.OutputPaths.Count == 0)
            {
                throw new InvalidOperationException("Mesh conversion produced no output.");
            }

            result = new(exported.Triangles, null);
        }
        catch (Exception error)
        {
            _captureInputFailure?.Invoke(error);
            if (error is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            result = new(0, error);
        }

        _results[index] = new(index, index, result);
        return Task.FromResult(result);
    }
}
