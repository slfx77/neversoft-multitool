// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.IO.Compression;
using NeversoftMultitool.Core.Formats.Gob;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Gob;

/// <summary>Checks real GOB chunk copying, complete integrity admission and bounded borrowed-range access.</summary>
public sealed class GobChunkStreamingTests
{
    private static readonly byte[] _prefix = [0x31, 0x72, 0xA5];

    /// <summary>Large stored and compressed chunks preserve exact bytes without requesting whole source ranges.</summary>
    /// <param name="compressed">Whether the independent fixture uses the container's deflate wrapper.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LargeChunkUsesBoundedReadsAndRetainsBorrowedDestination(bool compressed)
    {
        var payload = Payload();
        var (gfc, gob) = Pair(payload, compressed);
        var original = gob.ToArray();
        var index = GobArchive.ReadIndex(gfc, gob.Length);
        var chunk = Assert.Single(index.Chunks);
        long next = chunk.Offset;
        var reads = 0;
        using var destination = new ObservedDestination();
        destination.Write(_prefix);
        destination.BeforeWrite = () => Assert.Equal(chunk.Offset + (long)chunk.StoredSize, next);

        void Read(long offset, Span<byte> bytes)
        {
            Assert.InRange(bytes.Length, 1, 64 * 1024);
            Assert.Equal(next, offset);
            gob.AsSpan((int)offset, bytes.Length).CopyTo(bytes);
            next += bytes.Length;
            reads++;
        }
        GobArchive.CopyFile(index, 0, Read, destination, TestContext.Current.CancellationToken);

        Assert.True(reads > 1);
        Assert.True(destination.CanWrite);
        Assert.Equal(_prefix.Concat(payload), destination.ToArray());
        Assert.Equal(_prefix.Length + payload.Length, destination.Position);
        Assert.Equal(original, gob);
        Assert.Equal(payload, GobArchive.ReadFile(index, 0, GobArchive.CreateReader(gob)));
        Assert.Equal(payload, GobCodec.Decode(chunk,
            gob.AsSpan((int)chunk.Offset, (int)chunk.StoredSize).ToArray(), payload.Length, "compatibility"));
    }

    /// <summary>Malformed stored integrity, wrapper, trailer and decoded limits never publish a partial chunk.</summary>
    /// <param name="failure">The independently changed original chunk declaration or encoded field.</param>
    [Theory]
    [InlineData("stored-checksum")]
    [InlineData("compressed-checksum")]
    [InlineData("header")]
    [InlineData("trailer")]
    [InlineData("short")]
    [InlineData("size")]
    public void MalformedChunkPreservesExistingDestination(string failure)
    {
        var payload = Payload();
        var compressed = failure != "stored-checksum";
        var stored = compressed ? Compress(payload) : payload;
        if (failure == "header")
        {
            stored[0] = 0;
        }
        else if (failure == "trailer")
        {
            stored[^1] ^= 1;
        }
        else if (failure == "short")
        {
            stored = stored[..5];
        }
        var (gfc, gob) = PairStored(stored, compressed, (uint)(payload.Length - (failure == "size" ? 1 : 0)));
        if (failure.EndsWith("checksum", StringComparison.Ordinal))
        {
            gfc[32] ^= 1;
        }
        var index = GobArchive.ReadIndex(gfc, gob.Length);
        using var destination = new ObservedDestination();
        destination.Write(_prefix);
        destination.BeforeWrite = () => Assert.Fail("Unvalidated chunk bytes reached the borrowed destination.");

        var error = Assert.Throws<InvalidDataException>(() => GobArchive.CopyFile(index, 0,
            GobArchive.CreateReader(gob), destination, TestContext.Current.CancellationToken));

        var expected = failure switch
        {
            "header" => "bad zlib header",
            "trailer" => "decompressed checksum mismatch",
            "short" => "compressed chunk is only 5 bytes",
            "size" => "decompressed output exceeds",
            _ => "stored checksum mismatch"
        };
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.Equal(_prefix, destination.ToArray());
        Assert.True(destination.CanWrite);
    }

