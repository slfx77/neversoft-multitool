namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Passes an original GBA clip and confirmed-publication observer through registration without owning the source.</summary>
/// <param name="Clip">The exact selected clip, source, import name, output plan and Viewer or Interchange intent.</param>
/// <param name="OnPublished">The borrowed observer receiving each writer's normally returned result.</param>
internal sealed record GbaClipExportOperationRequest(GbaClipExportRequest Clip,
    Action<MeshExportResult>? OnPublished = null);
