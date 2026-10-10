using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks bounded raw-DEFLATE preparation against independent bytes and the preserved ZIP decoder.</summary>
public sealed class DeflateEntrySnapshotTests
{
    /// <summary>Fragmented encoded sources, including empty output, yield every byte and drain opaque encoded padding.</summary>
    /// <param name="length">The independently expected decoded extent.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(131103)]
    public void PreparationUsesBoundedReadsAndPreservesExactOutput(int length)
    {
        var expected = Payload(length);
        var encoded = Compress(expected);
        var stored = new byte[encoded.Length + 70_001];
        encoded.CopyTo(stored, 0);
        stored.AsSpan(encoded.Length).Fill(0xD3);
        Assert.Equal(expected, ArchiveEntryDecoder.Decode(ArchiveAssetType.Zip, Entry(stored.Length, length), stored));
        using var source = new PkrSnapshotTestStream(stored, 113);
        using (var cursor = DeflateEntrySnapshot.Open(source, expected.Length, TestContext.Current.CancellationToken))
        {
            Assert.IsType<SnapshotArchiveEntryStream>(cursor);
            Assert.True(cursor.CanRead);
            Assert.True(cursor.CanSeek);
            Assert.False(cursor.CanWrite);
            Assert.Equal((long)expected.Length, cursor.Length);
            Assert.Equal(0, cursor.Position);
            var actual = new byte[expected.Length];
            cursor.ReadExactly(actual);
            Assert.Equal(expected, actual);
            Assert.Equal(-1, cursor.ReadByte());
            if (length > 65_550)
            {
                cursor.Position = 65_531;
                var crossing = new byte[19];
                cursor.ReadExactly(crossing);
                Assert.Equal(expected.AsSpan(65_531, crossing.Length).ToArray(), crossing);
            }
            Assert.Equal(stored.Length, source.BytesRead);
            Assert.True(source.EofReads > 0);
            Assert.InRange(source.MaximumRequested, 1, 64 * 1024);
            Assert.True(source.ReadCalls > 2);
            Assert.Equal(0, source.DisposeCalls);
        }
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeCalls);
    }

    /// <summary>Short, excessive, and malformed raw-DEFLATE input retain both ZIP and DTRZ decoder failure contracts.</summary>
    /// <param name="kind">An independently constructed output-size or codec defect.</param>
    [Theory]
    [InlineData("short")]
    [InlineData("excess")]
    [InlineData("codec")]
    public void InvalidPreparationRetainsOriginalZipDiagnostics(string kind)
    {
        var stored = kind == "codec" ? new byte[] { 0xFF, 0xFF, 0xFF, 0xFF } : Compress("AB"u8);
        var declared = kind == "short" ? 3 : 1;
        var entry = Entry(stored.Length, declared);
        var expected = Assert.Throws<InvalidDataException>(() => ArchiveEntryDecoder.Decode(ArchiveAssetType.Zip, entry, stored));
        var dtrz = Assert.Throws<InvalidDataException>(() => ArchiveEntryDecoder.Decode(ArchiveAssetType.Dtrz, entry, stored));
        Assert.Equal(expected.Message, dtrz.Message);
        Assert.Equal(expected.InnerException?.GetType(), dtrz.InnerException?.GetType());
        using var source = new PkrSnapshotTestStream(stored, 1);
        var actual = Assert.Throws<InvalidDataException>(() =>
        {
            using var unexpected = DeflateEntrySnapshot.Open(source, declared, TestContext.Current.CancellationToken);
        });
        Assert.Equal(expected.Message, actual.Message);
        Assert.Equal(expected.InnerException?.GetType(), actual.InnerException?.GetType());
        if (kind == "short")
        {
            Assert.Equal("Decompressed ZIP entry is shorter than its declared size of 3 bytes.", actual.Message);
            Assert.IsType<EndOfStreamException>(actual.InnerException);
        }
        else if (kind == "excess")
        {
            Assert.Equal("Decompressed ZIP entry exceeds its declared size of 1 bytes.", actual.Message);
        }
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeCalls);
    }

    /// <summary>Cancellation before input, during decoding, during padding, or at stored EOF preserves the original token.</summary>
    /// <param name="phase">The actual input-read boundary that requests cancellation.</param>
    [Theory]
    [InlineData("before")]
    [InlineData("decode")]
    [InlineData("padding")]
    [InlineData("eof")]
    public async Task CanceledPreparationNeverPublishesOrClosesBorrowedInput(string phase)
    {
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var payload = Payload(8_193);
        var encoded = Compress(payload);
        var stored = new byte[encoded.Length + 70_001];
        encoded.CopyTo(stored, 0);
        var consumed = 0;
        using var source = new PkrSnapshotTestStream(stored, 17)
        {
            AfterRead = count =>
            {
                consumed += count;
                if ((phase == "decode" && count > 0) ||
                    (phase == "padding" && consumed >= encoded.Length + 1_000) ||
                    (phase == "eof" && count == 0))
                {
                    canceled.Cancel(); // Observes the production synchronous read boundary.
                }
            }
        };
        if (phase == "before")
        {
            await canceled.CancelAsync();
        }
        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            using var unexpected = DeflateEntrySnapshot.Open(source, payload.Length, canceled.Token);
        });
        Assert.Equal(canceled.Token, actual.CancellationToken);
        Assert.True(canceled.IsCancellationRequested);
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeCalls);
        if (phase == "before")
        {
            Assert.Equal(0, source.ReadCalls);
        }
        else if (phase == "eof")
        {
            Assert.Equal(stored.Length, source.BytesRead);
            Assert.True(source.EofReads > 0);
        }
        else if (phase == "padding")
        {
            Assert.InRange(source.BytesRead, encoded.Length + 1_000, stored.Length - 1);
        }
        else
        {
            Assert.InRange(source.BytesRead, 1, encoded.Length - 1);
        }
    }

    /// <summary>Original input failures remain the thrown object in both codec reads and the subsequent opaque-padding drain.</summary>
    /// <param name="duringPadding">Whether input fails after the encoded DEFLATE payload has been consumed.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceFailuresRetainIdentityAndBorrowedOwnership(bool duringPadding)
    {
        var payload = Payload(2_003);
        var encoded = Compress(payload);
        var stored = new byte[encoded.Length + 70_001];
        encoded.CopyTo(stored, 0);
        var expected = new IOException("Original raw-DEFLATE source failure.");
        using var source = new PkrSnapshotTestStream(stored, 13)
        {
            Failure = expected,
            FailureOffset = duringPadding ? encoded.Length + 1_000 : 0
        };
        var actual = Assert.Throws<IOException>(() =>
        {
            using var unexpected = DeflateEntrySnapshot.Open(source, payload.Length, TestContext.Current.CancellationToken);
        });
        Assert.Same(expected, actual);
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeCalls);
        if (duringPadding)
        {
            Assert.InRange(source.BytesRead, encoded.Length, stored.Length - 1);
        }
    }

    /// <summary>The prepared cursor retains read-only MemoryStream position, read, write, and disposal behavior.</summary>
    [Fact]
    public async Task CursorMatchesOriginalMemoryStreamSemantics()
    {
        byte[] bytes = [7, 8, 9, 10, 11];
        using var source = new PkrSnapshotTestStream(Compress(bytes), 3);
        using var actual = DeflateEntrySnapshot.Open(source, bytes.Length, TestContext.Current.CancellationToken);
        using var expected = new MemoryStream(bytes, writable: false);
        foreach (var position in new long[] { 0, bytes.Length, 14, int.MaxValue })
        {
            expected.Position = position;
            actual.Position = position;
            Assert.Equal(expected.ReadByte(), actual.ReadByte());
            Assert.Equal(expected.Position, actual.Position);
        }
        Assert.Equal(expected.Seek(-1, SeekOrigin.End), actual.Seek(-1, SeekOrigin.End));
        Assert.Equal(expected.ReadByte(), actual.ReadByte());
        Assert.Equal(expected.Seek(12, SeekOrigin.End), actual.Seek(12, SeekOrigin.End));
        Assert.Equal(expected.Seek(-2, SeekOrigin.Current), actual.Seek(-2, SeekOrigin.Current));
        Assert.Equal(0, await actual.ReadAsync(new byte[3], TestContext.Current.CancellationToken));
        Assert.Equal(expected.Position, actual.Position);
        AssertFailureParity(() => expected.Position = -1, () => actual.Position = -1);
        AssertFailureParity(() => expected.Position = (long)int.MaxValue + 1, () => actual.Position = (long)int.MaxValue + 1);
        AssertFailureParity(() => expected.Seek(-6, SeekOrigin.Begin), () => actual.Seek(-6, SeekOrigin.Begin));
        AssertFailureParity(() => expected.Seek(0, (SeekOrigin)99), () => actual.Seek(0, (SeekOrigin)99));
        AssertFailureParity(() => expected.SetLength(1), () => actual.SetLength(1));
        AssertFailureParity(() => expected.Write(bytes, 0, 1), () => actual.Write(bytes, 0, 1));
        AssertFailureParity(() => Assert.Equal(0, expected.Read(bytes, -1, 1)),
            () => Assert.Equal(0, actual.Read(bytes, -1, 1)));
        await expected.FlushAsync(TestContext.Current.CancellationToken);
        await actual.FlushAsync(TestContext.Current.CancellationToken);
        await expected.DisposeAsync();
        await actual.DisposeAsync();
        Assert.Equal(expected.CanRead, actual.CanRead);
        Assert.Equal(expected.CanSeek, actual.CanSeek);
        Assert.Equal(expected.CanWrite, actual.CanWrite);
        AssertFailureParity(() => _ = expected.Length, () => _ = actual.Length);
        AssertFailureParity(() => expected.ReadByte(), () => actual.ReadByte());
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeCalls);
    }

    /// <summary>Creates metadata solely for the preserved decoder oracle, without a production archive writer.</summary>
    /// <param name="storedLength">The independently encoded byte count.</param>
    /// <param name="decodedLength">The declared output extent.</param>
    /// <returns>A compressed entry with no external source dependency.</returns>
    private static ArchiveEntry Entry(int storedLength, int decodedLength)
        => new() { Name = "fixture.bin", Size = decodedLength, CompressedSize = storedLength, IsCompressed = true };

    /// <summary>Creates deterministic small payloads that exercise multiple copy buffers.</summary>
    /// <param name="length">The desired fixture extent.</param>
    /// <returns>Independent expected decoded bytes.</returns>
    private static byte[] Payload(int length)
    {
        var bytes = new byte[length];
        new Random(0xDEA1).NextBytes(bytes);
        return bytes;
    }

    /// <summary>Constructs raw-DEFLATE bytes through the framework encoder, independent of archive writers.</summary>
    /// <param name="payload">The expected decoded bytes.</param>
    /// <returns>The complete small encoded fixture.</returns>
    private static byte[] Compress(ReadOnlySpan<byte> payload)
    {
        using var output = new MemoryStream();
        using (var codec = new DeflateStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            codec.Write(payload);
        }
        // The framework emits no bytes for an unwritten compressor; empty fixtures need a final empty block.
        return payload.IsEmpty ? [0x03, 0x00] : output.ToArray();
    }

    /// <summary>Compares stream exception type and applicable parameter identity without requiring platform message wording.</summary>
    /// <param name="originalAction">The preserved MemoryStream operation.</param>
    /// <param name="candidateAction">The prepared snapshot operation.</param>
    private static void AssertFailureParity(Action originalAction, Action candidateAction)
    {
        var expected = Record.Exception(originalAction);
        var actual = Record.Exception(candidateAction);
        Assert.NotNull(expected);
        Assert.NotNull(actual);
        Assert.IsType(expected.GetType(), actual);
        if (expected is ArgumentException expectedArgument)
        {
            Assert.Equal(expectedArgument.ParamName, Assert.IsAssignableFrom<ArgumentException>(actual).ParamName);
        }
    }
}
