using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Gob;

namespace NeversoftMultitool.Tests.Core.Formats.Gob;

/// <summary>Independent literal and generated sources pin streaming index validation, ownership and bounded workspace.</summary>
public sealed class GobIndexStreamTests
{
    /// <summary>Two literal chunks, distinct checksums, one chain and one chunkless file; no production writer constructs it.</summary>
    private static readonly byte[] LiteralIndex =
    [
        0, 0, 0x80, 8, 0, 0, 0, 32, 0, 0, 0, 2, 0, 0, 0, 2,
        0, 0, 0, 3, 0, 0, 0, 2, 0, 0, 0, 1, 0x30, 0, 0, 0,
        0, 0, 0, 5, 0, 0, 0, 10, 0, 0, 0x7f, 0xff, 0x7a, 0, 0, 0,
        1, 2, 3, 4, 0xa1, 0xb2, 0xc3, 0xd4,
        0x11, 0x22, 0x33, 0x44, 0, 0, 0, 8, 0, 0, 0, 0,
        0x55, 0x66, 0x77, 0x88, 0, 0, 0, 0, 0xff, 0xff, 0xff, 0xff
    ];

    /// <summary>Source-independent expected chunk words, including distinct checksum-table entries.</summary>
    private static readonly GobChunk[] ExpectedChunks =
    [
        new(3, 2, 1, 0x30, 0x01020304),
        new(5, 10, GobIndex.ChainEnd, 0x7a, 0xa1b2c3d4)
    ];

    /// <summary>Source-independent file fields, including the original no-chunk sentinel.</summary>
    private static readonly GobFile[] ExpectedFiles =
    [
        new(0x11223344, 8, 0),
        new(0x55667788, 0, GobIndex.NoChunk)
    ];

    /// <summary>Short reads and a preceding borrowed prefix preserve every literal word and the final cursor.</summary>
    /// <param name="maximumRead">The deliberately bounded per-read delivery.</param>
    /// <param name="prefixLength">Bytes outside the current index extent.</param>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(3, 7)]
    [InlineData(4096, 0)]
    [InlineData(4096, 9)]
    public void LiteralTablesMatchSpanFromCurrentPosition(int maximumRead, int prefixLength)
    {
        var bytes = new byte[prefixLength + LiteralIndex.Length];
        Array.Fill(bytes, (byte)0xcc, 0, prefixLength);
        LiteralIndex.CopyTo(bytes, prefixLength);
        using var source = new GobIndexStreamTestSource(bytes, maximumRead);
        source.Position = prefixLength;

        var streamed = GobIndex.Parse(source, TestContext.Current.CancellationToken);
        var spanned = GobIndex.Parse(LiteralIndex);

        Assert.Equal(32, streamed.GobLength);
        Assert.Equal(ExpectedChunks, streamed.Chunks);
        Assert.Equal(ExpectedFiles, streamed.Files);
        Assert.Equal(spanned.Chunks, streamed.Chunks);
        Assert.Equal(spanned.Files, streamed.Files);
        Assert.Equal(bytes.Length, source.Position);
        Assert.False(source.Disposed);
        Assert.True(source.CanRead);
    }

    /// <summary>Each original field/chain/length refusal has exactly the same diagnostic as the byte parser.</summary>
    /// <param name="failure">One independent fixture mutation, including competing invalid fields.</param>
    [Theory]
    [InlineData("magic")]
    [InlineData("truncated")]
    [InlineData("trailing")]
    [InlineData("reserved0")]
    [InlineData("reserved1")]
    [InlineData("reserved2")]
    [InlineData("codec")]
    [InlineData("range")]
    [InlineData("next")]
    [InlineData("first")]
    [InlineData("loop")]
    [InlineData("shared")]
    [InlineData("reserved-before-codec")]
    [InlineData("codec-before-range")]
    public void MalformedLiteralRetainsOriginalDiagnosticPriority(string failure)
    {
        var bytes = MutateLiteral(failure);
        using var source = new GobIndexStreamTestSource(bytes, maximumRead: 3);

        var original = Assert.Throws<InvalidDataException>(() => GobIndex.Parse(bytes));
        var streamed = Assert.Throws<InvalidDataException>(() =>
            GobIndex.Parse(source, TestContext.Current.CancellationToken));

        Assert.Equal(original.Message, streamed.Message);
        Assert.False(source.Disposed);
    }

