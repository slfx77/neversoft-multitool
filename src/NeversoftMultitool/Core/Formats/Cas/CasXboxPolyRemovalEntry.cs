namespace NeversoftMultitool.Core.Formats.Cas;

/// <summary>
///     Xbox records pack the mesh load order and three triangle vertex indices into two raw words.
/// </summary>
public sealed record CasXboxPolyRemovalEntry(uint Mask, uint Data0, uint Data1)
    : CasPolyRemovalEntry(Mask)
{
    public uint MeshLoadOrder => Data0 >> 16;

    public ushort[] VertexIndices =>
    [
        (ushort)(Data0 & 0xFFFF),
        (ushort)(Data1 >> 16),
        (ushort)(Data1 & 0xFFFF)
    ];
}
