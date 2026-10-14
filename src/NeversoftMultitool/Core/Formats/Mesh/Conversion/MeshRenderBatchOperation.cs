using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Retains confirmed render outputs while Shared sequences the original ordered input occurrences.</summary>
/// <remarks>One sequential caller executes each occurrence once. Renderers and source leases remain caller-owned.</remarks>
internal sealed class MeshRenderBatchOperation : IExecutableOperation<int, MeshRenderItemResult>
{
    private readonly Action<int, CancellationToken, Action<string>> _render;
    private readonly Action<Exception>? _captureInputFailure;
    private readonly SequentialOperationItemResult<int, MeshRenderItemResult>?[] _results;

    /// <summary>Captures a renderer that reports only normally returned, complete file writes.</summary>
    /// <param name="count">The captured input occurrence count, including distinct inputs with equal display names.</param>
    /// <param name="render">Runs one original render and reports each complete output synchronously before another write.</param>
    /// <param name="captureInputFailure">Retains failed input prerequisites with the existing admitted workflow.</param>
    /// <remarks>No callback means no confirmed output, including a renderer's deliberate no-animation skip.
    /// File existence is never evidence of publication. The renderer must not retain its callback.</remarks>
    internal MeshRenderBatchOperation(int count, Action<int, CancellationToken, Action<string>> render,
        Action<Exception>? captureInputFailure = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentNullException.ThrowIfNull(render);
        _render = render;
        _captureInputFailure = captureInputFailure;
        _results = new SequentialOperationItemResult<int, MeshRenderItemResult>?[count];
        Results = Array.AsReadOnly(_results);
    }

    /// <summary>Gets independent result snapshots after execution drains, including partial multi-view publications.</summary>
    /// <remarks>Unstarted inputs and canceled inputs without a confirmed output remain null. Ordinary skips are recorded.</remarks>
    internal IReadOnlyList<SequentialOperationItemResult<int, MeshRenderItemResult>?> Results { get; }

    /// <summary>Records complete writes before cancellation or completion observers can discard the ordinary return.</summary>
    /// <param name="index">The original captured input occurrence index.</param>
    /// <param name="cancellationToken">The job token passed unchanged to the original renderer adapter.</param>
    /// <returns>The confirmed paths and original per-item error, or an empty successful result for a deliberate skip.</returns>
    /// <exception cref="OperationCanceledException">The job is canceled before admission or interrupts its renderer.</exception>
    public Task<MeshRenderItemResult> ExecuteAsync(int index, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _results.Length);
        List<string> paths = [];
        MeshRenderItemResult result;
        try
        {
            _render(index, cancellationToken, paths.Add);
            result = new(Array.AsReadOnly(paths.ToArray()), null);
        }
        catch (Exception error)
        {
            result = new(Array.AsReadOnly(paths.ToArray()), error);
            var canceled = error is OperationCanceledException && cancellationToken.IsCancellationRequested;
            if (!canceled || paths.Count > 0)
            {
                _results[index] = new(index, index, result);
            }
            _captureInputFailure?.Invoke(error);
            if (canceled)
            {
                throw;
            }
        }

        _results[index] = new(index, index, result);
        return Task.FromResult(result);
    }

    /// <summary>Preserves original render and presentation causes when terminal reporting cannot finish normally.</summary>
    /// <param name="executionFailure">An original worker failure ordinarily consumed by the existing status reporter.</param>
    /// <param name="statusFailure">An error propagating from processing or terminal status reporting.</param>
    /// <param name="completionFailure">An error from retiring the existing operation and its native display.</param>
    /// <returns>Null when the original worker failure was handled, the exact sole failure, or all distinct causes in order.</returns>
    internal static Exception? GetUnhandledFailure(Exception? executionFailure, Exception? statusFailure,
        Exception? completionFailure)
    {
        if (statusFailure is null && completionFailure is null)
        {
            return null;
        }
        var failures = new[] { executionFailure, statusFailure, completionFailure }
            .OfType<Exception>()
            .Distinct<Exception>(ReferenceEqualityComparer.Instance)
            .ToList();
        return failures.Count == 1 ? failures[0]
            : new AggregateException("Mesh rendering and presentation failed.", failures);
    }
}
