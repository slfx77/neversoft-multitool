namespace NeversoftMultitool.Core.Formats.Texture.Nds;

/// <summary>One texture in a bank: its pixel-file id, its GX parameters, and its palette.</summary>
public sealed record NdsTextureEntry(
    uint PixelId,
    int PixelBytes,
    uint TexImageParam,
    NdsTextureFormat Format,
    int Width,
    int Height,
    bool Color0Transparent,
    ushort[] Palette)
{
    /// <summary>The name the loader composes for this texture's pixel file.</summary>
    public string PixelFileName => $".\\{PixelId:x8}.texture.bin";
}
