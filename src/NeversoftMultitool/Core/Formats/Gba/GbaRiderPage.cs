namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>A rebuilt page: 64x64 palette indices plus the 256-entry palette they index.</summary>
public readonly record struct GbaRiderPage(byte[] Indices, ushort[] Palette, IReadOnlyList<GbaRiderPart> Parts)
{
    public const int Size = 64;

    /// <summary>The page as RGBA, palette index 0 transparent the way the console treats it.</summary>
    public byte[] ToRgba()
    {
        var rgba = new byte[Size * Size * 4];
        for (var i = 0; i < Size * Size; i++)
        {
            var index = Indices[i];
            var colour = Palette[index];
            // BGR555 -> RGB888, replicating the top bits into the low ones.
            var r = (colour & 0x1F) << 3;
            var g = ((colour >> 5) & 0x1F) << 3;
            var b = ((colour >> 10) & 0x1F) << 3;
            rgba[i * 4] = (byte)(r | (r >> 5));
            rgba[i * 4 + 1] = (byte)(g | (g >> 5));
            rgba[i * 4 + 2] = (byte)(b | (b >> 5));
            rgba[i * 4 + 3] = index == 0 ? (byte)0 : (byte)255;
        }

        return rgba;
    }
}
