using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Uses Shared sequencing to retain GBA per-clip results without changing the existing fail-stop or input ownership policy.</summary>
/// <param name="handler">Borrowed single-clip processing implementation; no source, cancellation or job owner is created.</param>
internal sealed class GbaClipExportBatchOperation(IExecutableOperation<GbaClipExportRequest, GbaClipExportResult> handler)
    : IExecutableOperation<IReadOnlyList<GbaClipExportRequest>, GbaClipExportBatchResult>
{
    /// <summary>Executes captured clips in order and records interruption without losing earlier files or skipped clips.</summary>
    /// <param name="request">Finite selected plan; the caller retains all source leases until this task drains.</param>
    /// <param name="cancellationToken">Original UI or CLI processing token.</param>
    /// <returns>Confirmed outcomes and the exact original interruption; later clips remain unstarted.</returns>
    /// <exception cref="ArgumentNullException">The request or handler is null.</exception>
    public async Task<GbaClipExportBatchResult> ExecuteAsync(IReadOnlyList<GbaClipExportRequest> request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(handler);
        List<SequentialOperationItemResult<GbaClipExportRequest, GbaClipExportResult>> results = [];
        int? active = null;
        var plan = new SequentialOperationRequest<GbaClipExportRequest, GbaClipExportResult>(request,
            (index, _) => active = index, results.Add);
        Exception? failure = null;
        try
        {
            await new SequentialOperation<GbaClipExportRequest, GbaClipExportResult>(handler)
                .ExecuteAsync(plan, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
            // Shared preserves a normal return when cancellation wins before its completion observer.
            if (error is OperationCanceledException &&
                error.Data[SequentialOperation<GbaClipExportRequest, GbaClipExportResult>.ReturnedResultDataKey]
                    is SequentialOperationItemResult<GbaClipExportRequest, GbaClipExportResult> returned)
            {
                results.Add(returned);
            }
        }

        var interrupted = failure is not null && active is { } index &&
            !results.Any(item => item.Index == index) ? active : null;
        return new(plan.Items, results, interrupted, failure);
    }
}
