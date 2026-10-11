using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Invokes a borrowed exporter callback at the real service's writer boundary without starting Blender.</summary>
/// <param name="export">The writer action and result or original failure supplied by the owning test.</param>
internal sealed class ModelExportTestExporter(Func<ModelDocument, MeshExportRequest, MeshExportResult> export)
    : IModelExporter
{
    /// <summary>Forwards the original document and request without taking ownership or normalizing failures.</summary>
    /// <param name="document">The original prepared model.</param>
    /// <param name="request">The original output plan and cancellation token.</param>
    /// <returns>The callback's exact result.</returns>
    public MeshExportResult Export(ModelDocument document, MeshExportRequest request) => export(document, request);
}
