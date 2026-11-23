// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Texture.Ps2;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Ps2;

/// <summary>Checks the replacement maps against manual diagrams and the cleared Shared transfer contract.</summary>
public sealed class Ps2GsHardwareMapTests
{
    // Sony GS User's Manual v6.0, pp. 164-165; CT16/16S are also retained as
    // independent manual literals in Shared's 0BSD Ps2GsUploadMappingTests.
    private static readonly int[] Color32Blocks =
    [
        0, 1, 4, 5, 16, 17, 20, 21, 2, 3, 6, 7, 18, 19, 22, 23,
        8, 9, 12, 13, 24, 25, 28, 29, 10, 11, 14, 15, 26, 27, 30, 31
    ];

    private static readonly int[] Color16Blocks =
    [
        0, 2, 8, 10, 1, 3, 9, 11, 4, 6, 12, 14, 5, 7, 13, 15,
        16, 18, 24, 26, 17, 19, 25, 27, 20, 22, 28, 30, 21, 23, 29, 31
    ];

    private static readonly int[] SignedColor16Blocks =
    [
        0, 2, 16, 18, 1, 3, 17, 19, 8, 10, 24, 26, 9, 11, 25, 27,
        4, 6, 20, 22, 5, 7, 21, 23, 12, 14, 28, 30, 13, 15, 29, 31
    ];

    private static readonly int[] Color32Column =
    [
        0, 1, 4, 5, 8, 9, 12, 13,
        2, 3, 6, 7, 10, 11, 14, 15
    ];

    [Fact]
    public void PageBlocksMatchManualDiagrams()
    {
        Assert.Equal(Color32Blocks, Ps2GsVramTables.Block32);
        Assert.Equal(Color32Blocks, Ps2GsVramTables.Block8);
        Assert.Equal(Color16Blocks, Ps2GsVramTables.Block16);
        Assert.Equal(Color16Blocks, Ps2GsVramTables.Block4);
        Assert.Equal(SignedColor16Blocks, Ps2GsVramTables.Block16S);
    }

    [Fact]
    public void Color32BlockContainsFourConsecutiveManualColumns()
    {
        Assert.Equal(8, Ps2GsVramTables.ColumnOffset32.GetLength(0));
        Assert.Equal(8, Ps2GsVramTables.ColumnOffset32.GetLength(1));
        for (var column = 0; column < 4; column++)
        {
            for (var position = 0; position < Color32Column.Length; position++)
            {
                Assert.Equal(column * 16 + Color32Column[position],
                    Ps2GsVramTables.ColumnOffset32[column * 2 + position / 8, position % 8]);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryIndexedPageLaneMatchesTheClearedSharedUploadMapping(bool fourBit)
    {
        var height = fourBit ? 128 : 64;
        var lanes = fourBit ? 8 : 4;
        var blockWidth = fourBit ? 32 : 16;
        var blockColumns = 128 / blockWidth;
        var blockMap = fourBit ? Ps2GsVramTables.Block4 : Ps2GsVramTables.Block8;
        var mapping = fourBit
            ? Ps2GsUploadMapping.BuildConv4To32Mapping(128, height)
            : Ps2GsUploadMapping.BuildConv8To32Mapping(128, height);
        Assert.Equal(128 * height, mapping.Length);
        var visited = new bool[mapping.Length];

        for (var uploadLane = 0; uploadLane < mapping.Length; uploadLane++)
        {
            // The public transfer is a complete 64x32 CT32 page. Compare its
            // physical byte/nibble to the mapped indexed source coordinate.
            var word = uploadLane / lanes;
            var uploadX = word % 64;
            var uploadY = word / 64;
            var colorBlock = Ps2GsVramTables.Block32[uploadY / 8 * 8 + uploadX / 8];
            var colorAddress = colorBlock * 64 + Ps2GsVramTables.ColumnOffset32[uploadY % 8, uploadX % 8];
            var source = mapping[uploadLane];
            Assert.InRange(source, 0, visited.Length - 1);
            Assert.False(visited[source]);
            visited[source] = true;
            var x = source % 128;
            var y = source / 128;
            var indexedBlock = blockMap[y / 16 * blockColumns + x / blockWidth];
            var offset = fourBit
                ? Ps2GsVramTables.ColumnOffset4[y % 16, x % 32]
                : Ps2GsVramTables.ColumnOffset8[y % 16, x % 16];

            Assert.Equal(colorAddress * lanes + uploadLane % lanes, indexedBlock * 64 * lanes + offset);
        }

        Assert.All(visited, static value => Assert.True(value));
    }

    [Fact]
    public void EquivalentBlockLayoutsRetainSeparateArrayOwnership()
    {
        Assert.NotSame(Ps2GsVramTables.Block32, Ps2GsVramTables.Block8);
        Assert.NotSame(Ps2GsVramTables.Block16, Ps2GsVramTables.Block4);
        Assert.NotSame(Ps2GsVramTables.Block16, Ps2GsVramTables.Block16S);
    }

    [Fact]
    public void LookupDimensionsAndInvalidIndicesRemainUnchanged()
    {
        int[][] blocks =
        [
            Ps2GsVramTables.Block32, Ps2GsVramTables.Block16, Ps2GsVramTables.Block16S,
            Ps2GsVramTables.Block4, Ps2GsVramTables.Block8
        ];
        foreach (var block in blocks)
        {
            Assert.Equal(32, block.Length);
            Assert.Throws<IndexOutOfRangeException>(() => block[block.GetLowerBound(0) - 1]);
            Assert.Throws<IndexOutOfRangeException>(() => block[block.Length]);
        }

        CheckColumnDomain(Ps2GsVramTables.ColumnOffset32, 8, 8);
        CheckColumnDomain(Ps2GsVramTables.ColumnOffset8, 16, 16);
        CheckColumnDomain(Ps2GsVramTables.ColumnOffset4, 32, 16);
    }

    private static void CheckColumnDomain<T>(T[,] map, int width, int height)
    {
        Assert.Equal(height, map.GetLength(0));
        Assert.Equal(width, map.GetLength(1));
        Assert.Throws<IndexOutOfRangeException>(() => map[-1, 0]);
        Assert.Throws<IndexOutOfRangeException>(() => map[0, -1]);
        Assert.Throws<IndexOutOfRangeException>(() => map[height, 0]);
        Assert.Throws<IndexOutOfRangeException>(() => map[0, width]);
    }
}
