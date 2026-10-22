// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.IO.Compression;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Nds;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks borrowed JAMDAT coordinates, bounded metadata reads and cancellation without joining payloads.</summary>
public sealed class JamdatStreamedInputTests
{
    private const int ChunkSize = 4096;
    private const int MemberSize = 6000;

    /// <summary>The stream route preserves the original two-member grammar and the caller's cursor.</summary>
    [Fact]
    public void JoinedStreamListsIndependentOffsetsWithoutMovingCaller()
    {
        using var input = new MemoryStream(JamdatArchiveFixture.Build(ChunkSize, 6), writable: false);
        input.Position = 7;

        var entries = JamdatArchive.GetFileList(input, TestContext.Current.CancellationToken);

        Assert.Collection(entries,
            first => AssertEntry(first, "member_000.bin", 17, 6),
            second => AssertEntry(second, "member_001.bin", 23, 6));
        Assert.Equal(7, input.Position);
        Assert.True(input.CanRead);
    }

    /// <summary>A literal signed-short count and an offset table spanning game.0/game.1 retain absolute coordinates.</summary>
    [Fact]
    public void DirectoryCrossesPhysicalChunkBoundary()
    {
        // 1024 is encoded as 01 10, independently of the production count reader.
        // Eight header bytes, two count bytes and 1024 big-endian offsets end at 4106.
        const int count = 1024;
        const int payloadStart = 4106;
        var data = new byte[5130];
        BinaryPrimitives.WriteInt32BigEndian(data, 4096);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), 5130);
        data[8] = 0x01;
        data[9] = 0x10;
        for (var index = 0; index < count; index++)
        {
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(10 + index * 4), payloadStart + index);
        }
        var chunks = CaptureChunks(data);
        try
        {
            var entries = JamdatArchive.GetFileList(chunks, TestContext.Current.CancellationToken);

            Assert.Equal(1024, entries.Count);
            AssertEntry(entries[0], "member_000.bin", 4106, 1);
            AssertEntry(entries[1023], "member_1023.bin", 5129, 1);
            Assert.All(entries, entry => Assert.Equal(1, entry.Size));
            Assert.InRange(chunks[1].BytesRead, 10, 32);
            AssertBorrowedCursors(chunks);
        }
        finally
        {
            DisposeChunks(chunks);
        }
    }

    /// <summary>Listing a virtual 16 MiB bundle reads only its 17-byte table and allocates substantially less than its body.</summary>
    [Fact]
    public void LargeVirtualBundleListsWithBoundedReadsAndAllocation()
    {
        const int totalLength = 16 * 1024 * 1024;
        // Chunk size 16384; length 16777216; count 2; absolute offsets 17 and 16777215.
        byte[] header = [0, 0, 0x40, 0, 1, 0, 0, 0, 4, 0, 0, 0, 17, 0, 0xFF, 0xFF, 0xFF];
        var chunks = new NdsStreamingTestInput[1024];
        for (var index = 0; index < chunks.Length; index++)
        {
            chunks[index] = new NdsStreamingTestInput(index == 0 ? header : [], 16384, maximumRead: 3)
            {
                Position = index + 5
            };
        }
        try
        {
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

            var entries = JamdatArchive.GetFileList(chunks, TestContext.Current.CancellationToken);

            var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            Assert.Collection(entries,
                first => AssertEntry(first, "member_000.bin", 17, totalLength - 18),
                second => AssertEntry(second, "member_001.bin", 16777215, 1));
            Assert.InRange(chunks.Sum(static chunk => chunk.BytesRead), 17, 64);
            Assert.Equal(17, chunks[0].FurthestRead);
            Assert.All(chunks.Skip(1), static chunk => Assert.Equal(0, chunk.BytesRead));
            Assert.InRange(allocated, 0, 2 * 1024 * 1024);
            AssertBorrowedCursors(chunks);
        }
        finally
        {
            DisposeChunks(chunks);
        }
    }

    /// <summary>The public member reader retrieves one trailing byte without allocating the physical 8 MiB joined bundle.</summary>
    [Fact]
    public async Task PublicReadEntryReadsTrailingByteWithoutJoiningPhysicalBundle()
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        // Chunk size 16384; length 8388608; count 2; absolute offsets 17 and 8388607.
        byte[] header = [0, 0, 0x40, 0, 0, 0x80, 0, 0, 4, 0, 0, 0, 17, 0, 0x7F, 0xFF, 0xFF];
        byte[] lastByte = [0xA5];
        for (var index = 0; index < 512; index++)
        {
            token.ThrowIfCancellationRequested();
            var chunkPath = Path.Combine(directory.Path, $"game.{index}");
            await using var chunk = new FileStream(chunkPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous);
            chunk.SetLength(16384);
            if (index == 0)
            {
                await chunk.WriteAsync(header, token);
            }
            else if (index == 511)
            {
                chunk.Position = 16383;
                await chunk.WriteAsync(lastByte, token);
            }
        }
        var firstPath = Path.Combine(directory.Path, "game.0");
        var member = new ArchiveEntry
        {
            Name = "member_001.bin",
            Offset = 8388607,
            Size = 1,
            CompressedSize = 1
        };

        var warm = JamdatArchive.ReadEntry(firstPath, member);
        Assert.Equal(lastByte, warm);
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

        var actual = JamdatArchive.ReadEntry(firstPath, member);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Assert.Equal(lastByte, actual);
        Assert.InRange(allocated, 0, 4 * 1024 * 1024);
        using var exclusivePrimary = new FileStream(firstPath, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(16384, exclusivePrimary.Length);
    }

    /// <summary>Short source reads cross physical chunks and extract exact member bytes without taking cursor ownership.</summary>
    [Fact]
    public void ShortReadsAndExtractionPreserveBorrowedChunks()
    {
        using var directory = new AudioConversionTestDirectory();
        var chunks = CaptureChunks(JamdatArchiveFixture.Build(ChunkSize, MemberSize));
        try
        {
            using (var joined = new JamdatChunkReadStream(chunks, TestContext.Current.CancellationToken))
            {
                Assert.Equal(12017, joined.Length);
                Assert.Equal(4094, joined.Seek(4094, SeekOrigin.Begin));
                Span<byte> boundary = stackalloc byte[5];
                joined.ReadExactly(boundary);
                Assert.Equal(new byte[] { 1, 1, 1, 1, 1 }, boundary.ToArray());
                Assert.Equal(4099, joined.Position);
                var progress = new List<(int Current, int Total)>();
                var output = Path.Combine(directory.Path, "output");

                JamdatArchive.ExtractFiles(joined, output,
                    (current, total) => progress.Add((current, total)), TestContext.Current.CancellationToken);

                Assert.Equal(ExpectedPayload(1), File.ReadAllBytes(MemberPath(output, "member_000.bin")));
                Assert.Equal(ExpectedPayload(2), File.ReadAllBytes(MemberPath(output, "member_001.bin")));
                Assert.Equal(new[] { (1, 2), (2, 2) }, progress);
                Assert.Equal(4099, joined.Position);
                AssertBorrowedCursors(chunks);
            }
            AssertBorrowedCursors(chunks);
        }
        finally
        {
            DisposeChunks(chunks);
        }
    }

    /// <summary>Invalid count or offset metadata fails before any output directory or completed-member callback.</summary>
    /// <param name="defect">The independent grammar corruption.</param>
    [Theory]
    [InlineData("count")]
    [InlineData("offset")]
    public void MalformedDirectoryRejectsBeforeOutput(string defect)
    {
        using var directory = new AudioConversionTestDirectory();
        var data = JamdatArchiveFixture.Build(ChunkSize, 100);
        if (defect == "count")
        {
            data[8] = 0;
        }
        else
        {
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(9), 16);
        }
        var chunks = CaptureChunks(data);
        try
        {
            var output = Path.Combine(directory.Path, "output");
            var callbacks = 0;

            Assert.Throws<InvalidDataException>(() => JamdatArchive.ExtractFiles(chunks, output,
                (_, _) => callbacks++, TestContext.Current.CancellationToken));

            Assert.Equal(0, callbacks);
            Assert.False(Directory.Exists(output));
            AssertBorrowedCursors(chunks);
        }
        finally
        {
            DisposeChunks(chunks);
        }
    }

    /// <summary>Missing chunks and wrong physical extents fail admission before destination creation.</summary>
    /// <param name="defect">Whether the last chunk is absent or the middle chunk is one byte short.</param>
    [Theory]
    [InlineData("count")]
    [InlineData("extent")]
    public void PhysicalChunkMismatchRejectsBeforeOutput(string defect)
    {
        using var directory = new AudioConversionTestDirectory();
        var chunks = CaptureChunks(JamdatArchiveFixture.Build(ChunkSize, MemberSize));
        using var shortChunk = new NdsStreamingTestInput([], 4095) { Position = 6 };
        IReadOnlyList<Stream> selected = defect == "count"
            ? [chunks[0], chunks[1]]
            : [chunks[0], shortChunk, chunks[2]];
        try
        {
            var output = Path.Combine(directory.Path, "output");

            Assert.Throws<InvalidDataException>(() => JamdatArchive.ExtractFiles(selected, output,
                token: TestContext.Current.CancellationToken));

            Assert.False(Directory.Exists(output));
            AssertBorrowedCursors(chunks);
            Assert.True(shortChunk.CanRead);
            Assert.Equal(6, shortChunk.Position);
        }
        finally
        {
            DisposeChunks(chunks);
        }
    }

    /// <summary>A source returning EOF inside admitted metadata fails without retiring or moving the original cursor.</summary>
    [Fact]
    public void TruncatedMetadataReadPreservesBorrowedCursor()
    {
        using var input = new NdsStreamingTestInput(JamdatArchiveFixture.Build(ChunkSize, 100), 217,
            maximumRead: 3, readableLength: 15) { Position = 7 };
        using var joined = new JamdatChunkReadStream([input], TestContext.Current.CancellationToken);
        joined.Position = 3;

        Assert.Throws<EndOfStreamException>(() => JamdatArchive.GetFileList(joined,
            TestContext.Current.CancellationToken));

        Assert.Equal(3, joined.Position);
        Assert.Equal(7, input.Position);
        Assert.True(input.CanRead);
    }

    /// <summary>Cancellation during a table read reports the caller token and restores the original cursor.</summary>
    [Fact]
    public void CancellationDuringMetadataReadPreservesCallerTokenAndCursor()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        NdsStreamingTestInput? observed = null;
        using var input = observed = new NdsStreamingTestInput(JamdatArchiveFixture.Build(ChunkSize, 100), 217,
            maximumRead: 3)
        {
            Position = 7,
            AfterRead = () =>
            {
                if (observed!.FurthestRead >= 13)
                {
                    cancellation.Cancel();
                }
            }
        };

        var failure = Assert.Throws<OperationCanceledException>(() => JamdatArchive.GetFileList(new Stream[] { input },
            cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(7, input.Position);
        Assert.True(input.CanRead);
    }

    /// <summary>Mid-member cancellation preserves prior output and borrowed ownership without publishing a partial member.</summary>
    /// <param name="priorDestination">Whether an independently authored destination already exists before copying.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationDuringMemberCopyPreservesCallerTokenAndCursor(bool priorDestination)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var data = JamdatArchiveFixture.Build(ChunkSize, MemberSize);
        NdsStreamingTestInput? observed = null;
        using var input = observed = new NdsStreamingTestInput(data.AsSpan(0, 4096).ToArray(), 4096,
            maximumRead: 31)
        {
            Position = 5,
            AfterRead = () =>
            {
                if (observed!.FurthestRead > 17)
                {
                    cancellation.Cancel();
                }
            }
        };
        using var middle = new NdsStreamingTestInput(data.AsSpan(4096, 4096).ToArray(), 4096) { Position = 6 };
        using var last = new NdsStreamingTestInput(data.AsSpan(8192).ToArray(), 3825) { Position = 7 };
        NdsStreamingTestInput[] chunks = [input, middle, last];
        var output = Path.Combine(directory.Path, "output");
        var firstPath = MemberPath(output, "member_000.bin");
        byte[] originalDestination = [0xD3, 0x19, 0x7E, 0, 0xA5];
        if (priorDestination)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(firstPath)!);
            File.WriteAllBytes(firstPath, originalDestination);
        }
        var callbacks = 0;

        var failure = Assert.Throws<OperationCanceledException>(() => JamdatArchive.ExtractFiles(chunks, output,
            (_, _) => callbacks++, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, callbacks);
        Assert.False(File.Exists(MemberPath(output, "member_001.bin")));
        if (priorDestination)
        {
            Assert.Equal(originalDestination, File.ReadAllBytes(firstPath));
        }
        else
        {
            Assert.False(File.Exists(firstPath));
        }
        var files = Directory.Exists(output) ? Directory.GetFiles(output, "*", SearchOption.AllDirectories) : [];
        string[] expectedFiles = priorDestination ? [firstPath] : [];
        Assert.Equal(expectedFiles, files);
        AssertBorrowedCursors(chunks);
    }

    /// <summary>Write-only and nonseekable inputs are rejected without transferring their ownership.</summary>
    [Fact]
    public void MissingReadOrSeekCapabilitiesRejectBeforeReading()
    {
        using var directory = new AudioConversionTestDirectory();
        using var writeOnly = new FileStream(Path.Combine(directory.Path, "write-only.bin"), FileMode.Create,
            FileAccess.Write, FileShare.None);
        using var inner = new MemoryStream(JamdatArchiveFixture.Build(ChunkSize, 6), writable: false);
        inner.Position = 7;
        using var nonseekable = new GZipStream(inner, CompressionMode.Decompress, leaveOpen: true);

        Assert.Throws<ArgumentException>(() => new JamdatChunkReadStream([writeOnly],
            TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() => new JamdatChunkReadStream([nonseekable],
            TestContext.Current.CancellationToken));

        Assert.True(writeOnly.CanWrite);
        Assert.Equal(0, writeOnly.Position);
        Assert.True(nonseekable.CanRead);
        Assert.Equal(7, inner.Position);
    }

    /// <summary>Captures only the small synthetic source into short-read physical chunks with distinct caller cursors.</summary>
    /// <param name="data">An independently authored small JAMDAT bundle.</param>
    /// <returns>The owned test streams, each initially positioned at its numeric index plus five.</returns>
    private static NdsStreamingTestInput[] CaptureChunks(byte[] data)
    {
        var chunks = new NdsStreamingTestInput[(data.Length + ChunkSize - 1) / ChunkSize];
        for (var index = 0; index < chunks.Length; index++)
        {
            var length = Math.Min(ChunkSize, data.Length - index * ChunkSize);
            chunks[index] = new NdsStreamingTestInput(data.AsSpan(index * ChunkSize, length).ToArray(), length,
                maximumRead: 3) { Position = index + 5 };
        }
        return chunks;
    }

    /// <summary>Checks published member metadata against independently stated names, positions and extents.</summary>
    /// <param name="entry">The actual published member.</param>
    /// <param name="name">Its independently expected synthetic name.</param>
    /// <param name="offset">Its independently expected absolute source position.</param>
    /// <param name="size">Its independently expected uncompressed extent.</param>
    private static void AssertEntry(ArchiveEntry entry, string name, long offset, long size)
    {
        Assert.Equal(name, entry.Name);
        Assert.Equal(name, entry.FullName);
        Assert.Equal(offset, entry.Offset);
        Assert.Equal(size, entry.Size);
        Assert.Equal(size, entry.CompressedSize);
        Assert.False(entry.IsCompressed);
    }

    /// <summary>Checks that borrowed streams remain live at their distinct pre-operation positions.</summary>
    /// <param name="chunks">The original physical streams.</param>
    private static void AssertBorrowedCursors(NdsStreamingTestInput[] chunks)
    {
        for (var index = 0; index < chunks.Length; index++)
        {
            Assert.True(chunks[index].CanRead);
            Assert.Equal(index + 5, chunks[index].Position);
            Assert.Equal(0, chunks[index].DisposeAttempts);
        }
    }

    /// <summary>Retires only the small synthetic streams created by the current test.</summary>
    /// <param name="chunks">The test-owned physical streams.</param>
    private static void DisposeChunks(IEnumerable<Stream> chunks)
    {
        foreach (var chunk in chunks)
        {
            chunk.Dispose();
        }
    }

    /// <summary>Creates the independent repeated-byte expectation for one 6000-byte member.</summary>
    /// <param name="value">The fixture's literal member byte.</param>
    /// <returns>The complete independently specified member body.</returns>
    private static byte[] ExpectedPayload(byte value)
    {
        var bytes = new byte[MemberSize];
        Array.Fill(bytes, value);
        return bytes;
    }

    /// <summary>States the existing game directory and numeric member output convention.</summary>
    /// <param name="output">The isolated destination root.</param>
    /// <param name="name">The independently expected member name.</param>
    /// <returns>The exact expected member output path.</returns>
    private static string MemberPath(string output, string name) => Path.Combine(output, "game", name);
}
