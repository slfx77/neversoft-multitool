namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Passes the original prepared model and writer request through executable registration without taking ownership.</summary>
/// <param name="Document">The exact prepared document retained by the caller through writer completion.</param>
/// <param name="Export">The unchanged output options and original processing token.</param>
/// <param name="OnPublished">The borrowed observer receiving each writer's normally returned result.</param>
internal sealed record ModelExportOperationRequest(ModelDocument Document, MeshExportRequest Export,
    Action<MeshExportResult>? OnPublished = null);
