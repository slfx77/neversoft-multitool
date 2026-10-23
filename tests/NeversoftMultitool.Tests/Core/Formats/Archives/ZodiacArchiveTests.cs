using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

public class ZodiacArchiveTests
{
    [Fact]
    public void GetFileList_ExposesExactPayloadRangesWithoutInstallationPrefix()
    {
        var data = Build(("fonts/one.fnt", [1, 2, 3]), ("two.lvc", [0x70, 4]));
        Assert.True(ZodiacArchive.IsArchive(data.AsSpan()));
        var entries = ZodiacArchive.GetFileList(data);
        Assert.Equal(2, entries.Count);
        Assert.Equal("one.fnt", entries[0].Name);
        Assert.Equal("fonts", entries[0].Directory);
        Assert.Equal("fonts/one.fnt", entries[0].FullName);
        Assert.Equal(156, entries[0].Offset);
        Assert.Equal(3, entries[0].Size);
        Assert.Equal("two.lvc", entries[1].Name);
        Assert.Equal(159, entries[1].Offset);
        Assert.Equal(2, entries[1].Size);
        Assert.False(entries[1].IsCompressed);
        Assert.Equal(new byte[] { 0x70, 4 }, data[(int)entries[1].Offset..]);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(4097u)]
    [InlineData(uint.MaxValue)]
    public void IsArchive_RejectsInvalidDirectoryCount(uint count)
    {
        var data = Build(("one.fnt", [1]));
        BinaryPrimitives.WriteUInt32LittleEndian(data, count);
        AssertRejected(data);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(50)]
    [InlineData(80)]
    public void IsArchive_RejectsTruncatedDirectoryOrPayload(int length)
    {
        var data = Build(("one.fnt", [1, 2, 3]));
        AssertRejected(data[..length]);
    }

