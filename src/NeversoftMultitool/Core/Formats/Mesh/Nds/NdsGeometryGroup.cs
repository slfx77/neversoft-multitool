namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>Triangles sharing one render state, grouped for mesh export.</summary>
public sealed class NdsGeometryGroup
{
    public NdsMaterialKey Material { get; init; }
    public List<NdsVertex> Vertices { get; } = [];
    internal List<NdsAuthoredNormal>? BindNormals { get; set; }
    public List<int> Indices { get; } = [];
    internal List<uint>? PolygonOrdinals { get; set; }
    internal bool UsesUnresolvedVertexState { get; set; }
}
