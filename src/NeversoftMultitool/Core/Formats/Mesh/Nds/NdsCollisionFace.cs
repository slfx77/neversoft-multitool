namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>One collision face: three vertices, a volume tag and a surface word.</summary>
/// <param name="VolumeKind">
///     Low nibble of the tag word. Zero for an ordinary collision face; non-zero marks
///     a member of a gameplay volume.
/// </param>
/// <param name="VolumeId">
///     The tag word's top 12 bits. Constant across a volume's faces (1,477 of 1,488
///     components), so it identifies the volume — but the values are not dense
///     ordinals, so what they are a handle INTO is unresolved.
/// </param>
/// <param name="Surface">
///     The raw surface word. Its low byte is a small terrain code and its high byte a
///     group id; only the low-nibble read is code-proven, and only on Sk8land — see
///     <see cref="NdsCollisionFile" />.
/// </param>
public readonly record struct NdsCollisionFace(
    int V0,
    int V1,
    int V2,
    int VolumeKind,
    int VolumeId,
    ushort Surface)
{
    /// <summary>True when the face belongs to a gameplay volume rather than the surface.</summary>
    public bool IsVolume => VolumeKind != 0;
}
