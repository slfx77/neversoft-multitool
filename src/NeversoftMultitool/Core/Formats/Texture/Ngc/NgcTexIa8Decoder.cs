// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Texture.Ngc;

/// <summary>Decodes GX IA8 tiles containing interleaved alpha and intensity bytes.</summary>
internal static class NgcTexIa8Decoder
{
    private const int TileSize = 4;
    private const int TileBytes = 32;

    internal static byte[] DecodeToRgba(ReadOnlySpan<byte> data, int width, int height)
    {
        // The texture reader validates the dimensions and full mip chain first. Only the base mip is exported.
        var pixels = new byte[checked(width * height * 4)];
        var tileOffset = 0;
        for (var tileY = 0; tileY < height; tileY += TileSize)
        {
            for (var tileX = 0; tileX < width; tileX += TileSize)
            {
                for (var row = 0; row < TileSize && tileY + row < height; row++)
                {
                    for (var column = 0; column < TileSize && tileX + column < width; column++)
                    {
                        var source = tileOffset + (row * TileSize + column) * 2;
                        var destination = ((tileY + row) * width + tileX + column) * 4;
                        var intensity = data[source + 1];
                        pixels.AsSpan(destination, 3).Fill(intensity);
                        pixels[destination + 3] = data[source];
                    }
                }

                tileOffset += TileBytes;
            }
        }

        return pixels;
    }
}
