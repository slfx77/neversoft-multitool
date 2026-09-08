using NeversoftMultitool.Core.Formats.Texture.Nds;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>
///     The render state a run of triangles was drawn under. The low 16 bits of
///     <see cref="TexImageParam" /> are a VRAM address the runtime patches in, so
///     they are zero on disk and carry no meaning here; the format, size and wrap
///     bits above them do.
/// </summary>
public readonly record struct NdsMaterialKey(
    uint TexImageParam,
    uint PaletteBase,
    uint PolygonAttr,
    int TextureIndex)
{
    public int TextureWidth => 8 << (int)((TexImageParam >> 20) & 7);
    public int TextureHeight => 8 << (int)((TexImageParam >> 23) & 7);

    /// <summary>
    ///     The same GX field the texture banks encode, so it reuses their enum
    ///     rather than declaring a parallel one that could drift.
    /// </summary>
    public NdsTextureFormat TextureFormat => (NdsTextureFormat)((TexImageParam >> 26) & 7);

    public bool HasTexture => TextureFormat != NdsTextureFormat.None;

    /// <summary>TEXIMAGE_PARAM bit 16/17 repeat, 18/19 flip (mirror when repeating).</summary>
    public bool RepeatS => (TexImageParam & (1u << 16)) != 0;

    public bool RepeatT => (TexImageParam & (1u << 17)) != 0;
    public bool MirrorS => (TexImageParam & (1u << 18)) != 0;
    public bool MirrorT => (TexImageParam & (1u << 19)) != 0;

    /// <summary>Polygon alpha, 0 (wireframe) to 31 (opaque).</summary>
    public int Alpha => (int)((PolygonAttr >> 16) & 0x1F);
}
