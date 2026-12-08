namespace NeversoftMultitool.Core.Formats.Texture.Ngc;

internal readonly record struct NgcTexEntry(
    uint Magic,
    uint Checksum,
    int Width,
    int Height,
    byte WidthPadding,
    byte HeightPadding,
    byte MipCount,
    byte FormatA,
    byte FormatB,
    int DataSize,
    int DataOffset,
    int AlphaOffset)
{
    internal bool HasCompleteTileMipChain(int bytesPerTile)
    {
        if (MipCount == 0 || WidthPadding != 0 || HeightPadding != 0)
        {
            return false;
        }

        var width = Width;
        var height = Height;
        long bytes = 0;
        for (var mip = 0; mip < MipCount; mip++)
        {
            bytes += ((width + 3L) / 4) * ((height + 3L) / 4) * bytesPerTile;
            if (width == 1 && height == 1 && mip + 1 < MipCount)
            {
                return false;
            }

            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
        }

        return bytes == DataSize;
    }
}

internal sealed record NgcSeparateRgba8Image(IReadOnlyList<NgcSeparateRgba8Mip> Levels);

internal sealed record NgcSeparateRgba8Mip(int Width, int Height, byte[] Color, byte[] Side);