    /// <summary>Pre-admission, stored-capture and output cancellation preserve the original token and borrowed ownership.</summary>
    /// <param name="boundary">The deterministic boundary that cancels this copy.</param>
    [Theory]
    [InlineData("before")]
    [InlineData("capture")]
    [InlineData("publish")]
    public void CancellationStopsAtBoundedBoundary(string boundary)
    {
        var (gfc, gob) = Pair(Payload(), compressed: true);
        var index = GobArchive.ReadIndex(gfc, gob.Length);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var destination = new ObservedDestination();
        destination.Write(_prefix);
        var reads = 0;
        var writes = 0;
        destination.BeforeWrite = () =>
        {
            writes++;
            if (boundary == "publish")
            {
                cancellation.Cancel();
            }
        };
        void Read(long offset, Span<byte> bytes)
        {
            reads++;
            gob.AsSpan((int)offset, bytes.Length).CopyTo(bytes);
            if (boundary == "capture")
            {
                cancellation.Cancel();
            }
        }
        if (boundary == "before")
        {
            cancellation.Cancel();
        }

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            GobArchive.CopyFile(index, 0, Read, destination, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        if (boundary == "publish")
        {
            Assert.True(reads > 1);
        }
        else
        {
            Assert.Equal(boundary == "before" ? 0 : 1, reads);
        }
        Assert.Equal(boundary == "publish" ? 1 : 0, writes);
        Assert.Equal(boundary == "publish" ? _prefix.Length + 64 * 1024 : _prefix.Length, destination.Length);
        Assert.True(destination.CanWrite);
    }

    /// <summary>A later bounded source failure preserves the actual exception before any destination publication.</summary>
    [Fact]
    public void SourceFailureRemainsPrimaryAndDoesNotPublish()
    {
        var (gfc, gob) = Pair(Payload(), compressed: false);
        var index = GobArchive.ReadIndex(gfc, gob.Length);
        var expected = new IOException("The next original stored range is unavailable.");
        using var destination = new ObservedDestination();
        destination.Write(_prefix);
        var reads = 0;
        void Read(long offset, Span<byte> bytes)
        {
            if (++reads == 2)
            {
                throw expected;
            }
            gob.AsSpan((int)offset, bytes.Length).CopyTo(bytes);
        }

        var actual = Assert.Throws<IOException>(() => GobArchive.CopyFile(index, 0, Read, destination,
            TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(2, reads);
        Assert.Equal(_prefix, destination.ToArray());
        Assert.True(destination.CanWrite);
    }

    /// <summary>Sniffing retains only the existing rule prefix while corruption beyond it still rejects the complete chunk.</summary>
    /// <param name="compressed">Whether the suffix corruption is in stored or compressed bytes.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SniffValidatesBeyondRecognizablePrefix(bool compressed)
    {
        var payload = Payload();
        "sawh"u8.CopyTo(payload);
        var (gfc, gob) = Pair(payload, compressed);
        var index = GobArchive.ReadIndex(gfc, gob.Length);
        var chunk = Assert.Single(index.Chunks);
        var prefix = GobCodec.ReadPrefix(chunk, GobArchive.CreateReader(gob), payload.Length, "sniff",
            TestContext.Current.CancellationToken);
        Assert.Equal(payload[..256], prefix);
        Assert.Equal(".hwas", GobContentTypes.Detect(prefix));
        gob[(int)(chunk.Offset + chunk.StoredSize - 1)] ^= 1;

        Assert.Throws<InvalidDataException>(() => GobCodec.ReadPrefix(chunk, GobArchive.CreateReader(gob),
            payload.Length, "sniff", TestContext.Current.CancellationToken));
        Assert.Null(GobNames.TryResolve(0xBADC0FFE));
        Assert.EndsWith(".bin", Assert.Single(GobArchive.BuildFileList(index, GobArchive.CreateReader(gob))).Name,
            StringComparison.Ordinal);
    }

    /// <summary>Malformed-content fallback preserves original failures that retain pending input ownership.</summary>
    /// <param name="marker">The existing snapshot or media-owner retirement marker.</param>
    [Theory]
    [InlineData("SeekableInputSnapshot.InputRetirement")]
    [InlineData(StreamingMediaProcess.RetirementDataKey)]
    public void SniffDoesNotSwallowPendingInputRetirement(string marker)
    {
        var (gfc, gob) = Pair(Payload(), compressed: false);
        var index = GobArchive.ReadIndex(gfc, gob.Length);
        Assert.Null(GobNames.TryResolve(0xBADC0FFE));
        using var pending = new MemoryStream();
        var expected = new InvalidDataException("The stored source failed while retaining an input owner.");
        expected.Data[marker] = pending;
        void Read(long _, Span<byte> __) => throw expected;

        var actual = Assert.Throws<InvalidDataException>(() => GobArchive.BuildFileList(index, Read));

        Assert.Same(expected, actual);
        Assert.Same(pending, actual.Data[marker]);
        Assert.True(pending.CanRead);
    }

    /// <summary>Creates one bounded synthetic chunk with deterministic bytes and no external fixture dependency.</summary>
    /// <returns>The independently owned half-megabyte decoded payload.</returns>
    private static byte[] Payload()
    {
        var payload = new byte[512 * 1024];
        for (var index = 0; index < payload.Length; index++)
        {
            payload[index] = (byte)(index * 73 ^ index >> 8);
        }
        return payload;
    }

    /// <summary>Encodes either original codec around one independently supplied logical payload.</summary>
    /// <param name="payload">The decoded oracle bytes.</param><param name="compressed">The codec selection.</param>
    /// <returns>An exact original GFC/GOB pair with prefix and suffix bytes outside the selected chunk.</returns>
    private static (byte[] Gfc, byte[] Gob) Pair(byte[] payload, bool compressed)
        => PairStored(compressed ? Compress(payload) : payload, compressed, (uint)payload.Length);

    /// <summary>Builds the actual single-chunk table, including its stored checksum and exact container extent.</summary>
    /// <param name="stored">Encoded chunk bytes, retained unchanged by the fixture.</param>
    /// <param name="compressed">Whether the chunk declares the z wrapper.</param>
    /// <param name="decodedLength">The independent logical-file limit.</param>
    /// <returns>Owned encoded index/data arrays for this test only.</returns>
    private static (byte[] Gfc, byte[] Gob) PairStored(byte[] stored, bool compressed, uint decodedLength)
    {
        const int offset = 13;
        var gob = new byte[offset + stored.Length + 17];
        stored.CopyTo(gob, offset);
        var gfc = new byte[48];
        BinaryPrimitives.WriteUInt32BigEndian(gfc, GobIndex.Magic);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(4), (uint)gob.Length);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(16), (uint)stored.Length);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(20), offset);
        BinaryPrimitives.WriteUInt16BigEndian(gfc.AsSpan(26), GobIndex.ChainEnd);
        gfc[28] = compressed ? GobCodec.Zlib : GobCodec.Stored;
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(32), GobCodec.Adler0(stored));
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(36), 0xBADC0FFE);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(40), decodedLength);
        return (gfc, gob);
    }

    /// <summary>Creates valid raw deflate framing whose stored size also exceeds the production read buffer.</summary>
    /// <param name="payload">The independent decoded fixture bytes.</param>
    /// <returns>The original header, uncompressed deflate blocks and seed-zero trailer.</returns>
    private static byte[] Compress(byte[] payload)
    {
        using var body = new MemoryStream();
        using (var deflate = new DeflateStream(body, CompressionLevel.NoCompression, leaveOpen: true))
        {
            deflate.Write(payload);
        }
        var result = new byte[2 + (int)body.Length + 4];
        result[0] = 0x78;
        result[1] = 0x9C;
        body.GetBuffer().AsSpan(0, (int)body.Length).CopyTo(result.AsSpan(2));
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(result.Length - 4), GobCodec.Adler0(payload));
        return result;
    }

    /// <summary>Observes actual bounded destination writes without owning or replacing production source handling.</summary>
    private sealed class ObservedDestination : MemoryStream
    {
        internal Action? BeforeWrite { get; set; }

        /// <summary>Checks each publication segment while retaining ordinary MemoryStream output semantics.</summary>
        /// <param name="buffer">The borrowed publication buffer.</param><param name="offset">Its first byte.</param>
        /// <param name="count">The exact publication length.</param>
        public override void Write(byte[] buffer, int offset, int count)
        {
            Assert.InRange(count, 1, 64 * 1024);
            BeforeWrite?.Invoke();
            base.Write(buffer, offset, count);
        }
    }
}
