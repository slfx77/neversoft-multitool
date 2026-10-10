using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Exercises real source admission with the existing source/cursor fixtures and codec metadata.</summary>
public sealed class VagSourceProbeTests
{
    /// <summary>Both cursor capabilities retain metadata from the existing raw, VAG, KVAG and stereo rules.</summary>
    /// <param name="seekable">Whether the adapter borrows a range instead of preparing its existing snapshot.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SourceMetadataMatchesExistingByteRulesWithoutWholePayloadReads(bool seekable)
    {
        foreach (var data in MetadataFixtures())
        {
            var original = data.ToArray();
            using var cursor = new BinkProbeTestStream(data, data.Length, maximumRead: 2033, seekable: seekable);
            using var source = new WavePassThroughTestSource("voice", () => cursor);

            var actual = VagDecoder.ProbeHeaderlessSource(source, TestContext.Current.CancellationToken);

            Assert.Equal(VagDecoder.Probe(data), actual);
            Assert.True(cursor.BytesRead >= data.Length);
            Assert.InRange(cursor.MaximumRequested, 1, 65536);
            Assert.Equal(1, source.Opens);
            Assert.Equal(0, source.Reads);
            Assert.Equal(1, cursor.DisposeCount);
            Assert.True(cursor.Closed);
            Assert.False(source.Disposed);
            Assert.Equal(original, data);
        }
    }

    /// <summary>Known KVAG stereo metadata is established independently of the refactored span probe.</summary>
    /// <param name="seekable">Whether the adapter uses its borrowed range or existing snapshot.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KvagAdmissionRetainsKnownRateChannelsAndFrameDuration(bool seekable)
    {
        var data = KvagFixture();
        using var cursor = new BinkProbeTestStream(data, data.Length, maximumRead: 3, seekable: seekable);
        using var source = new WavePassThroughTestSource("stereo-kvag", () => cursor);

        var actual = VagDecoder.ProbeHeaderlessSource(source, TestContext.Current.CancellationToken);

        Assert.NotNull(actual);
        Assert.True(actual.HasHeader);
        Assert.Null(actual.Name);
        Assert.Equal(16000, actual.SampleRate);
        Assert.Equal(2, actual.Channels);
        Assert.Equal(18d / 16000, actual.DurationSeconds);
        Assert.True(cursor.BytesRead >= data.Length);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.False(source.Disposed);
    }

    /// <summary>Only positive, aligned inputs remain candidates, after the complete input is read.</summary>
    /// <param name="length">The exact readable extent of the sparse fixture.</param>
    /// <param name="admitted">The existing positive 16-byte candidate gate.</param>
    [Theory]
    [InlineData(0, false)]
    [InlineData(15, false)]
    [InlineData(16, true)]
    [InlineData(17, false)]
    [InlineData(32, true)]
    public void PositiveAlignedExtentRetainsTheExistingCallerGate(int length, bool admitted)
    {
        foreach (var seekable in new[] { true, false })
        {
            using var cursor = new BinkProbeTestStream([], length, maximumRead: 3, seekable: seekable);
            using var source = new WavePassThroughTestSource("gate", () => cursor);

            var actual = VagDecoder.ProbeHeaderlessSource(source, TestContext.Current.CancellationToken);

            Assert.Equal(admitted, actual != null);
            Assert.True(cursor.BytesRead >= length);
            Assert.Equal(1, source.Opens);
            Assert.Equal(0, source.Reads);
            Assert.Equal(1, cursor.DisposeCount);
            Assert.False(source.Disposed);
        }
    }

