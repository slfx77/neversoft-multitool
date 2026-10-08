namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Confirmed mesh conversion accounting without retaining model or rendered payloads.</summary>
/// <param name="Triangles">The successful export's triangle count, or zero for a failed item.</param>
/// <param name="Error">The original per-item failure, or null after at least one output was produced.</param>
internal sealed record MeshConversionItemResult(int Triangles, Exception? Error);
