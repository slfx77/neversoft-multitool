using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks real file and buffered ZIP/DTRZ stream routes against original occurrences and byte-array oracles.</summary>
public sealed class DeflateArchiveStreamTests
{
    /// <summary>Equal labels retain independent ranges and cursors while cursor retirement leaves archive and parent owners readable.</summary>
    /// <param name="type">The archive type whose compressed payload is raw DEFLATE.</param>
    /// <param name="buffered">Whether to use the nested-buffer backend instead of a retained file handle.</param>
    [Theory]
    [InlineData(ArchiveAssetType.Zip, false)]
    [InlineData(ArchiveAssetType.Dtrz, false)]
    [InlineData(ArchiveAssetType.Zip, true)]
    [InlineData(ArchiveAssetType.Dtrz, true)]
    public async Task DuplicateOccurrencesRetainIndependentSnapshotsAndBorrowedOwners(ArchiveAssetType type, bool buffered)
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var first = new byte[64 * 1024 + 31];
        new Random(429).NextBytes(first);
        byte[] second = [91, 92, 93, 94, 95, 96];
        var encodedFirst = Compress(first);
        var encodedSecond = Compress(second);
        const int prefix = 17;
        const int padding = 29;
        const int gap = 9;
        var secondOffset = prefix + encodedFirst.Length + padding + gap;
        var carrier = new byte[secondOffset + encodedSecond.Length + padding];
        carrier.AsSpan().Fill(0xD3);
        encodedFirst.CopyTo(carrier, prefix);
        encodedSecond.CopyTo(carrier, secondOffset);
        var originalCarrier = carrier.ToArray();
        var one = Entry(prefix, encodedFirst.Length + padding, first.Length);
        var two = Entry(secondOffset, encodedSecond.Length + padding, second.Length);
        byte[] parentBytes = [7, 8, 9];
        var parentEntry = Entry(0, parentBytes.Length, parentBytes.Length, compressed: false);
        using var parent = CreateBufferArchive(parentBytes, ArchiveAssetType.Pre, [parentEntry]);
        using var archive = await CreateArchiveAsync(directory, carrier, type, [one, two], buffered, parent);
        var backend = ArchiveAssetBackend.TryBorrow(archive, includeCut: false, includeZip: true);
        Assert.NotNull(backend);
        Assert.Same(archive, backend.FileSystem);
        var selected = new ArchiveAssetSource(backend, two);
        Assert.Same(two, selected.Entry);
        Assert.Equal(one.FullName, two.FullName);
        Assert.Same(one, archive.FindByPath(one.FullName));
        Assert.Equal(2, archive.FindAllByName(one.Name).Count);
        Assert.Equal(first, archive.ReadEntry(one));
        Assert.Equal(second, archive.ReadEntry(two));
        if (buffered)
        {
            Assert.Same(parent, archive.Parent);
            Assert.Equal(1, archive.NestingDepth);
        }
        await using (var secondCursor = selected.OpenRead(token))
        {
            await using (var firstCursor = archive.OpenRead(one, token))
            {
                Assert.IsType<SnapshotArchiveEntryStream>(firstCursor);
                Assert.IsType<SnapshotArchiveEntryStream>(secondCursor);
                Assert.Equal(0, firstCursor.Position);
                var actualSecond = new byte[second.Length];
                await secondCursor.ReadExactlyAsync(actualSecond, token);
                Assert.Equal(second, actualSecond);
                Assert.Equal(0, firstCursor.Position);
                Assert.Equal((long)first.Length, firstCursor.Length);
                firstCursor.Position = 65_531;
                var crossing = new byte[19];
                await firstCursor.ReadExactlyAsync(crossing, token);
                Assert.Equal(first.AsSpan(65_531, crossing.Length).ToArray(), crossing);
                using var originalCursor = new MemoryStream(first, writable: false);
                Assert.Equal(originalCursor.Seek(7, SeekOrigin.End), firstCursor.Seek(7, SeekOrigin.End));
                Assert.Equal(originalCursor.ReadByte(), firstCursor.ReadByte());
            }
            secondCursor.Position = 1;
            Assert.Equal(92, secondCursor.ReadByte());
        }
        Assert.Equal(second, selected.ReadBytes());
        Assert.Equal(first, archive.ReadEntry(one));
        Assert.Equal(parentBytes, parent.ReadEntry(parentEntry));
        Assert.Equal(originalCarrier, carrier);
        if (!buffered)
        {
            Assert.Equal(originalCarrier, await File.ReadAllBytesAsync(archive.ContainerPath, token));
        }
    }

    /// <summary>A fully admitted decoded cursor survives explicit archive retirement, just as the former owning MemoryStream did.</summary>
    /// <param name="type">The ZIP or DTRZ decoded route.</param>
    /// <param name="buffered">Whether the source is a nested buffer.</param>
    [Theory]
    [InlineData(ArchiveAssetType.Zip, false)]
    [InlineData(ArchiveAssetType.Dtrz, false)]
    [InlineData(ArchiveAssetType.Zip, true)]
    [InlineData(ArchiveAssetType.Dtrz, true)]
    public async Task CompletedCursorOwnsOnlyItsDecodedSnapshot(ArchiveAssetType type, bool buffered)
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        byte[] expected = [11, 12, 13, 14, 15];
        var carrier = Compress(expected);
        var entry = Entry(0, carrier.Length, expected.Length);
        using var archive = await CreateArchiveAsync(directory, carrier, type, [entry], buffered);
        await using var cursor = archive.OpenRead(entry, token);
        archive.Dispose();
        carrier.AsSpan().Clear();
        var actual = new byte[expected.Length];
        await cursor.ReadExactlyAsync(actual, token);
        Assert.Equal(expected, actual);
        Assert.Equal(-1, cursor.ReadByte());
        cursor.Position = 1;
        Assert.Equal(12, cursor.ReadByte());
    }

    /// <summary>Malformed output declarations, codecs, and ranges fail eagerly without changing the original array reader or another valid entry.</summary>
    /// <param name="type">The compressed archive type.</param>
    /// <param name="buffered">Whether to inspect the nested-buffer backend.</param>
    [Theory]
    [InlineData(ArchiveAssetType.Zip, false)]
    [InlineData(ArchiveAssetType.Dtrz, false)]
    [InlineData(ArchiveAssetType.Zip, true)]
    [InlineData(ArchiveAssetType.Dtrz, true)]
    public async Task RejectedEntriesKeepOriginalFailureShapeAndSourceUsability(ArchiveAssetType type, bool buffered)
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var encoded = Compress("AB"u8);
        byte[] malformed = [0xFF, 0xFF, 0xFF, 0xFF];
        byte[] carrier = [.. encoded, .. malformed];
        var good = Entry(0, encoded.Length, 2);
        ArchiveEntry[] rejected =
        [
            Entry(0, encoded.Length, 3),
            Entry(0, encoded.Length, 1),
            Entry(encoded.Length, malformed.Length, 2),
            Entry(0, encoded.Length, -1),
            Entry(0, encoded.Length, (long)int.MaxValue + 1),
            Entry(0, (long)int.MaxValue + 1, 2),
            Entry(carrier.Length, encoded.Length, 2),
            Entry(-1, encoded.Length, 2),
            Entry(0, -1, 2)
        ];
        using var archive = await CreateArchiveAsync(directory, carrier, type, [good, .. rejected], buffered);
        foreach (var entry in rejected)
        {
            var expected = Record.Exception(() => archive.ReadEntry(entry));
            var actual = Record.Exception(() =>
            {
                using var unexpected = archive.OpenRead(entry, token);
            });
            Assert.NotNull(expected);
            Assert.NotNull(actual);
            Assert.IsType(expected.GetType(), actual);
            Assert.Equal(expected.Message, actual.Message);
            Assert.Equal(expected.InnerException?.GetType(), actual.InnerException?.GetType());
            Assert.Equal("AB"u8.ToArray(), archive.ReadEntry(good));
            await using var recovered = archive.OpenRead(good, token);
            var bytes = new byte[2];
            await recovered.ReadExactlyAsync(bytes, token);
            Assert.Equal("AB"u8.ToArray(), bytes);
        }
    }

    /// <summary>Pre-cancellation takes precedence over invalid ranges and never closes the retained archive or its selected occurrence.</summary>
    /// <param name="type">The raw-DEFLATE archive type.</param>
    /// <param name="buffered">Whether the source is buffered.</param>
    [Theory]
    [InlineData(ArchiveAssetType.Zip, false)]
    [InlineData(ArchiveAssetType.Dtrz, false)]
    [InlineData(ArchiveAssetType.Zip, true)]
    [InlineData(ArchiveAssetType.Dtrz, true)]
    public async Task PreCanceledOpenLeavesOriginalSourceReadable(ArchiveAssetType type, bool buffered)
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var carrier = Compress("AB"u8);
        var good = Entry(0, carrier.Length, 2);
        var bad = Entry(long.MaxValue, carrier.Length, 2);
        using var archive = await CreateArchiveAsync(directory, carrier, type, [good, bad], buffered);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        await canceled.CancelAsync();
        var failure = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            using var unexpected = archive.OpenRead(bad, canceled.Token);
        });
        Assert.Equal(canceled.Token, failure.CancellationToken);
        Assert.Equal("AB"u8.ToArray(), archive.ReadEntry(good));
        await using var cursor = archive.OpenRead(good, token);
        Assert.Equal(65, cursor.ReadByte());
    }

    /// <summary>STORE entries preserve stored-size rules and buffered copy ownership rather than being routed through DEFLATE.</summary>
    /// <param name="type">The archive type with an unchanged STORE route.</param>
    /// <param name="buffered">Whether to exercise the independently captured raw snapshot instead of a file range.</param>
    [Theory]
    [InlineData(ArchiveAssetType.Zip, false)]
    [InlineData(ArchiveAssetType.Dtrz, false)]
    [InlineData(ArchiveAssetType.Zip, true)]
    [InlineData(ArchiveAssetType.Dtrz, true)]
    public async Task StoreEntriesKeepOriginalReadOnlyBytesAndBufferCopyPolicy(ArchiveAssetType type, bool buffered)
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        byte[] expected = [21, 22, 23, 24];
        byte[] carrier = [0xA1, 0xA2, .. expected, 0xA3];
        var entry = Entry(2, expected.Length, 100, compressed: false);
        using var archive = await CreateArchiveAsync(directory, carrier, type, [entry], buffered);
        var independent = archive.ReadEntry(entry);
        Assert.Equal(expected, independent);
        independent[0] = 0;
        await using (var cursor = archive.OpenRead(entry, token))
        {
            Assert.Equal(buffered, cursor is SnapshotArchiveEntryStream);
            Assert.False(cursor.CanWrite);
            Assert.Equal((long)expected.Length, cursor.Length);
            if (buffered)
            {
                Assert.IsType<SnapshotArchiveEntryStream>(cursor);
                carrier[2] = 0;
            }
            var actual = new byte[expected.Length];
            await cursor.ReadExactlyAsync(actual, token);
            Assert.Equal(expected, actual);
            Assert.Equal(-1, cursor.ReadByte());
        }
        if (buffered)
        {
            carrier[2] = expected[0];
        }
        Assert.Equal(expected, archive.ReadEntry(entry));
    }

    /// <summary>Constructs a real file or buffered backend over tiny synthetic bytes, without a production archive writer.</summary>
    /// <param name="directory">The exclusively test-owned location for the optional physical carrier.</param>
    /// <param name="data">The retained encoded carrier.</param>
    /// <param name="type">The existing archive decode interpretation.</param>
    /// <param name="entries">The independent original occurrence objects.</param>
    /// <param name="buffered">Whether to construct the nested-buffer backend.</param>
    /// <param name="parent">The optional independently owned parent for nested-buffer tests.</param>
    /// <returns>A caller-disposed real archive owner.</returns>
    private static async Task<IArchiveFileSystem> CreateArchiveAsync(VideoConversionTestDirectory directory, byte[] data,
        ArchiveAssetType type, IReadOnlyList<ArchiveEntry> entries, bool buffered, IArchiveFileSystem? parent = null)
    {
        if (buffered)
        {
            return CreateBufferArchive(data, type, entries, parent);
        }
        var path = Path.Combine(directory.Path, type == ArchiveAssetType.Dtrz ? "archive.dtrz" : "archive.zip");
        await File.WriteAllBytesAsync(path, data, TestContext.Current.CancellationToken);
        return new FileArchiveFileSystem(path, type, entries, null);
    }

    /// <summary>Constructs a direct synthetic buffer backend without changing factory nesting policy.</summary>
    /// <param name="data">The retained container bytes.</param>
    /// <param name="type">The original archive interpretation.</param>
    /// <param name="entries">The exact occurrence objects.</param>
    /// <param name="parent">An independently retained parent owner.</param>
    /// <returns>The caller-owned buffer backend.</returns>
    private static BufferArchiveFileSystem CreateBufferArchive(byte[] data, ArchiveAssetType type,
        IReadOnlyList<ArchiveEntry> entries, IArchiveFileSystem? parent = null)
        => new(data, parent is null ? "root.zip" : "root.wad::nested.dtrz", "root.wad", type,
            parent is null ? 0 : 1, entries, parent, () => data, null, null);

    /// <summary>Builds independent occurrence metadata with intentionally reusable labels.</summary>
    /// <param name="offset">The original carrier-relative position.</param>
    /// <param name="storedLength">The declared stored extent.</param>
    /// <param name="decodedLength">The declared output extent.</param>
    /// <param name="compressed">The original compression flag.</param>
    /// <returns>One distinct mutable table occurrence.</returns>
    private static ArchiveEntry Entry(long offset, long storedLength, long decodedLength, bool compressed = true)
        => new()
        {
            Name = "shared.bin", Directory = "assets", Offset = offset, CompressedSize = storedLength,
            Size = decodedLength, IsCompressed = compressed
        };

    /// <summary>Encodes a small raw-DEFLATE fixture using the framework encoder instead of production archive code.</summary>
    /// <param name="payload">The independent decoded expectation.</param>
    /// <returns>The complete encoded fixture.</returns>
    private static byte[] Compress(ReadOnlySpan<byte> payload)
    {
        using var output = new MemoryStream();
        using (var codec = new DeflateStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            codec.Write(payload);
        }
        return output.ToArray();
    }
}
