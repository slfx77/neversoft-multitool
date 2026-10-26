namespace NeversoftMultitool.Core.Formats.Texture.Psx;

public sealed class PsxTextureHeader
{
    public uint Unk { get; set; }
    public uint PalSize { get; set; }
    public uint TexId { get; set; }
    public uint Index { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public uint PixelFormat { get; set; }
    public uint Size { get; set; }
    public long Offset { get; set; }
    public long TextureOffset { get; set; }
    /// <summary>Xbox detail-table index when source flag 0x200 is present.</summary>
    public uint? DetailIndex { get; set; }
    /// <summary>Xbox detail-stage UV multiplier, retained without normalization.</summary>
    public float? DetailUvScale { get; set; }
}
