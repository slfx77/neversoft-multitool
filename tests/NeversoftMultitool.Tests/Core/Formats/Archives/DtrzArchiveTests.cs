using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

public class DtrzArchiveTests
{
    [Fact]
    public void GetFileList_ExposesRawDeflateRangesAndFolders()
    {
        var fixture = Build(("First.BMP", new byte[] { 1, 2, 3 }), ("second.bmp", new byte[] { 4, 5 }));
        Assert.True(DtrzArchive.IsArchive(fixture.Data.AsSpan()));
        var entries = DtrzArchive.GetFileList(fixture.Data);
        Assert.Equal(2, entries.Count);
        Assert.Equal("First.BMP", entries[0].Name);
        Assert.Equal("boards", entries[0].Directory);
        Assert.Equal("boards/First.BMP", entries[0].FullName);
        Assert.Equal(fixture.PayloadOffset + 10, entries[0].Offset);
        Assert.Equal(3, entries[0].Size);
        Assert.True(entries[0].IsCompressed);
        Assert.Equal(0u, entries[0].Crc);
        Assert.Equal(entries[1].Offset - 10 - entries[0].Offset, entries[0].CompressedSize);
        Assert.Equal(fixture.Data.Length - entries[1].Offset, entries[1].CompressedSize);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(20)]
    public void IsArchive_RejectsTruncatedHeadersAndTables(int length)
    {
        var fixture = Build(("one.bmp", new byte[] { 1 }));
        AssertRejected(fixture.Data[..length]);
    }

