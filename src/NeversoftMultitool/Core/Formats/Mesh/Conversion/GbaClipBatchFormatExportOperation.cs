using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Admits a declared GBA batch format while preserving the original ordered fail-stop and cancellation receipts.</summary>
internal sealed class GbaClipBatchFormatExportOperation :
    IExecutableOperation<IReadOnlyList<GbaClipExportRequest>, GbaClipExportBatchResult>
{
    /// <summary>The exact output format accepted by this batch registration.</summary>
    private readonly MeshOutputFormat _format;

    /// <summary>The original batch implementation with its borrowed clip handler; results remain local to each execution.</summary>
    private readonly GbaClipExportBatchOperation _operation;

    /// <summary>Captures the output format and delegates processing to the original batch implementation.</summary>
    /// <param name="format">The registered GLB, Blender or combined output choice.</param>
    /// <param name="handler">The existing borrowed clip handler used by Shared sequencing.</param>
    /// <exception cref="ArgumentNullException">The clip handler is null.</exception>
    internal GbaClipBatchFormatExportOperation(MeshOutputFormat format,
        IExecutableOperation<GbaClipExportRequest, GbaClipExportResult> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _format = format;
        _operation = new GbaClipExportBatchOperation(handler);
    }

    /// <summary>Validates only format metadata before delegating the original batch plan and token unchanged.</summary>
    /// <param name="request">The original ordered clip occurrences retained by the caller's existing source leases.</param>
    /// <param name="cancellationToken">The original processing token retained in any returned cancellation failure.</param>
    /// <returns>The original plan, confirmed outputs, skipped clips and exact fail-stop interruption.</returns>
    /// <exception cref="ArgumentNullException">The plan or an admitted clip is null.</exception>
    /// <exception cref="ArgumentException">An admitted clip requests another output format.</exception>
    /// <remarks>A token canceled before admission delegates directly to the existing batch, which returns its
    /// original cancellation receipt rather than throwing. No source is opened by format admission; batch
    /// execution retains original Viewer or Interchange intent, naming and per-clip failure behavior.</remarks>
    public Task<GbaClipExportBatchResult> ExecuteAsync(IReadOnlyList<GbaClipExportRequest> request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!cancellationToken.IsCancellationRequested)
        {
            foreach (var clip in request)
            {
                ArgumentNullException.ThrowIfNull(clip);
                if (clip.Format != _format)
                {
                    throw new ArgumentException($"GBA clip batch for '{_format}' does not accept format '{clip.Format}'.",
                        nameof(request));
                }
            }
        }
        return _operation.ExecuteAsync(request, cancellationToken);
    }
}
