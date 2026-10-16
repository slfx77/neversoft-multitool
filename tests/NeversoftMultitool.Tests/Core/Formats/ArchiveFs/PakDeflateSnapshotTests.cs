// SPDX-License-Identifier: 0BSD

using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks independent Deflate bytes, bounded decoded staging and the preserved encoded-tail contract.</summary>
public sealed class PakDeflateSnapshotTests
{
    /// <summary>Retains exact decoded bytes and the legacy decoder position while inspecting every opaque encoded byte.</summary>
    /// <param name="length">The independently generated nonempty decoded extent.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(8_193)]
    [InlineData(131_103)]
    public void BoundedPreparationMatchesLegacyBytesAndFinalPosition(int length)
    {
        var expected = Payload(length);
        var encoded = Compress(expected);
        var stored = WithTail(encoded);
        using var legacy = new NestedPkrCapturedInputStream(stored);
        Assert.True(PakArchive.TryInflate(legacy, out var legacyBytes));
        Assert.Equal(expected, legacyBytes);
        using var source = new NestedPkrCapturedInputStream(stored);
        using (var snapshot = PakDeflateSnapshot.TryCreate(source, TestContext.Current.CancellationToken))
        {
            Assert.NotNull(snapshot);
            Assert.Equal(length, snapshot.Length);
            Assert.Equal(0, snapshot.Stream.Position);
            Assert.True(snapshot.Stream.CanRead);
            Assert.True(snapshot.Stream.CanSeek);
            Assert.False(snapshot.Stream.CanWrite);
            Assert.IsNotType<MemoryStream>(snapshot.Stream);
            var actual = new byte[length];
            snapshot.Stream.ReadExactly(actual);
            Assert.Equal(expected, actual);
            Assert.Equal(-1, snapshot.Stream.ReadByte());
            snapshot.Stream.Position = length / 2;
            Assert.Equal(expected[length / 2], snapshot.Stream.ReadByte());
            Assert.Equal(stored.Length, source.BytesRead);
            Assert.Equal(legacy.Position, source.Position);
            Assert.InRange(source.Position, encoded.Length, stored.Length - 1);
            Assert.InRange(source.MaximumRequest, 1, 64 * 1024);
            Assert.Equal(0, source.ReleaseAttempts);
        }
        Assert.True(source.CanRead);
        Assert.Equal(0, source.ReleaseAttempts);
    }

    /// <summary>Invalid and empty codecs retain a null verdict only after complete encoded-tail verification.</summary>
    /// <param name="malformed">Whether the raw Deflate bytes are deliberately invalid rather than an encoded empty stream.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CleanInvalidOrEmptyInputDeclinesAfterTailVerification(bool malformed)
    {
        // A final fixed-Huffman block containing only its end symbol decodes to zero bytes.
        // DeflateStream may emit no wrapper bytes when its encoder receives no writes.
        var encoded = malformed ? new byte[] { 0xFF, 0xFF, 0xFF, 0xFF } : new byte[] { 0x03, 0x00 };
        var stored = WithTail(encoded);
        using var legacy = new NestedPkrCapturedInputStream(stored);
        Assert.False(PakArchive.TryInflate(legacy, out var legacyBytes));
        Assert.Empty(legacyBytes);
        using var source = new NestedPkrCapturedInputStream(stored);

        Assert.Null(PakDeflateSnapshot.TryCreate(source, TestContext.Current.CancellationToken));

        Assert.Equal(stored.Length, source.BytesRead);
        Assert.Equal(legacy.Position, source.Position);
        Assert.InRange(source.MaximumRequest, 1, 64 * 1024);
        Assert.True(source.CanRead);
        Assert.Equal(0, source.ReleaseAttempts);
    }

    /// <summary>A source failure during decode or encoded-tail verification remains the original exception.</summary>
    /// <param name="malformed">Whether the decoder declines before the later encoded-tail failure.</param>
    /// <param name="duringTail">Whether failure occurs beyond the codec payload rather than on its first input read.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void OriginalInputFailureNeverBecomesUnsupported(bool malformed, bool duringTail)
    {
        var encoded = malformed ? new byte[] { 0xFF, 0xFF, 0xFF, 0xFF } : Compress(Payload(8_193));
        var stored = WithTail(encoded);
        var expected = new IOException("Original wrapper input failed.");
        using var source = new NestedPkrCapturedInputStream(stored)
        {
            ReadFailure = expected,
            FailureOffset = duringTail ? encoded.Length + 10_000 : 0
        };

        var actual = Assert.Throws<IOException>(() =>
        {
            using var unexpected = PakDeflateSnapshot.TryCreate(source, TestContext.Current.CancellationToken);
        });

        Assert.Same(expected, actual);
        Assert.True(source.CanRead);
        Assert.Equal(0, source.ReleaseAttempts);
        Assert.InRange(source.MaximumRequest, 1, 64 * 1024);
        if (duringTail)
        {
            Assert.InRange(source.BytesRead, encoded.Length + 10_000, stored.Length - 1);
            Assert.InRange(source.Position, 1, encoded.Length + 4_093);
        }
    }

