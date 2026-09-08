namespace NeversoftMultitool.Core.Formats.Texture.Nds;

/// <summary>Nintendo DS GX texture formats, as encoded in TEXIMAGE_PARAM bits 26-28.</summary>
public enum NdsTextureFormat
{
    None = 0,
    A3I5 = 1,
    Palette4 = 2,
    Palette16 = 3,
    Palette256 = 4,
    Compressed4X4 = 5,
    A5I3 = 6,
    Direct16 = 7
}