    /// <summary>Huge lying counts/lengths reach actual EOF before either count-sized table allocation.</summary>
    /// <param name="chunks">The impossible advertised chunk count.</param>
    /// <param name="files">The impossible advertised file count.</param>
    [Theory]
    [InlineData(0u, 40000000u)]
    [InlineData(1000000u, 0u)]
    public void IncompleteHugeExtentRejectsBeforeCountAllocation(uint chunks, uint files)
    {
        var header = CreateHeader(chunks, files);
        var length = 16 + 20L * chunks + 12L * files;
        using var source = new GobIndexStreamTestSource(header, reportedLength: length);
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

        var error = Assert.Throws<InvalidDataException>(() =>
            GobIndex.Parse(source, TestContext.Current.CancellationToken));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        Assert.Equal($"GOB index length mismatch: header describes {length} bytes, file is 16.", error.Message);
        Assert.Equal(16, source.BytesRead);
        Assert.Equal(0, source.PositionChanges);
        Assert.InRange(source.MaximumRequestedRead, 16, 4096);
        Assert.InRange(allocated, 0, 65536);
        Assert.False(source.Disposed);
    }

    /// <summary>The original physical encoded-index envelope refuses oversized streams without walking virtual bytes.</summary>
    /// <param name="reportedLength">An advertised remaining extent above int.MaxValue.</param>
    [Theory]
    [InlineData(2147483648L)]
    [InlineData(long.MaxValue)]
    public void OversizedEncodedExtentRetainsOriginalAdmissionBeforeSourceReads(long reportedLength)
    {
        using var source = new GobIndexStreamTestSource(CreateHeader(0, 0), reportedLength: reportedLength);

        var error = Assert.Throws<IOException>(() => GobIndex.Parse(source, TestContext.Current.CancellationToken));

        Assert.Equal("GOB index exceeds the original 2 GB encoded-index limit.", error.Message);
        Assert.Equal(0, source.ReadCalls);
        Assert.Equal(0, source.PositionChanges);
        Assert.False(source.Disposed);
    }

    /// <summary>Incomplete headers preserve the existing magic diagnostic regardless of short source delivery.</summary>
    /// <param name="length">The number of physical header bytes.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(15)]
    public void ShortHeaderPreservesOriginalMagicFailure(int length)
    {
        var bytes = LiteralIndex[..length];
        using var source = new GobIndexStreamTestSource(bytes, maximumRead: 1);

        var original = Assert.Throws<InvalidDataException>(() => GobIndex.Parse(bytes));
        var streamed = Assert.Throws<InvalidDataException>(() =>
            GobIndex.Parse(source, TestContext.Current.CancellationToken));

        Assert.Equal(original.Message, streamed.Message);
        Assert.False(source.Disposed);
    }

    /// <summary>A fully readable collision count still precedes all chunk-field validation after extent admission.</summary>
    [Fact]
    public void CompleteExtentRetainsChainTerminatorCountRefusal()
    {
        const uint chunkCount = 32768;
        var header = CreateHeader(chunkCount, 0);
        const long length = 16 + 20L * chunkCount;
        using var source = new GobIndexStreamTestSource(length,
            position => position < 16 ? header[(int)position] : (byte)0);

        var error = Assert.Throws<InvalidDataException>(() =>
            GobIndex.Parse(source, TestContext.Current.CancellationToken));

        Assert.Equal("GOB index declares 32768 chunks, which collides with the 0x7FFF chain terminator.", error.Message);
        Assert.Equal(length, source.BytesRead);
        Assert.Equal(0, source.PositionChanges);
        Assert.False(source.Disposed);
    }

