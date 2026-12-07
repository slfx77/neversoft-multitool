// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Texture.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Psx;

/// <summary>Checks that a texture library treats checksum 0 as an ordinary name and picks records as the engine uploads them.</summary>
public sealed class PsxLibraryChecksumZeroLookupTests
{
    private const uint NamedHash = 0xAAAAAAAA;
    private const uint UnusedHash = 0xCCCCCCCC;
    private const uint RedClut = 0x11111111;
    private const uint BlueClut = 0x22222222;
    private const uint GreenClut = 0x33333333;
    private static readonly byte[] Red = [255, 0, 0, 255, 255, 0, 0, 255];
    private static readonly byte[] Green = [0, 255, 0, 255, 0, 255, 0, 255];

    /// <summary>
    ///     The first record in record order whose name slot holds 0 is the one found, not the record that names the
    ///     first slot holding 0, and a record whose slot is past the name table is not a checksum-0 record.
    /// </summary>
    [Fact]
    public void ChecksumZeroFindsTheFirstRecordWhoseSlotHoldsIt()
    {
        var diagnostics = new List<string>();

        var zero = PsxLibraryLookup.ExtractTextureByHash(Library(), 0u, "zero.psx", diagnostics);

        Assert.True(zero is not null, string.Join("; ", diagnostics));
        Assert.Equal(Red, zero.Value.Rgba);
        Assert.Equal((2, 1), (zero.Value.Width, zero.Value.Height));
    }

    /// <summary>A nonzero checksum follows the same record-order rule.</summary>
    [Fact]
    public void NamedChecksumFindsItsRecord()
    {
        var named = PsxLibraryLookup.ExtractTextureByHash(Library(), NamedHash, "zero.psx");

        Assert.NotNull(named);
        Assert.Equal(Green, named.Value.Rgba);
    }

    /// <summary>A checksum absent from the name table, or named by no record, finds nothing and says why.</summary>
    [Fact]
    public void ChecksumWithoutARecordFindsNothing()
    {
        var diagnostics = new List<string>();

        Assert.Null(PsxLibraryLookup.ExtractTextureByHash(Library(), 0xBBBBBBBB, "zero.psx", diagnostics));
        Assert.Contains(diagnostics, static line => line.Contains("not found in texture name list", StringComparison.Ordinal));

        diagnostics.Clear();
        Assert.Null(PsxLibraryLookup.ExtractTextureByHash(Library(), UnusedHash, "zero.psx", diagnostics));
        Assert.Contains(diagnostics, static line => line.Contains("hash 0xCCCCCCCC not reached", StringComparison.Ordinal));
    }

    /// <summary>
    ///     The named listing keeps a real checksum 0 and reports no name for a record past the table; the older
    ///     listing still writes 0 for both.
    /// </summary>
    [Fact]
    public void ListingTellsChecksumZeroFromNoName()
    {
        var data = Library();

        var named = PsxLibraryLookup.EnumerateTextureNames(data);
        var legacy = PsxLibraryLookup.EnumerateTextures(data);

        Assert.Equal(new uint?[] { null, 0u, 0u, NamedHash }, named.Select(static entry => entry.NameHash));
        Assert.Equal(new uint[] { 0, 0, 0, NamedHash }, legacy.Select(static entry => entry.NameHash));
        Assert.Equal(named.Select(static entry => entry.Header.TexId), legacy.Select(static entry => entry.Header.TexId));
    }

    /// <summary>The physical-ordinal lookup is unchanged by the checksum rule.</summary>
    [Fact]
    public void OrdinalLookupStillSelectsThePhysicalRecord()
    {
        var first = PsxLibraryLookup.ExtractTextureAt(Library(), 0, "zero.psx");

        Assert.NotNull(first);
        Assert.Equal(Green, first.Value.Rgba);
    }

    /// <summary>
    ///     Builds a library whose name table is [NamedHash, 0, 0, UnusedHash] and whose records, in order, are:
    ///     green past the table, red naming slot 2, blue naming slot 1, and green naming slot 0.
    /// </summary>
    /// <returns>The library bytes.</returns>
    private static byte[] Library()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        writer.Write(new byte[] { 0x04, 0x00, 0x02, 0x00 });
        writer.Write(16u); // tagged-chunk list
        writer.Write(0u); // object count
        writer.Write(0u); // mesh count
        writer.Write(uint.MaxValue); // end of tagged chunks

        writer.Write(4u); // texture-name count
        writer.Write(NamedHash);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(UnusedHash);

        writer.Write(3u); // 4-bit palette count
        WritePalette(writer, RedClut, 0x001F);
        WritePalette(writer, BlueClut, 0x7C00);
        WritePalette(writer, GreenClut, 0x03E0);
        writer.Write(0u); // 8-bit palette count

        (uint Clut, uint NameIndex)[] records = [(GreenClut, 5), (RedClut, 2), (BlueClut, 1), (GreenClut, 0)];
        writer.Write((uint)records.Length);
        var pointerTable = stream.Position;
        for (var index = 0; index < records.Length; index++)
        {
            writer.Write(0u);
        }

        var pointers = new uint[records.Length];
        for (var index = 0; index < records.Length; index++)
        {
            pointers[index] = (uint)stream.Position;
            WriteTexture(writer, records[index].Clut, records[index].NameIndex);
        }

        stream.Position = pointerTable;
        foreach (var pointer in pointers)
        {
            writer.Write(pointer);
        }

        return stream.ToArray();
    }

    private static void WritePalette(BinaryWriter writer, uint textureId, ushort color)
    {
        writer.Write(textureId);
        for (var i = 0; i < 16; i++)
        {
            writer.Write(color);
        }
    }

    private static void WriteTexture(BinaryWriter writer, uint textureId, uint nameIndex)
    {
        writer.Write(0u); // flags
        writer.Write(16u); // palette size
        writer.Write(textureId);
        writer.Write(nameIndex);
        writer.Write((ushort)2);
        writer.Write((ushort)1);
        writer.Write(0u); // two indexed pixels plus row padding
    }
}
