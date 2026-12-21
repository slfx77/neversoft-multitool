// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class NgageClutKeysTests
{
    private const ushort Key = 0x7C1F;
    private const ushort Grey = 0x4210;

    [Fact]
    public void TexelsWithoutKeyOrBlackAreDrawn()
    {
        var clut = Clut((0, 0), (1, Key), (2, Key));
        var facts = NgageClutKeys.Classify(clut, Used(clut.Length, 3, 4));
        Assert.Equal(new NgageClutKeyFacts(NgageKeyDoubt.None, 2, 1), facts);
    }

    [Fact]
    public void TheFirstKeyWithBlackAfterItIsDrawn()
    {
        // The fast path keys entry 1. Entry 5 loads as marked black, and the second key is unused.
        var clut = Clut((1, Key), (5, 0), (7, Key));
        Assert.Equal(new NgageClutKeyFacts(NgageKeyDoubt.None, 2, 1),
            NgageClutKeys.Classify(clut, Used(clut.Length, 1, 2, 5)));
    }

    [Fact]
    public void ASecondKeyInUseIsLeftOut()
    {
        var clut = Clut((1, Key), (7, Key));
        Assert.Equal(NgageKeyDoubt.LaterKey, NgageClutKeys.Classify(clut, Used(clut.Length, 2, 7)).Doubt);
        // Bit 15 does not hide a later key.
        clut[7] = Key | 0x8000;
        Assert.Equal(NgageKeyDoubt.LaterKey, NgageClutKeys.Classify(clut, Used(clut.Length, 1, 7)).Doubt);
    }

    [Fact]
    public void BlackBeforeTheFirstKeyOrWithoutAKeyIsDrawn()
    {
        var blackFirst = Clut((0, 0), (1, 0x8000), (3, Key));
        Assert.Equal(new NgageClutKeyFacts(NgageKeyDoubt.None, 1, 2),
            NgageClutKeys.Classify(blackFirst, Used(blackFirst.Length, 0, 1, 3)));
        Assert.Equal(NgageKeyDoubt.None, NgageClutKeys.Classify(blackFirst, Used(blackFirst.Length, 2)).Doubt);
        var noKey = Clut((4, 0));
        Assert.Equal(new NgageClutKeyFacts(NgageKeyDoubt.None, 0, 1),
            NgageClutKeys.Classify(noKey, Used(noKey.Length, 4)));
    }

    [Fact]
    public void AFirstKeyWithBitFifteenIsDrawn()
    {
        var clut = Clut((2, Key | 0x8000), (6, Key));
        Assert.Equal(new NgageClutKeyFacts(NgageKeyDoubt.None, 2, 0),
            NgageClutKeys.Classify(clut, Used(clut.Length, 2)));
        Assert.Equal(NgageKeyDoubt.None, NgageClutKeys.Classify(clut, Used(clut.Length, 3)).Doubt);
        Assert.Equal(NgageKeyDoubt.LaterKey, NgageClutKeys.Classify(clut, Used(clut.Length, 6)).Doubt);
    }

    [Fact]
    public void ClassifyNeedsOneFlagPerEntry()
    {
        Assert.Throws<ArgumentException>(() => NgageClutKeys.Classify(Clut(), new bool[15]));
    }

    [Fact]
    public void TheLibraryIndexWalksRecordsAsTheDecoderDoes()
    {
        // Record 0: a 3 x 3 4-bit page (2-byte rows, padded by 2 for its odd height). Record 1: a 2 x 1 8-bit page.
        var library = Library(
            names: [0xAAAA0001, 0xAAAA0002],
            cluts4: [(10, Clut((0, Key), (5, Key)))],
            cluts8: [(11, Enumerable.Range(0, 256).Select(static i => (ushort)(i == 9 ? Key : Grey)).ToArray())],
            records:
            [
                (16, 10, 0, 3, 3, new byte[] { 0x50, 0xE0, 0x21, 0xE0, 0x33, 0xE0, 0xEE, 0xEE }),
                (256, 11, 1, 2, 1, new byte[] { 0x09, 0x04, 0xEE, 0xEE })
            ]);
        var index = PsxLibraryIndex.TryOpen(library);
        Assert.NotNull(index);

        var four = Assert.NotNull(index.TryReadTexels(0xAAAA0001));
        Assert.Equal((3, 3), (four.Width, four.Height));
        // Low nibble first. The high nibble of each row's second byte and the record's two-byte tail are padding.
        Assert.Equal(new[] { 0, 1, 2, 3, 5 }, Enumerable.Range(0, 16).Where(i => four.Used[i]).ToArray());
        Assert.Equal(NgageKeyDoubt.LaterKey, NgageClutKeys.Classify(four.Clut, four.Used).Doubt);

        // Reached only by skipping record 0 with its padding.
        var eight = Assert.NotNull(index.TryReadTexels(0xAAAA0002));
        Assert.Equal(new[] { 4, 9 }, Enumerable.Range(0, 256).Where(i => eight.Used[i]).ToArray());
        Assert.Equal(NgageKeyDoubt.None, NgageClutKeys.Classify(eight.Clut, eight.Used).Doubt);

        Assert.Null(index.TryReadTexels(0xAAAA0003));
    }

    [Fact]
    public void ReadTakesTheWorstOriginAndChecksTheSize()
    {
        var library = Library(
            names: [0xBBBB0001],
            cluts4: [(10, Clut((0, Key), (5, Key)))],
            cluts8: [],
            records: [(16, 10, 0, 2, 2, new byte[] { 0x00, 0xEE, 0x05, 0xEE })]);
        var libraries = new Dictionary<byte[], PsxLibraryIndex?>();
        var origin = new PsxTextureOrigin(library, 0xBBBB0001);
        Assert.Equal(NgageKeyDoubt.LaterKey, NgageClutKeys.Read([origin], (2, 2), libraries).Doubt);
        Assert.Equal(NgageKeyDoubt.Unread, NgageClutKeys.Read([origin], (4, 2), libraries).Doubt);
        Assert.Equal(NgageKeyDoubt.Unread, NgageClutKeys.Read([], (2, 2), libraries).Doubt);
        Assert.Single(libraries);
    }

    private static ushort[] Clut(params (int Index, int Color)[] entries)
    {
        var clut = Enumerable.Repeat(Grey, 16).ToArray();
        foreach (var (index, color) in entries)
        {
            clut[index] = (ushort)color;
        }

        return clut;
    }

    private static bool[] Used(int length, params int[] indices)
    {
        var used = new bool[length];
        foreach (var index in indices)
        {
            used[index] = true;
        }

        return used;
    }

    /// <summary>Builds a PSX library with no objects or meshes, laid out as <c>PsxLibrary</c> reads it.</summary>
    private static byte[] Library(uint[] names, (uint TexId, ushort[] Colors)[] cluts4,
        (uint TexId, ushort[] Colors)[] cluts8, (uint PalSize, uint TexId, uint Index, ushort Width, ushort Height,
            byte[] Payload)[] records)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(new byte[] { 0x04, 0x00, 0x02, 0x00 });
        writer.Write(16u);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(0xFFFFFFFFu);
        writer.Write((uint)names.Length);
        foreach (var name in names)
        {
            writer.Write(name);
        }

        foreach (var cluts in new[] { cluts4, cluts8 })
        {
            writer.Write((uint)cluts.Length);
            foreach (var (texId, colors) in cluts)
            {
                writer.Write(texId);
                foreach (var color in colors)
                {
                    writer.Write(color);
                }
            }
        }

        writer.Write((uint)records.Length);
        writer.Write(new byte[4 * records.Length]);
        foreach (var record in records)
        {
            writer.Write(0u);
            writer.Write(record.PalSize);
            writer.Write(record.TexId);
            writer.Write(record.Index);
            writer.Write(record.Width);
            writer.Write(record.Height);
            writer.Write(record.Payload);
        }

        writer.Flush();
        return stream.ToArray();
    }
}