    /// <summary>A hidden byte beyond a dishonest Length cannot admit even an otherwise empty index.</summary>
    [Fact]
    public void ActualTrailingByteRejectsBeforeTablesAreAdmitted()
    {
        var bytes = CreateHeader(0, 0).Append((byte)0x99).ToArray();
        using var source = new GobIndexStreamTestSource(bytes, reportedLength: 16);

        var error = Assert.Throws<InvalidDataException>(() =>
            GobIndex.Parse(source, TestContext.Current.CancellationToken));

        Assert.Contains("continues past", error.Message, StringComparison.Ordinal);
        Assert.Equal(17, source.BytesRead);
        Assert.Equal(0, source.PositionChanges);
        Assert.False(source.Disposed);
    }

    /// <summary>First-pass and second-pass I/O failures preserve the exact exception and borrowed owner.</summary>
    /// <param name="readCall">The full-extent read or first post-verification record read.</param>
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void OriginalReadFailureIsNotWrappedOrRetired(int readCall)
    {
        var failure = new IOException("Independent GFC source failure.");
        using var source = new GobIndexStreamTestSource(LiteralIndex)
        {
            FailureReadCall = readCall,
            Failure = failure
        };

        var error = Assert.Throws<IOException>(() => GobIndex.Parse(source, TestContext.Current.CancellationToken));

        Assert.Same(failure, error);
        Assert.Equal(readCall, source.ReadCalls);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation before access and during either pass preserves the original token and stops further reads.</summary>
    /// <param name="cancelAfterRead">Zero cancels before parsing; other values identify a successful source read.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void CancellationStopsBoundedSourceWorkWithoutTakingOwnership(int cancelAfterRead)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var source = new GobIndexStreamTestSource(LiteralIndex);
        source.AfterRead = () =>
        {
            if (source.ReadCalls == cancelAfterRead)
            {
                cancellation.Cancel();
            }
        };
        if (cancelAfterRead == 0)
        {
            cancellation.Cancel();
        }

        var error = Assert.ThrowsAny<OperationCanceledException>(() => GobIndex.Parse(source, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(cancelAfterRead, source.ReadCalls);
        Assert.False(source.Disposed);
    }

    /// <summary>A source truncated after first-pass verification reports a second-pass EOF without closing its owner.</summary>
    [Fact]
    public void SourceChangingAfterVerificationDoesNotProducePartialTables()
    {
        using var source = new GobIndexStreamTestSource(LiteralIndex);
        source.AfterPositionChange = () => source.PhysicalLength = 16;

        var error = Assert.Throws<EndOfStreamException>(() =>
            GobIndex.Parse(source, TestContext.Current.CancellationToken));

        Assert.Equal("Unexpected end of GOB index (.gfc).", error.Message);
        Assert.Equal(1, source.PositionChanges);
        Assert.False(source.Disposed);
    }

    /// <summary>Workspace beyond returned file tables stays fixed rather than retaining a second encoded index.</summary>
    [Fact]
    public void GeneratedCompleteTableDoesNotAllocateItsEncodedExtent()
    {
        using (var warm = new GobIndexStreamTestSource(LiteralIndex))
        {
            GobIndex.Parse(warm, TestContext.Current.CancellationToken);
        }
        const int fileCount = 20000;
        var header = CreateHeader(0, fileCount);
        var length = 16 + 12L * fileCount;
        using var source = new GobIndexStreamTestSource(length, position =>
        {
            if (position < 16)
            {
                return header[(int)position];
            }
            if ((position - 16) % 12 >= 8)
            {
                return (byte)0xff;
            }
            return (byte)0;
        });
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

        var index = GobIndex.Parse(source, TestContext.Current.CancellationToken);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        Assert.Empty(index.Chunks);
        Assert.Equal(fileCount, index.Files.Count);
        Assert.Equal(new GobFile(0, 0, GobIndex.NoChunk), index.Files[0]);
        Assert.Equal(new GobFile(0, 0, GobIndex.NoChunk), index.Files[^1]);
        Assert.Equal(length, source.Position);
        Assert.InRange(source.MaximumRequestedRead, 16, 4096);
        Assert.InRange(allocated, 12L * fileCount, 12L * fileCount + 65536);
        Assert.False(source.Disposed);
    }

    /// <summary>The companion-length mismatch remains after full valid-index parsing and never closes the source.</summary>
    /// <param name="gobLength">The actual companion length supplied to the new overload.</param>
    [Theory]
    [InlineData(32)]
    [InlineData(33)]
    public void BorrowedArchiveOverloadRetainsCompanionLengthBehavior(long gobLength)
    {
        using var source = new GobIndexStreamTestSource(LiteralIndex, maximumRead: 3);
        if (gobLength == 32)
        {
            Assert.Equal(32, GobArchive.ReadIndex(source, gobLength, TestContext.Current.CancellationToken).GobLength);
        }
        else
        {
            var original = Assert.Throws<InvalidDataException>(() => GobArchive.ReadIndex(LiteralIndex, gobLength));
            var streamed = Assert.Throws<InvalidDataException>(() =>
                GobArchive.ReadIndex(source, gobLength, TestContext.Current.CancellationToken));
            Assert.Equal(original.Message, streamed.Message);
        }
        Assert.Equal(LiteralIndex.Length, source.Position);
        Assert.False(source.Disposed);
    }

    /// <summary>Unsupported borrowing contracts reject before reading and do not dispose caller state.</summary>
    [Fact]
    public void ReadAndSeekCapabilitiesAreRequiredWithoutTakingOwnership()
    {
        using var unreadable = new GobIndexStreamTestSource(LiteralIndex) { Readable = false };
        using var forwardOnly = new GobIndexStreamTestSource(LiteralIndex) { Seekable = false };

        Assert.Throws<ArgumentNullException>(() => GobIndex.Parse((Stream)null!, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() => GobIndex.Parse(unreadable, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() => GobIndex.Parse(forwardOnly, TestContext.Current.CancellationToken));
        Assert.Equal(0, unreadable.ReadCalls);
        Assert.Equal(0, forwardOnly.ReadCalls);
        Assert.False(unreadable.Disposed);
        Assert.False(forwardOnly.Disposed);
    }

    /// <summary>Writes only four literal big-endian header words; never invokes the production parser/writer.</summary>
    /// <param name="chunks">The independent declared chunk count.</param>
    /// <param name="files">The independent declared file count.</param>
    /// <returns>A new 16-byte index header with a zero-length data companion.</returns>
    private static byte[] CreateHeader(uint chunks, uint files)
    {
        var header = new byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(header, 0x8008);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), chunks);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12), files);
        return header;
    }

    /// <summary>Changes one independently identified field, extent or competing-field pair in the literal fixture.</summary>
    /// <param name="failure">The explicit mutation named by the refusal theory.</param>
    /// <returns>Fresh fixture bytes; the shared literal remains untouched.</returns>
    private static byte[] MutateLiteral(string failure)
    {
        var bytes = LiteralIndex.ToArray();
        switch (failure)
        {
            case "magic": bytes[3] ^= 1; break;
            case "truncated": return bytes[..^1];
            case "trailing": return bytes.Append((byte)0).ToArray();
            case "reserved0": bytes[24] = 1; break;
            case "reserved1": bytes[29] = 1; break;
            case "reserved2": bytes[31] = 1; break;
            case "codec": bytes[28] = 0x71; break;
            case "range": BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), 31); break;
            case "next": BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(26), 2); break;
            case "first": BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(64), 2); break;
            case "loop": BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(42), 0); break;
            case "shared": BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(76), 1); break;
            case "reserved-before-codec": bytes[24] = 1; bytes[28] = 0x71; break;
            case "codec-before-range": bytes[28] = 0x71; BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), 31); break;
            default: throw new ArgumentOutOfRangeException(nameof(failure));
        }
        return bytes;
    }
}
