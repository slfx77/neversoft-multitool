using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks compressed buffered PKR entries without changing the retained container or other entry contracts.</summary>
public sealed class BufferPkrStreamTests
{
    /// <summary>Duplicate nested occurrences keep exact independent decoded bytes, seek behavior, and their original owner.</summary>
    [Fact]
    public void NestedDuplicateOccurrencesKeepIndependentSnapshotsAndOriginalOwners()
    {
        var first = new byte[64 * 1024 + 31];
        new Random(731).NextBytes(first);
        byte[] second = [91, 92, 93, 94, 95, 96];
        var storedFirst = Compress(first);
        var storedSecond = Compress(second);
        const int prefix = 17;
        const int padding = 29;
        const int gap = 9;
        var secondOffset = prefix + storedFirst.Length + padding + gap;
        var carrier = new byte[secondOffset + storedSecond.Length + padding];
        carrier.AsSpan().Fill(0xD3);
        storedFirst.CopyTo(carrier, prefix);
        storedSecond.CopyTo(carrier, secondOffset);
        var originalCarrier = carrier.ToArray();
        var one = Entry(prefix, storedFirst.Length + padding, first.Length);
        var two = Entry(secondOffset, storedSecond.Length + padding, second.Length);
        byte[] parentBytes = [7, 8, 9];
        var parentEntry = Entry(0, parentBytes.Length, parentBytes.Length, compressed: false);
        using var parent = CreateArchive(parentBytes, ArchiveAssetType.Pre, [parentEntry]);
        using var archive = CreateArchive(carrier, ArchiveAssetType.Pkr, [one, two], parent);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
        Assert.NotNull(backend);
        Assert.Same(archive, backend.FileSystem);
        var selected = new ArchiveAssetSource(backend, two);
        Assert.Same(two, selected.Entry);
        Assert.Same(parent, archive.Parent);
        Assert.Equal(1, archive.NestingDepth);
        Assert.Equal(one.FullName, two.FullName);
        Assert.Equal(first, archive.ReadEntry(one));
        Assert.Equal(second, archive.ReadEntry(two));

        using (var secondCursor = selected.OpenRead(TestContext.Current.CancellationToken))
        {
            using (var firstCursor = archive.OpenRead(one, TestContext.Current.CancellationToken))
            {
                Assert.True(firstCursor.CanSeek);
                Assert.False(firstCursor.CanWrite);
                Assert.Equal((long)first.Length, firstCursor.Length);
                Assert.Equal(0, firstCursor.Position);
                var actualSecond = new byte[second.Length];
                secondCursor.ReadExactly(actualSecond);
                Assert.Equal(second, actualSecond);
                Assert.Equal(0, firstCursor.Position);
                var actualFirst = new byte[first.Length];
                firstCursor.ReadExactly(actualFirst);
                Assert.Equal(first, actualFirst);
                Assert.Equal(-1, firstCursor.ReadByte());

                using var originalCursor = new MemoryStream(first, writable: false);
                Assert.Equal(originalCursor.Seek(7, SeekOrigin.End), firstCursor.Seek(7, SeekOrigin.End));
                Assert.Equal(originalCursor.Position, firstCursor.Position);
                Assert.Equal(originalCursor.ReadByte(), firstCursor.ReadByte());
                firstCursor.Position = 65_531;
                var crossing = new byte[19];
                firstCursor.ReadExactly(crossing);
                Assert.Equal(first.AsSpan(65_531, crossing.Length).ToArray(), crossing);
            }
            secondCursor.Position = 1;
            Assert.Equal(92, secondCursor.ReadByte());
        }

        Assert.Equal(second, selected.ReadBytes());
        Assert.Equal(first, archive.ReadEntry(one));
        Assert.Equal(parentBytes, parent.ReadEntry(parentEntry));
        Assert.Equal(originalCarrier, carrier);
    }

    /// <summary>Malformed codec, decoded declarations and stored ranges preserve the original array reader's rejection.</summary>
    /// <param name="kind">The independent malformed condition.</param>
    [Theory]
    [InlineData("short")]
    [InlineData("excess")]
    [InlineData("zlib")]
    [InlineData("range")]
    [InlineData("negative-size")]
    [InlineData("negative-offset")]
    [InlineData("negative-stored")]
    public void MalformedEntryMatchesOriginalArrayReader(string kind)
    {
        var stored = kind == "zlib" ? new byte[] { 0, 0, 0, 0 } : Compress("AB"u8);
        var entry = Entry(0, stored.Length, 2);
        switch (kind)
        {
            case "short":
                entry.Size = 3;
                break;
            case "excess":
                entry.Size = 1;
                break;
            case "range":
                entry.Offset = stored.Length;
                break;
            case "negative-size":
                entry.Size = -1;
                break;
            case "negative-offset":
                entry.Offset = -1;
                break;
            case "negative-stored":
                entry.CompressedSize = -1;
                break;
        }

        using var archive = CreateArchive(stored, ArchiveAssetType.Pkr, [entry]);
        var expected = Record.Exception(() => archive.ReadEntry(entry));
        var actual = Record.Exception(() =>
        {
            using var unexpected = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        });
        Assert.NotNull(expected);
        Assert.NotNull(actual);
        Assert.IsType(expected.GetType(), actual);
        Assert.Equal(expected.Message, actual.Message);
        Assert.Equal(expected.InnerException?.GetType(), actual.InnerException?.GetType());
        if (kind != "zlib")
        {
            var good = Entry(0, stored.Length, 2);
            Assert.Equal("AB"u8.ToArray(), archive.ReadEntry(good));
        }
    }

