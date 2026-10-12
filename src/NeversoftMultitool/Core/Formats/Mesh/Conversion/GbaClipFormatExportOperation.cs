using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Admits one GBA output format while retaining the original clip parser, writer and publication observer.</summary>
internal sealed class GbaClipFormatExportOperation :
    IExecutableOperation<GbaClipExportOperationRequest, GbaClipExportResult>
{
    /// <summary>The exact output format accepted by this registration.</summary>
    private readonly MeshOutputFormat _format;

    /// <summary>The existing clip handler borrowed without taking source or writer ownership.</summary>
    private readonly GbaClipExportOperation _operation;

    /// <summary>Captures one declared format and the original clip handler.</summary>
    /// <param name="format">The registered GLB, Blender or combined output choice.</param>
    /// <param name="operation">The unchanged handler retained by its caller.</param>
    /// <exception cref="ArgumentNullException">The handler is null.</exception>
    internal GbaClipFormatExportOperation(MeshOutputFormat format, GbaClipExportOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        _format = format;
        _operation = operation;
    }

    /// <summary>Rejects a foreign output format before source access and forwards the exact clip, observer and token.</summary>
    /// <param name="request">The original clip and borrowed publication observer.</param>
    /// <param name="cancellationToken">The original processing token forwarded without linking or replacement.</param>
    /// <returns>The original clip result, including Viewer skips or complete writer accounting.</returns>
    /// <exception cref="ArgumentNullException">The request, clip or source is null.</exception>
    /// <exception cref="ArgumentException">The clip's output format differs from this registration.</exception>
    /// <exception cref="OperationCanceledException">The original processing token is canceled.</exception>
    /// <remarks>Viewer and Interchange intent, static-pose fallback and output naming remain with the existing handler.
    /// Parser, writer and observer failures propagate unchanged while the caller retains source prerequisites.</remarks>
    public Task<GbaClipExportResult> ExecuteAsync(GbaClipExportOperationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Clip);
        ArgumentNullException.ThrowIfNull(request.Clip.Source);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Clip.Format != _format)
        {
            throw new ArgumentException($"GBA clip operation for '{_format}' does not accept format '{request.Clip.Format}'.",
                nameof(request));
        }
        return _operation.ExecuteAsync(request.Clip, request.OnPublished, cancellationToken);
    }
}