    /// <summary>Pre-cancellation, decode cancellation and encoded-tail cancellation retain the exact caller token.</summary>
    /// <param name="phase">The actual borrowed-input boundary that triggers cancellation.</param>
    [Theory]
    [InlineData("before")]
    [InlineData("decode")]
    [InlineData("tail")]
    public async Task CancellationPreservesTokenAndBorrowedSource(string phase)
    {
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var encoded = Compress(Payload(8_193));
        var stored = WithTail(encoded);
        var totalRead = 0;
        using var source = new NestedPkrCapturedInputStream(stored)
        {
            AfterRead = () =>
            {
                totalRead++;
                if (phase == "decode" || phase == "tail" && totalRead >= 7)
                {
                    canceled.Cancel();
                }
            }
        };
        if (phase == "before")
        {
            await canceled.CancelAsync();
        }

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            using var unexpected = PakDeflateSnapshot.TryCreate(source, canceled.Token);
        });

        Assert.Equal(canceled.Token, actual.CancellationToken);
        Assert.True(source.CanRead);
        Assert.Equal(0, source.ReleaseAttempts);
        if (phase == "before")
        {
            Assert.Equal(0, source.BytesRead);
        }
        else if (phase == "tail")
        {
            Assert.InRange(source.BytesRead, encoded.Length + 1, stored.Length - 1);
            Assert.InRange(source.Position, 1, encoded.Length + 4_093);
        }
        else
        {
            Assert.InRange(source.BytesRead, 1, encoded.Length - 1);
        }
    }

    /// <summary>A codec-shaped failure carrying a pending owner must propagate instead of silently declining.</summary>
    /// <param name="snapshotMarker">Whether the pending owner uses Shared snapshot cleanup or the generic input marker.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarkedUnsupportedFailureRetainsOriginalCauseAndOwner(bool snapshotMarker)
    {
        using var pending = new MemoryStream();
        var expected = new NotSupportedException("Partial wrapper storage is still retained.");
        expected.Data[snapshotMarker ? "SeekableInputSnapshot.InputRetirement" : StreamingMediaProcess.RetirementDataKey] = pending;
        using var source = new NestedPkrCapturedInputStream(Compress(Payload(17)))
        {
            ReadFailure = expected,
            FailureOffset = 0
        };

        var actual = Assert.Throws<NotSupportedException>(() =>
        {
            using var unexpected = PakDeflateSnapshot.TryCreate(source, TestContext.Current.CancellationToken);
        });

        Assert.Same(expected, actual);
        Assert.True(pending.CanRead);
        Assert.True(source.CanRead);
        Assert.Equal(0, source.ReleaseAttempts);
        var owner = AssetInputRetirement.GetRetirement(actual, "PakDeflateSnapshotTests.Pending",
            [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]], []);
        Assert.NotNull(owner);
        AssetInputRetirement.RetireOwner(new MediaInputOwner(owner));
        Assert.False(pending.CanRead);
        Assert.True(source.CanRead);
    }

    /// <summary>Generates deterministic small decoded data independently of any archive table writer.</summary>
    /// <param name="length">The requested payload extent.</param>
    /// <returns>Owned independent expected bytes.</returns>
    private static byte[] Payload(int length)
    {
        var bytes = new byte[length];
        new Random(0xD3F1A7E).NextBytes(bytes);
        return bytes;
    }

    /// <summary>Encodes headerless Deflate fixtures through the framework codec without application archive writers.</summary>
    /// <param name="payload">The independently expected decoded bytes.</param>
    /// <returns>The complete small compressed fixture.</returns>
    private static byte[] Compress(ReadOnlySpan<byte> payload)
    {
        using var encoded = new MemoryStream();
        using (var deflate = new DeflateStream(encoded, CompressionLevel.Fastest, leaveOpen: true))
        {
            deflate.Write(payload);
        }
        return encoded.ToArray();
    }

    /// <summary>Adds an opaque suffix larger than codec read-ahead to require an actual bounded tail pass.</summary>
    /// <param name="encoded">The independent raw Deflate bytes.</param>
    /// <returns>The encoded bytes followed by an uninterpreted nonempty suffix.</returns>
    private static byte[] WithTail(byte[] encoded)
    {
        var stored = new byte[encoded.Length + 70_001];
        encoded.CopyTo(stored, 0);
        stored.AsSpan(encoded.Length).Fill(0xD3);
        return stored;
    }
}