    /// <summary>Uncompressed PKR, overloaded PAK flags and a different codec keep their old independently owned output.</summary>
    /// <param name="type">The existing entry route outside the new compressed PKR branch.</param>
    /// <param name="compressed">The original type-specific entry flag.</param>
    [Theory]
    [InlineData(ArchiveAssetType.Pkr, false)]
    [InlineData(ArchiveAssetType.Pak, true)]
    [InlineData(ArchiveAssetType.Zip, true)]
    public void OtherEntryRoutesKeepOriginalBytesAndIndependentArrayResults(ArchiveAssetType type, bool compressed)
    {
        byte[] expected = [21, 22, 23, 24];
        var stored = type == ArchiveAssetType.Zip ? Compress(expected, zlib: false) : expected.ToArray();
        byte[] carrier = [0xA1, 0xA2, .. stored, 0xA3];
        var originalCarrier = carrier.ToArray();
        var entry = Entry(2, stored.Length, expected.Length, compressed);
        using var archive = CreateArchive(carrier, type, [entry]);
        var independent = archive.ReadEntry(entry);
        Assert.Equal(expected, independent);
        independent[0] = 0;
        using (var cursor = archive.OpenRead(entry, TestContext.Current.CancellationToken))
        {
            var actual = new byte[expected.Length];
            cursor.ReadExactly(actual);
            Assert.Equal(expected, actual);
            Assert.Equal(-1, cursor.ReadByte());
            Assert.False(cursor.CanWrite);
        }
        Assert.Equal(expected, archive.ReadEntry(entry));
        Assert.Equal(originalCarrier, carrier);
    }

    /// <summary>Pre-cancellation wins before invalid range admission without reload work and leaves the source usable.</summary>
    [Fact]
    public async Task PreCanceledOpeningDoesNotReloadOrInvalidateTheSource()
    {
        var stored = Compress("AB"u8);
        var good = Entry(0, stored.Length, 2);
        var bad = Entry(long.MaxValue, stored.Length, 2);
        var reloads = 0;
        using var archive = CreateArchive(stored, ArchiveAssetType.Pkr, [good, bad], reload: () =>
        {
            reloads++;
            return stored;
        });
        var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
        Assert.NotNull(backend);
        var source = new ArchiveAssetSource(backend, good);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await canceled.CancelAsync();
        var failure = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            using var unexpected = archive.OpenRead(bad, canceled.Token);
        });
        Assert.Equal(canceled.Token, failure.CancellationToken);
        Assert.Equal(0, reloads);
        using (var cursor = source.OpenRead(TestContext.Current.CancellationToken))
        {
            var actual = new byte[2];
            await cursor.ReadExactlyAsync(actual, TestContext.Current.CancellationToken);
            Assert.Equal("AB"u8.ToArray(), actual);
        }
        Assert.Equal("AB"u8.ToArray(), source.ReadBytes());
        Assert.Same(archive, source.Backend.FileSystem);
        Assert.Equal(0, reloads);
    }

    /// <summary>Creates a bounded buffered archive without introducing physical source or parser fixture dependencies.</summary>
    /// <param name="data">The original retained container bytes.</param>
    /// <param name="type">The existing archive decoding rules.</param>
    /// <param name="entries">The original occurrence objects.</param>
    /// <param name="parent">An optional independently retained parent archive.</param>
    /// <param name="reload">Optional observation of the existing weak-buffer reload callback.</param>
    /// <returns>A caller-owned archive using the real internal constructor.</returns>
    private static BufferArchiveFileSystem CreateArchive(byte[] data, ArchiveAssetType type,
        IReadOnlyList<ArchiveEntry> entries, IArchiveFileSystem? parent = null, Func<byte[]>? reload = null)
    {
        return new BufferArchiveFileSystem(data, parent == null ? "root.wad" : "root.wad::nested.pkr",
            "root.wad", type, parent == null ? 0 : 1, entries, parent, reload ?? (() => data), null, null);
    }

    /// <summary>Creates a same-label occurrence with independently supplied stored and decoded extents.</summary>
    /// <param name="offset">The original container-relative stored position.</param>
    /// <param name="storedLength">The declared encoded or raw byte count.</param>
    /// <param name="decodedLength">The declared output byte count.</param>
    /// <param name="compressed">The original type-specific compression flag.</param>
    /// <returns>A mutable independent table entry, never looked up by its repeated name.</returns>
    private static ArchiveEntry Entry(long offset, long storedLength, long decodedLength, bool compressed = true)
    {
        return new ArchiveEntry
        {
            Name = "shared.bin", Directory = "assets", Offset = offset, Size = decodedLength,
            CompressedSize = storedLength, IsCompressed = compressed
        };
    }

    /// <summary>Builds independent compressed fixtures with the platform codec, without a production archive writer.</summary>
    /// <param name="payload">The exact expected decoded bytes.</param>
    /// <param name="zlib">True for PKR; false for the unchanged raw-DEFLATE ZIP fallback.</param>
    /// <returns>The small owned encoded fixture.</returns>
    private static byte[] Compress(ReadOnlySpan<byte> payload, bool zlib = true)
    {
        using var output = new MemoryStream();
        using (Stream codec = zlib
            ? new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true)
            : new DeflateStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            codec.Write(payload);
        }
        return output.ToArray();
    }
}
