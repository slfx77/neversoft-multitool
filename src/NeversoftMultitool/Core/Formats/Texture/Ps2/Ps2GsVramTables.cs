// SPDX-License-Identifier: 0BSD
// Authored hardware-map generation, replacing the historical literal tables.
// Address bits follow the already-cleared Shared Ps2GsPageMappingBuilder and
// Ps2Gs16Addressing, based on Sony GS User's Manual v6.0, sections 8.3.1-8.3.4.
// CT16S uses the separate p. 165 diagram retained in Shared's manual-literal tests.
// Historical provenance and excluded implementation paths are listed in THIRD-PARTY-NOTICES.md.

namespace NeversoftMultitool.Core.Formats.Texture.Ps2;

/// <summary>Builds the fixed GS page/block maps from hardware address bits at type initialization.</summary>
/// <remarks>
///     Array types, dimensions and separate ownership retain the existing callers' lookup and index-failure
///     behavior. This type does not select buffer pitches, interpret pixels or apply the depth-address XOR.
/// </remarks>
internal static class Ps2GsVramTables
{
    internal static readonly int[] Block32 = CreateBlocks(8, Color32Block);
    internal static readonly int[] Block16 = CreateBlocks(4, Color16Block);
    internal static readonly int[] Block16S = CreateBlocks(4, SignedColor16Block);
    internal static readonly int[] Block4 = CreateBlocks(4, Color16Block);
    internal static readonly int[] Block8 = CreateBlocks(8, Color32Block);

    internal static readonly int[,] ColumnOffset32 = CreateColumns(8, 8,
        static (x, y) => y / 2 * 16 + ColumnWord(x, y));

    internal static readonly ushort[,] ColumnOffset4 = CreateColumns(32, 16,
        static (x, y) => (ushort)(y / 4 * 128 + IndexedColumnWord(x, y) * 8 +
                                 ((x >> 3) & 3) * 2 + ((y >> 1) & 1)));

    internal static readonly byte[,] ColumnOffset8 = CreateColumns(16, 16,
        static (x, y) => (byte)(y / 4 * 64 + IndexedColumnWord(x, y) * 4 +
                               ((x >> 3) & 1) * 2 + ((y >> 1) & 1)));

    private static int[] CreateBlocks(int width, Func<int, int, int> address)
    {
        var result = new int[32];
        for (var index = 0; index < result.Length; index++)
        {
            result[index] = address(index % width, index / width);
        }

        return result;
    }

    private static T[,] CreateColumns<T>(int width, int height, Func<int, int, T> address)
    {
        var result = new T[height, width];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                result[y, x] = address(x, y);
            }
        }

        return result;
    }

    // Page diagrams, pp. 164-165: low-to-high block bits are x0,y0,x1,y1,x2
    // for CT32/T8; y0,x0,y1,x1,y2 for CT16/T4; y0,x0,y2,y1,x1 for CT16S.
    private static int Color32Block(int x, int y)
    {
        return (x & 1) | ((y & 1) << 1) | ((x & 2) << 1) | ((y & 2) << 2) | ((x & 4) << 2);
    }

    private static int Color16Block(int x, int y)
    {
        return (y & 1) | ((x & 1) << 1) | ((y & 2) << 1) | ((x & 2) << 2) | ((y & 4) << 2);
    }

    private static int SignedColor16Block(int x, int y)
    {
        return (y & 1) | ((x & 1) << 1) | (y & 4) | ((y & 2) << 2) | ((x & 2) << 3);
    }

    // Within-column word bits, pp. 164-169. T8/T4 alternate the upper word bit
    // between row pairs and adjacent columns; byte/nibble lanes are added above.
    private static int ColumnWord(int x, int y)
    {
        return (x & 1) | ((x & 6) << 1) | ((y & 1) << 1);
    }

    private static int IndexedColumnWord(int x, int y)
    {
        return ColumnWord(x, y) ^ ((((y >> 1) ^ (y >> 2)) & 1) << 3);
    }
}
