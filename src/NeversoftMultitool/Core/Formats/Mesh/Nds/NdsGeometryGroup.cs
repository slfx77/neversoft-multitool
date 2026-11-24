namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>A run of triangles sharing one render state.</summary>
public sealed class NdsGeometryGroup
{
    public NdsMaterialKey Material { get; init; }
    public List<NdsVertex> Vertices { get; } = [];
    public List<int> Indices { get; } = [];
    internal bool UsesUnresolvedVertexState { get; set; }
}
