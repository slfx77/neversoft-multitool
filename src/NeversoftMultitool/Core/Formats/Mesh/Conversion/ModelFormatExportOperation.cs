using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Admits one declared output format and original token before executing the existing model writer service.</summary>
internal sealed class ModelFormatExportOperation : IExecutableOperation<ModelExportOperationRequest, MeshExportResult>
{
    /// <summary>The exact output format accepted by this registration.</summary>
    private readonly MeshOutputFormat _format;

    /// <summary>The original GLB writer, borrowed without changing its lifetime.</summary>
    private readonly IModelExporter _glbExporter;

    /// <summary>The original Blender writer, borrowed without changing its lifetime.</summary>
    private readonly IModelExporter _blendExporter;

    /// <summary>Captures one output format and the existing service's borrowed writer pair.</summary>
    /// <param name="format">The registered GLB, Blender or combined output choice.</param>
    /// <param name="glbExporter">The existing GLB writer.</param>
    /// <param name="blendExporter">The existing Blender writer.</param>
    /// <exception cref="ArgumentNullException">A borrowed writer is null.</exception>
    internal ModelFormatExportOperation(MeshOutputFormat format, IModelExporter glbExporter,
        IModelExporter blendExporter)
    {
        ArgumentNullException.ThrowIfNull(glbExporter);
        ArgumentNullException.ThrowIfNull(blendExporter);
        _format = format;
        _glbExporter = glbExporter;
        _blendExporter = blendExporter;
    }

    /// <summary>Preserves the exact document, writer request and observer after format and token admission.</summary>
    /// <param name="request">The borrowed model, unchanged output options and publication observer.</param>
    /// <param name="cancellationToken">The same original token carried by the writer request.</param>
    /// <returns>The service's unchanged writer result after all selected writers and observers return.</returns>
    /// <exception cref="ArgumentNullException">The request, model or writer request is null.</exception>
    /// <exception cref="ArgumentException">The output format or invoking token differs from this registration.</exception>
    /// <exception cref="OperationCanceledException">The original processing token is canceled.</exception>
    /// <remarks>Writer and observer failures propagate unchanged. No request clone, source owner or cancellation
    /// owner is created; the caller retains the document and all source prerequisites throughout execution.</remarks>
    public Task<MeshExportResult> ExecuteAsync(ModelExportOperationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Document);
        ArgumentNullException.ThrowIfNull(request.Export);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Export.Format != _format)
        {
            throw new ArgumentException($"Model operation for '{_format}' does not accept format '{request.Export.Format}'.",
                nameof(request));
        }
        if (request.Export.CancellationToken != cancellationToken)
        {
            throw new ArgumentException("Model operation must use the original writer request cancellation token.",
                nameof(cancellationToken));
        }
        return Task.FromResult(ModelExportService.Export(request.Document, request.Export, request.OnPublished,
            _glbExporter, _blendExporter));
    }
}
