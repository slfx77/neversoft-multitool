using System.Collections.ObjectModel;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Registers the existing model writer service without changing processing, publication or ownership.</summary>
internal static class ModelExportOperations
{
    /// <summary>Immutable output format, executable identifier and display-key metadata.</summary>
    private static readonly ReadOnlyCollection<(MeshOutputFormat Format, string Id, string NameKey)> _formats =
        Array.AsReadOnly<(MeshOutputFormat Format, string Id, string NameKey)>(
        [
            (MeshOutputFormat.Glb, "model.export.glb", "Model.Export.Glb"),
            (MeshOutputFormat.Blend, "model.export.blend", "Model.Export.Blend"),
            (MeshOutputFormat.Both, "model.export.both", "Model.Export.Both")
        ]);

    /// <summary>Registers every declared output using one original writer pair without preparing models or locating Blender.</summary>
    /// <param name="registry">The application registry composed before workflow execution.</param>
    /// <exception cref="ArgumentNullException">The registry is null.</exception>
    /// <exception cref="ArgumentException">A declared operation identifier is already registered.</exception>
    internal static void Register(CapabilityRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        Register(registry, new GltfModelExporter(), new BlendModelExporter());
    }

    /// <summary>Registers the same service dispatch around a borrowed writer pair.</summary>
    /// <param name="registry">The application registry composed before workflow execution.</param>
    /// <param name="glbExporter">The existing GLB exporter retained by its caller.</param>
    /// <param name="blendExporter">The existing Blender exporter retained by its caller.</param>
    /// <exception cref="ArgumentNullException">The registry or a borrowed writer is null.</exception>
    /// <exception cref="ArgumentException">A declared operation identifier is already registered.</exception>
    /// <remarks>Registration performs no model reads, codec probes, source acquisition or writer execution.
    /// Blender requirements describe production execution, not the current availability of a borrowed test writer.</remarks>
    internal static void Register(CapabilityRegistry registry, IModelExporter glbExporter, IModelExporter blendExporter)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(glbExporter);
        ArgumentNullException.ThrowIfNull(blendExporter);
        foreach (var format in _formats)
        {
            RegisterFormat(registry, format, glbExporter, blendExporter);
        }
    }

    /// <summary>Executes the matching registration while forwarding the original writer request and publication observer.</summary>
    /// <param name="document">The exact prepared model retained by the original workflow.</param>
    /// <param name="request">The unchanged output options and original processing token.</param>
    /// <param name="onPublished">The borrowed observer receiving confirmed writer results in the original order.</param>
    /// <returns>The existing complete writer result after all selected outputs succeed.</returns>
    /// <exception cref="ArgumentNullException">The document or writer request is null.</exception>
    /// <exception cref="Exception">The original writer, observer or cancellation failure propagates unchanged.</exception>
    /// <remarks>Only the matching registration is constructed. Unknown formats retain the service's existing
    /// validation and failure behavior. Call from the existing CLI or processing worker, never the UI thread.</remarks>
    internal static MeshExportResult Execute(ModelDocument document, MeshExportRequest request,
        Action<MeshExportResult>? onPublished = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);
        foreach (var format in _formats)
        {
            if (request.Format != format.Format)
            {
                continue;
            }
            var registry = new CapabilityRegistry();
            RegisterFormat(registry, format, new GltfModelExporter(), new BlendModelExporter());
            return registry.ExecuteAsync<ModelExportOperationRequest, MeshExportResult>(format.Id,
                new ModelExportOperationRequest(document, request, onPublished), request.CancellationToken)
                .GetAwaiter().GetResult();
        }
        return ModelExportService.Export(document, request, onPublished);
    }

    /// <summary>Uses one metadata and admission implementation for composition and individual worker dispatch.</summary>
    /// <param name="registry">The application or single-item registry.</param>
    /// <param name="format">The immutable output format and display metadata.</param>
    /// <param name="glbExporter">The borrowed original GLB writer.</param>
    /// <param name="blendExporter">The borrowed original Blender writer.</param>
    private static void RegisterFormat(CapabilityRegistry registry,
        (MeshOutputFormat Format, string Id, string NameKey) format, IModelExporter glbExporter,
        IModelExporter blendExporter)
    {
        registry.Register<ModelExportOperationRequest, MeshExportResult>(
            new OperationCapability(format.Id, format.NameKey, ["model"], ["windows", "linux", "macos"],
                format.Format == MeshOutputFormat.Glb ? [] : ["blender"]),
            new ModelFormatExportOperation(format.Format, glbExporter, blendExporter));
    }
}