    [Theory]
    [InlineData(79u)]
    [InlineData(81u)]
    [InlineData(uint.MaxValue)]
    public void IsArchive_RejectsInvalidPayloadOffset(uint offset)
    {
        var data = Build(("one.fnt", [1, 2, 3]));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(72), offset);
        AssertRejected(data);
    }

    [Fact]
    public void IsArchive_RejectsPayloadOverflowAndTrailingData()
    {
        var data = Build(("one.fnt", [1, 2, 3]));
        AssertRejected([.. data, 0]);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(76), uint.MaxValue);
        AssertRejected(data);
    }

    [Fact]
    public void IsArchive_RequiresNativePathPrefixAndTerminatedPaddedNames()
    {
        var data = Build(("one.fnt", [1]));
        data[4] = (byte)'/';
        AssertRejected(data);
        data = Build(("one.fnt", [1]));
        data[67] = 1;
        AssertRejected(data);
        data.AsSpan(4, 64).Fill((byte)'x');
        AssertRejected(data);
    }

    [Theory]
    [InlineData("../escape.bin")]
    [InlineData("a/../../escape.bin")]
    [InlineData("/escape.bin")]
    [InlineData("C:/escape.bin")]
    [InlineData("a:stream")]
    public void ExtractFiles_UnsafeLaterNameFailsBeforeAnyOutput(string name)
    {
        WithTempRoot(root =>
        {
            var path = Path.Combine(root, "THSL.dat");
            File.WriteAllBytes(path, Build(("first.bin", [1]), (name, [2])));
            var output = Path.Combine(root, "output");
            var callbacks = 0;
            Assert.Throws<InvalidDataException>(() => ZodiacArchive.ExtractFiles(path, output,
                (_, _) => callbacks++, TestContext.Current.CancellationToken));
            Assert.Equal(0, callbacks);
            Assert.False(Directory.Exists(output));
        });
    }

    [Fact]
    public void GetFileList_RejectsDuplicateNamesAndOverlappingPayloads()
    {
        AssertRejected(Build(("one.fnt", [1]), ("ONE.FNT", [2])));
        var data = Build(("one.fnt", [1]), ("two.fnt", [2]));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(148), 156);
        AssertRejected(data);
    }

    [Fact]
    public void ExtractFiles_PreservesPayloadAndReportsProgress()
    {
        WithTempRoot(root =>
        {
            var path = Path.Combine(root, "THSL.dat");
            var data = Build(("sub/one.fnt", [1, 2]), ("two.lvc", [0x70, 4]));
            File.WriteAllBytes(path, data);
            Assert.True(ZodiacArchive.IsArchive(path));
            Assert.Equal(2, ZodiacArchive.GetFileList(path).Count);
            var output = Path.Combine(root, "output");
            var progress = new List<(int, int)>();
            ZodiacArchive.ExtractFiles(path, output, (current, total) => progress.Add((current, total)),
                TestContext.Current.CancellationToken);
            Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(Path.Combine(output, "THSL", "sub", "one.fnt")));
            Assert.Equal(new byte[] { 0x70, 4 }, File.ReadAllBytes(Path.Combine(output, "THSL", "two.lvc")));
            Assert.Equal(new[] { (1, 2), (2, 2) }, progress);
        });
    }

    [Fact]
    public void ExtractFiles_CancellationBetweenEntriesStopsFurtherOutput()
    {
        WithTempRoot(root =>
        {
            var path = Path.Combine(root, "THSL.dat");
            File.WriteAllBytes(path, Build(("one.fnt", [1]), ("two.fnt", [2])));
            var output = Path.Combine(root, "output");
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => ZodiacArchive.ExtractFiles(path, output,
                (_, _) => cancellation.Cancel(), cancellation.Token));
            Assert.True(File.Exists(Path.Combine(output, "THSL", "one.fnt")));
            Assert.False(File.Exists(Path.Combine(output, "THSL", "two.fnt")));
        });
    }

    [Fact]
    public void ExtractFiles_PreCanceledTokenDoesNotCreateOutput()
    {
        WithTempRoot(root =>
        {
            var output = Path.Combine(root, "output");
            Assert.Throws<OperationCanceledException>(() => ZodiacArchive.ExtractFiles(
                Path.Combine(root, "missing.dat"), output, token: new CancellationToken(true)));
            Assert.False(Directory.Exists(output));
            Assert.False(ZodiacArchive.IsArchive(Path.Combine(root, "missing.dat")));
        });
    }

    [Fact]
    public void IsArchive_InvalidFileReturnsFalse()
    {
        WithTempRoot(root =>
        {
            var path = Path.Combine(root, "unrelated.dat");
            File.WriteAllBytes(path, "ordinary unrelated data"u8.ToArray());
            Assert.False(ZodiacArchive.IsArchive(path));
        });
    }

    private static void AssertRejected(byte[] data)
    {
        Assert.False(ZodiacArchive.IsArchive(data.AsSpan()));
        Assert.Throws<InvalidDataException>(() => ZodiacArchive.GetFileList(data));
    }

    /// <summary>Malformed Zodiac metadata is rejected on the captured cursor without accepting a listing or changing its position.</summary>
    /// <param name="count">An independently invalid directory count.</param>
    /// <returns>Completion after the unadmitted input has retired.</returns>
    [Theory]
    [InlineData(0u)]
    [InlineData(4097u)]
    [InlineData(uint.MaxValue)]
    public async Task RetainedProbeRejectsMalformedDatOnOriginalCursor(uint count)
    {
        var data = Build(("one.fnt", [1]));
        BinaryPrimitives.WriteUInt32LittleEndian(data, count);
        using var source = new MemoryStream(data, writable: false);
        source.Position = 1;
        await using var input = new RetainedArchiveInput(source, "never-opened.dat", ArchiveExtractionFormat.Zodiac);

        Assert.False(input.TryLoadListing(TestContext.Current.CancellationToken));
        Assert.Equal(1, source.Position);
        Assert.True(source.CanRead);
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
    }

    /// <summary>Cancellation remains cancellation rather than an ordinary not-archive result on the retained probe.</summary>
    /// <returns>Completion after the borrowed source's owning root retires.</returns>
    [Fact]
    public async Task RetainedProbePreservesPreCanceledToken()
    {
        using var source = new MemoryStream(Build(("one.fnt", [1])), writable: false);
        source.Position = 3;
        await using var input = new RetainedArchiveInput(source, "never-opened.dat", ArchiveExtractionFormat.Zodiac);
        var token = new CancellationToken(canceled: true);

        var failure = Assert.Throws<OperationCanceledException>(() => input.TryLoadListing(token));

        Assert.Equal(token, failure.CancellationToken);
        Assert.Equal(3, source.Position);
        Assert.True(source.CanRead);
    }

    /// <summary>Builds only the tiny independent native table/payload layouts shared by the focused extraction tests.</summary>
    /// <param name="entries">Original ordered relative names and opaque payloads.</param>
    /// <returns>The complete synthetic Zodiac container, including literal directory words.</returns>
    internal static byte[] Build(params (string Name, byte[] Data)[] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, true);
        writer.Write((uint)entries.Length);
        var offset = 4 + entries.Length * 76;
        foreach (var entry in entries)
        {
            var name = Encoding.ASCII.GetBytes("\\PALM\\PROGRAMS\\TonyHawk-THSL\\" + entry.Name.Replace('/', '\\'));
            Assert.InRange(name.Length, 1, 63);
            writer.Write(name);
            writer.Write(new byte[64 - name.Length]);
            writer.Write(0x12345678u); // Opaque path-associated word; not a payload CRC.
            writer.Write((uint)offset);
            writer.Write((uint)entry.Data.Length);
            offset += entry.Data.Length;
        }

        foreach (var entry in entries)
        {
            writer.Write(entry.Data);
        }

        return stream.ToArray();
    }

    private static void WithTempRoot([JetBrains.Annotations.InstantHandle] Action<string> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "nmt-zodiac-" + Guid.NewGuid().ToString("N"));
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
}