    /// <summary>A late suffix fault cannot be hidden by an SPU end marker or an inadmissible partial tail.</summary>
    /// <param name="seekable">Whether the fault is seen during direct drain or existing snapshot preparation.</param>
    /// <param name="length">An aligned candidate or one with an inadmissible partial tail.</param>
    [Theory]
    [InlineData(true, 8192)]
    [InlineData(false, 8192)]
    [InlineData(true, 8193)]
    [InlineData(false, 8193)]
    public void FullInputFaultPrecedesCodecAndAlignmentWithOriginalCleanupDiagnostics(bool seekable, int length)
    {
        var prefix = new byte[16];
        prefix[1] = SpuAdpcm.FlagEnd;
        var expected = new IOException("Original source suffix fault after the end marker.");
        var cleanup = new IOException("Independent cursor retirement fault.");
        using var cursor = new BinkProbeTestStream(prefix, length, maximumRead: 8, seekable: seekable)
        {
            FailAfterBytes = 6144,
            ReadFailure = expected,
            CloseFailure = cleanup
        };
        using var source = new WavePassThroughTestSource("late-fault", () => cursor);

        var actual = Assert.Throws<IOException>(() =>
            VagDecoder.ProbeHeaderlessSource(source, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Same(cleanup, actual.Data["AudioSourceInput.InputCleanupFailure"]);
        Assert.True(cursor.ReadFailureRaised);
        Assert.Equal(6144, cursor.BytesRead);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.False(source.Disposed);
    }

    /// <summary>Actual truncation remains input I/O even when KVAG declares the retained extent exactly.</summary>
    [Fact]
    public void ShorterActualSourceCannotAdmitKvagFromItsDeclaredExtent()
    {
        var data = KvagFixture();
        using var cursor = new BinkProbeTestStream(data, declaredLength: data.Length,
            actualLength: 16, maximumRead: 3);
        using var source = new WavePassThroughTestSource("short-kvag", () => cursor);

        Assert.Throws<EndOfStreamException>(() =>
            VagDecoder.ProbeHeaderlessSource(source, TestContext.Current.CancellationToken));

        Assert.Equal(16, cursor.BytesRead);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation after a fragmented source read escapes with the original token and cursor retirement.</summary>
    /// <param name="seekable">Whether the adapter uses its range or snapshot preparation.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BoundedReadCancellationPreservesTokenAndOwner(bool seekable)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new BinkProbeTestStream([], 64, maximumRead: 3, seekable: seekable);
        cursor.AfterRead = read =>
        {
            if (read > 0)
            {
                cancellation.Cancel();
            }
        };
        using var source = new WavePassThroughTestSource("canceled", () => cursor);

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            VagDecoder.ProbeHeaderlessSource(source, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(3, cursor.BytesRead);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation during metadata reads remains an owned cancellation after the complete drain succeeded.</summary>
    [Fact]
    public void MetadataReadCancellationPreservesTokenAfterTheCompleteInputBoundary()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new BinkProbeTestStream([], 64, maximumRead: 3);
        cursor.AfterRead = _ =>
        {
            if (cursor.BytesRead > 64)
            {
                cancellation.Cancel();
            }
        };
        using var source = new WavePassThroughTestSource("metadata-canceled", () => cursor);

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            VagDecoder.ProbeHeaderlessSource(source, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(67, cursor.BytesRead);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.False(source.Disposed);
    }

    /// <summary>An already-canceled request never opens a source cursor.</summary>
    [Fact]
    public void PreCanceledAdmissionDoesNotOpenTheSource()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var source = new WavePassThroughTestSource("never-opened", () =>
            throw new InvalidOperationException("Cancellation must precede opening."));

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            VagDecoder.ProbeHeaderlessSource(source, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Oversized seekable inputs retain I/O rejection without broadening the original array-based gate.</summary>
    [Fact]
    public void ExtentBeyondRuntimeArrayAdmissionIsRejectedWithoutPayloadAllocation()
    {
        using var cursor = new BinkProbeTestStream([], (long)Array.MaxLength + 1);
        using var source = new WavePassThroughTestSource("too-large", () => cursor);

        Assert.Throws<IOException>(() =>
            VagDecoder.ProbeHeaderlessSource(source, TestContext.Current.CancellationToken));

        Assert.Equal(0, cursor.BytesRead);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.False(source.Disposed);
    }

    /// <summary>Successful metadata does not suppress an original cursor retirement failure.</summary>
    [Fact]
    public void RetirementFailureRetainsCompletedMetadataAndOriginalException()
    {
        var data = new byte[16];
        var expected = new IOException("Original cursor close fault after metadata.");
        using var cursor = new BinkProbeTestStream(data, data.Length) { CloseFailure = expected };
        using var source = new WavePassThroughTestSource("close-fault", () => cursor);

        var actual = Assert.Throws<IOException>(() =>
            VagDecoder.ProbeHeaderlessSource(source, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(VagDecoder.Probe(data),
            Assert.IsType<VagDecoder.VagProbeResult>(actual.Data["AudioSourceInput.OperationResult"]));
        Assert.Equal(1, cursor.DisposeCount);
        Assert.False(source.Disposed);
        Assert.Equal(0, source.Reads);
    }

    // Based on the existing VagDecoderTests and SpuStereoMusicStreamTests fixture layouts.
    // The byte probe is the compatibility oracle; source reads, error order and ownership are actual behavior.
    /// <summary>Provides the established raw, VAG, KVAG and stereo layouts, including malformed header cases.</summary>
    /// <returns>Small aligned test inputs in a fixed order, using the existing codec tests' fixture conventions.</returns>
    private static IEnumerable<byte[]> MetadataFixtures()
    {
        var raw = new byte[64];
        raw[1] = SpuAdpcm.FlagEnd;
        yield return raw;
        yield return VagFixture(32, 48);
        yield return VagFixture(48, 32);
        yield return VagFixture(0, 32);
        yield return KvagFixture();
        var badSize = KvagFixture();
        BinaryPrimitives.WriteUInt32LittleEndian(badSize.AsSpan(4), 17);
        yield return badSize;
        var badRate = KvagFixture();
        BinaryPrimitives.WriteInt32LittleEndian(badRate.AsSpan(8), 0);
        yield return badRate;
        var badChannels = KvagFixture();
        BinaryPrimitives.WriteUInt16LittleEndian(badChannels.AsSpan(12), 2);
        yield return badChannels;
        yield return StereoFixture();
    }

    /// <summary>Builds the existing 48-byte VAG header layout with an authored end-marked payload.</summary>
    /// <param name="declaredPayload">The signed payload size written to the original header field.</param>
    /// <param name="actualPayload">The actual bytes following the header, all fixtures at least one block long.</param>
    /// <returns>The unchanged test layout, including its original name and 22050 Hz sample rate.</returns>
    private static byte[] VagFixture(int declaredPayload, int actualPayload)
    {
        var data = new byte[48 + actualPayload];
        "VAGp"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(12), declaredPayload);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), 22050);
        "voice"u8.CopyTo(data.AsSpan(32));
        data[49] = SpuAdpcm.FlagEnd;
        return data;
    }

    /// <summary>Builds a 32-byte aligned KVAG carrier with 18 encoded bytes at 16000 Hz and two channels.</summary>
    /// <returns>The strict existing KVAG header and its exact declared payload extent.</returns>
    private static byte[] KvagFixture()
    {
        var data = new byte[32];
        "KVAG"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 18);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), 16000);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 1);
        return data;
    }

    /// <summary>Builds the existing stereo tests' two correlated amplitude-modulated left/right chunk pairs.</summary>
    /// <returns>Four complete chunks using the existing filter-zero, shift-three SPU block fixture.</returns>
    private static byte[] StereoFixture()
    {
        const int chunkSize = SpuStereoMusicStream.ChunkSize;
        var data = new byte[chunkSize * 4];
        for (var chunk = 0; chunk < 4; chunk++)
        {
            for (var block = 0; block < chunkSize / SpuAdpcm.BlockSize; block++)
            {
                var bytes = data.AsSpan(chunk * chunkSize + block * SpuAdpcm.BlockSize, SpuAdpcm.BlockSize);
                bytes[0] = 0x03;
                bytes[2..].Fill(block / 100 % 2 == 0 ? (byte)0x77 : (byte)0x11);
            }
        }

        return data;
    }
}
