using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Retains confirmed render outputs while Shared sequences the original ordered input occurrences.</summary>
/// <remarks>One sequential caller executes each occurrence once. Renderers and source leases remain caller-owned.</remarks>
internal sealed class MeshRenderBatchOperation : IExecutableOperation<int, MeshRenderItemResult>
{
    private readonly Func<int, CancellationToken, Action<string>, Task> _render;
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
        : this(count, AdaptRenderer(count, render), captureInputFailure)
    {
    }

    /// <summary>Captures an asynchronous renderer while retaining the same publication and failure contract.</summary>
    /// <param name="count">The immutable input occurrence count.</param>
    /// <param name="render">Completes only after its native work, writes and publication callbacks drain.</param>
    /// <param name="captureInputFailure">Retains failed prerequisites after the renderer publishes their ownership markers.</param>
    private MeshRenderBatchOperation(int count, Func<int, CancellationToken, Action<string>, Task> render,
        Action<Exception>? captureInputFailure)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentNullException.ThrowIfNull(render);
        _render = render;
        _captureInputFailure = captureInputFailure;
        _results = new SequentialOperationItemResult<int, MeshRenderItemResult>?[count];
        Results = Array.AsReadOnly(_results);
    }

    /// <summary>Creates the existing render operation for a fully awaited native or asynchronous writer.</summary>
    /// <param name="count">The immutable input occurrence count.</param>
    /// <param name="render">Reports each complete file before starting another and does not retain the callback after return.</param>
    /// <param name="captureInputFailure">Observes the original failure after results and retirement markers are available.</param>
    /// <returns>One operation with the same result slots and partial-success rules as synchronous rendering.</returns>
    internal static MeshRenderBatchOperation CreateAsync(int count,
        Func<int, CancellationToken, Action<string>, Task> render, Action<Exception>? captureInputFailure = null)
        => new(count, render, captureInputFailure);

    /// <summary>Adapts the original synchronous renderer without scheduling a second worker or changing argument admission.</summary>
    /// <param name="count">Validated first, retaining the existing constructor's error precedence.</param>
    /// <param name="render">The original synchronous render and publication delegate.</param>
    /// <returns>A callback that completes immediately after the synchronous renderer returns.</returns>
    private static Func<int, CancellationToken, Action<string>, Task> AdaptRenderer(int count,
        Action<int, CancellationToken, Action<string>> render)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentNullException.ThrowIfNull(render);
        return (index, token, onPublished) =>
        {
            render(index, token, onPublished);
            return Task.CompletedTask;
        };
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
        return ExecuteAdmittedAsync(index, cancellationToken);
    }

    /// <summary>Awaits one admitted renderer before reconciling complete paths, cancellation and original failures.</summary>
    /// <param name="index">The already validated original occurrence.</param>
    /// <param name="cancellationToken">The original job token, passed unchanged to rendering.</param>
    /// <returns>The settled per-item result, after all render callbacks drain.</returns>
    /// <remarks>Precondition failures remain synchronous in ExecuteAsync. A renderer failure is observed only
    /// after its awaited work finishes; partial paths are recorded before the existing failure observer runs.</remarks>
    private async Task<MeshRenderItemResult> ExecuteAdmittedAsync(int index, CancellationToken cancellationToken)
    {
        List<string> paths = [];
        MeshRenderItemResult result;
        try
        {
            await _render(index, cancellationToken, paths.Add).ConfigureAwait(false);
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
        return result;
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