    [Fact]
    public void IsArchive_RejectsMagicCountAndRootMarkerChanges()
    {
        foreach (var offset in new[] { 0, 4, 6, 8 })
        {
            var data = Build(("one.bmp", new byte[] { 1 })).Data;
            data[offset] = offset == 8 ? (byte)1 : (byte)0;
            AssertRejected(data);
        }
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 1)]
    [InlineData(4, 0)]
    public void IsArchive_RejectsInvalidAttributes(int fieldOffset, ushort value)
    {
        var fixture = Build(("one.bmp", new byte[] { 1 }));
        BinaryPrimitives.WriteUInt16LittleEndian(fixture.Data.AsSpan(fixture.AttributesOffset + fieldOffset), value);
        AssertRejected(fixture.Data);
    }

    [Fact]
    public void IsArchive_RejectsUnsupportedLocationTableAndSizes()
    {
        foreach (var relativeOffset in new[] { -4, -2, 0, 4, 8, 12 })
        {
            var fixture = Build(("one.bmp", new byte[] { 1 }));
            fixture.Data[fixture.LocationsOffset + relativeOffset] ^= 0x20;
            AssertRejected(fixture.Data);
        }
    }

    [Fact]
    public void IsArchive_RejectsOverlappingOrOutOfRangePayloads()
    {
        var fixture = Build(("one.bmp", new byte[] { 1 }), ("two.bmp", new byte[] { 2 }));
        BinaryPrimitives.WriteUInt32LittleEndian(fixture.Data.AsSpan(fixture.LocationsOffset + 16),
            (uint)fixture.PayloadOffset);
        AssertRejected(fixture.Data);
        BinaryPrimitives.WriteUInt32LittleEndian(fixture.Data.AsSpan(fixture.LocationsOffset + 16), uint.MaxValue);
        AssertRejected(fixture.Data);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(9)]
    public void IsArchive_RejectsUnsupportedGzipMemberHeader(int headerOffset)
    {
        var fixture = Build(("one.bmp", new byte[] { 1 }));
        fixture.Data[fixture.PayloadOffset + headerOffset] ^= 1;
        AssertRejected(fixture.Data);
    }

    [Fact]
    public void IsArchive_RejectsDuplicateOrUnsafeNames()
    {
        AssertRejected(Build(("one.bmp", new byte[] { 1 }), ("ONE.BMP", new byte[] { 2 })).Data);
        AssertRejected(Build(("../escape.bmp", new byte[] { 1 })).Data);
        AssertRejected(Build(("/absolute.bmp", new byte[] { 1 })).Data);
        AssertRejected(Build(("C:escape.bmp", new byte[] { 1 })).Data);
    }

    [Fact]
    public void ExtractFiles_DecodesTrailerlessMembersAndReportsProgress()
    {
        WithTempRoot(root =>
        {
            var path = Path.Combine(root, "game_data.dz");
            var fixture = Build(("First.BMP", new byte[] { 1, 2, 3 }), ("second.bmp", new byte[] { 4, 5 }));
            File.WriteAllBytes(path, fixture.Data);
            Assert.True(DtrzArchive.IsArchive(path));
            Assert.Equal(2, DtrzArchive.GetFileList(path).Count);
            var output = Path.Combine(root, "output");
            var progress = new List<(int, int)>();
            DtrzArchive.ExtractFiles(path, output, (current, total) => progress.Add((current, total)),
                TestContext.Current.CancellationToken);
            Assert.Equal(new byte[] { 1, 2, 3 },
                File.ReadAllBytes(Path.Combine(output, "game_data", "boards", "First.BMP")));
            Assert.Equal(new byte[] { 4, 5 },
                File.ReadAllBytes(Path.Combine(output, "game_data", "boards", "second.bmp")));
            Assert.Equal(new[] { (1, 2), (2, 2) }, progress);
        });
    }

    [Theory]
    [InlineData(2u)]
    [InlineData(4u)]
    public void ExtractFiles_RejectsDecodedLengthMismatchBeforeWritingMember(uint declaredSize)
    {
        WithTempRoot(root =>
        {
            var fixture = Build(("one.bmp", new byte[] { 1, 2, 3 }));
            BinaryPrimitives.WriteUInt32LittleEndian(fixture.Data.AsSpan(fixture.LocationsOffset + 4), declaredSize);
            BinaryPrimitives.WriteUInt32LittleEndian(fixture.Data.AsSpan(fixture.LocationsOffset + 8), declaredSize);
            var path = Path.Combine(root, "game_data.dz");
            File.WriteAllBytes(path, fixture.Data);
            var output = Path.Combine(root, "output");
            Assert.Throws<InvalidDataException>(() => DtrzArchive.ExtractFiles(path, output,
                token: TestContext.Current.CancellationToken));
            Assert.False(Directory.Exists(output));
        });
    }

    [Fact]
    public void ExtractFiles_UnsafeLaterNameFailsBeforeAnyOutput()
    {
        WithTempRoot(root =>
        {
            var path = Path.Combine(root, "game_data.dz");
            File.WriteAllBytes(path, Build(("one.bmp", new byte[] { 1 }), ("../../escape.bmp", new byte[] { 2 })).Data);
            var output = Path.Combine(root, "output");
            var callbacks = 0;
            Assert.Throws<InvalidDataException>(() => DtrzArchive.ExtractFiles(path, output,
                (_, _) => callbacks++, TestContext.Current.CancellationToken));
            Assert.Equal(0, callbacks);
            Assert.False(Directory.Exists(output));
        });
    }

    [Fact]
    public void ExtractFiles_ObservesCancellationBeforeStartAndBetweenMembers()
    {
        WithTempRoot(root =>
        {
            var path = Path.Combine(root, "game_data.dz");
            var output = Path.Combine(root, "output");
            Assert.Throws<OperationCanceledException>(() => DtrzArchive.ExtractFiles(path, output,
                token: new CancellationToken(true)));
            Assert.False(Directory.Exists(output));
            File.WriteAllBytes(path, Build(("one.bmp", new byte[] { 1 }), ("two.bmp", new byte[] { 2 })).Data);
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => DtrzArchive.ExtractFiles(path, output,
                (_, _) => cancellation.Cancel(), cancellation.Token));
            Assert.True(File.Exists(Path.Combine(output, "game_data", "boards", "one.bmp")));
            Assert.False(File.Exists(Path.Combine(output, "game_data", "boards", "two.bmp")));
        });
    }

    [Fact]
    public void IsArchive_UnrelatedFileOrMissingPathReturnsFalse()
    {
        WithTempRoot(root =>
        {
            var path = Path.Combine(root, "ordinary.dz");
            Assert.False(DtrzArchive.IsArchive(path));
            File.WriteAllBytes(path, "not a DTRZ archive"u8.ToArray());
            Assert.False(DtrzArchive.IsArchive(path));
        });
    }

    private static void AssertRejected(byte[] data)
    {
        Assert.False(DtrzArchive.IsArchive(data.AsSpan()));
        Assert.Throws<InvalidDataException>(() => DtrzArchive.GetFileList(data));
    }

    private static Fixture Build(params (string Name, byte[] Data)[] entries)
    {
        var compressed = entries.Select(entry =>
        {
            using var stream = new MemoryStream();
            stream.Write(new byte[] { 0x1f, 0x8b, 8, 0, 0, 0, 0, 0, 0, 0x0b });
            using (var encoder = new DeflateStream(stream, CompressionLevel.SmallestSize, true))
                encoder.Write(entry.Data);
            return stream.ToArray();
        }).ToArray();
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.ASCII, true);
        writer.Write("DTRZ"u8);
        writer.Write((ushort)entries.Length);
        writer.Write((ushort)2);
        writer.Write((byte)0);
        foreach (var entry in entries)
        {
            writer.Write(Encoding.ASCII.GetBytes(entry.Name));
            writer.Write((byte)0);
        }

        writer.Write("boards\0"u8);
        var attributesOffset = (int)output.Position;
        for (var i = 0; i < entries.Length; i++)
        {
            writer.Write((ushort)1);
            writer.Write((ushort)i);
            writer.Write(ushort.MaxValue);
        }

        writer.Write((ushort)1);
        writer.Write((ushort)entries.Length);
        var locationsOffset = (int)output.Position;
        var payloadOffset = locationsOffset + entries.Length * 16;
        var offset = payloadOffset;
        for (var i = 0; i < entries.Length; i++)
        {
            writer.Write((uint)offset);
            writer.Write((uint)entries[i].Data.Length);
            writer.Write((uint)entries[i].Data.Length);
            writer.Write(8u);
            offset += compressed[i].Length;
        }

        foreach (var data in compressed)
            writer.Write(data);
        return new Fixture(output.ToArray(), attributesOffset, locationsOffset, payloadOffset);
    }

    private static void WithTempRoot(Action<string> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "nmt-dtrz-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            action(root);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private sealed record Fixture(byte[] Data, int AttributesOffset, int LocationsOffset, int PayloadOffset);
}