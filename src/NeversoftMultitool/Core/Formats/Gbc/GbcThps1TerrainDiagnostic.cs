// SPDX-License-Identifier: 0BSD
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Shows one original THPS1 raw terrain class word per tile in authored map order.</summary>
internal static class GbcThps1TerrainDiagnostic
{
    internal static DecodedImage Render(GbcThps1LevelCatalog.Level level, ReadOnlySpan<byte> tiles,
        ReadOnlySpan<byte> attributes, ReadOnlySpan<byte> verifiedRom, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var offset = GbcThps1TerrainCatalog.ClassTableOffset(verifiedRom, level.Index);
        var table = verifiedRom.Slice(offset, GbcThps1TerrainCatalog.ClassTableByteCount);
        var pixels = new byte[checked(tiles.Length * 4)];
        var width = level.WidthTiles;
        for (var row = 0; row < level.HeightTiles; row++)
        {
            token.ThrowIfCancellationRequested();
            for (var column = 0; column < width; column++)
            {
                var tileIndex = row * width + column;
                var wordOffset = GbcThps1TerrainCatalog.ClassIndex(tiles[tileIndex], attributes[tileIndex]) * sizeof(ushort);
                var low = table[wordOffset];
                var high = table[wordOffset + 1];
                var pixel = tileIndex * 4;
                GbcTerrainDiagnosticColor.Write(pixels.AsSpan(pixel, 4), low, high);
            }
        }

        token.ThrowIfCancellationRequested();
        return new DecodedImage(width, level.HeightTiles, pixels);
    }
}
