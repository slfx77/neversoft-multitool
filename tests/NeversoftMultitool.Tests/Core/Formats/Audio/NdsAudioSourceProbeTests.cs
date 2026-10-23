// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks NDS header metadata, bounded source access and ownership without decoding audio.</summary>
public sealed class NdsAudioSourceProbeTests
{
    /// <summary>Each codec retains independently known metadata over short, positioned and forward-only cursors.</summary>
    /// <param name="format">The content signature, independent of the source's extension.</param>
    /// <param name="codec">The Nitro wave encoding; HWAS uses its own fixed codec.</param>
    /// <param name="channels">The authored mono or stereo channel count.</param>
    /// <param name="frames">The independently calculated frame count.</param>
    /// <param name="sampleRate">The original authored sample rate.</param>
    [Theory]
    [InlineData("SWAV", 0, 1, 8192, 22050)]
    [InlineData("SWAV", 1, 1, 4096, 22050)]
    [InlineData("SWAV", 2, 1, 16376, 22050)]
    [InlineData("STRM", 0, 1, 8192, 22050)]
    [InlineData("STRM", 1, 2, 4096, 22050)]
    [InlineData("STRM", 2, 2, 16368, 22050)]
    [InlineData("HWAS", 2, 1, 1026, 22019)]
    [InlineData("HWAS", 2, 2, 513, 22019)]
    public void HeaderMetadataMatchesBytesAcrossCursorShapes(string format, int codec, int channels,
        int frames, int sampleRate)
    {
        var bytes = BuildFixture(format, codec, channels);
        var unchanged = bytes.ToArray();
        var expected = new NdsAudioProbeResult(sampleRate, channels, (double)frames / sampleRate, format);
        Assert.Equal(expected, NdsAudioDecoder.Probe(bytes));

        for (var shape = 0; shape < 3; shape++)
        {
            var initialPosition = shape == 1 ? 17 : 0;
            var encoded = new byte[initialPosition + bytes.Length];
            bytes.CopyTo(encoded, initialPosition);
            var payloadOffset = format switch { "SWAV" => 4116, "STRM" => 4096, _ => 512 };
            using var cursor = new LatePlatformAudioTestStream(encoded, seekable: shape != 2,
                allowRead: shape == 2 ? null : (position, count) => position + count <= initialPosition + payloadOffset,
                initialPosition: initialPosition);
            using var source = new WavePassThroughTestSource("renamed.dat", () => cursor);

            var actual = NdsAudioDecoder.ProbeSource(source, TestContext.Current.CancellationToken);

            Assert.Equal(expected, actual);
            Assert.Equal(1, source.Opens);
            Assert.Equal(0, source.Reads);
            Assert.True(cursor.Closed);
            Assert.Equal(1, cursor.DisposeAttempts);
            Assert.False(source.Disposed);
            Assert.Equal(unchanged, bytes);
            Assert.Equal(0, cursor.MetadataReads);
            if (shape == 2)
            {
                Assert.Equal((long)bytes.Length, cursor.BytesRead);
                Assert.InRange(cursor.MaximumRequestedBytes, 1, 65536);
            }
            else
            {
                Assert.InRange(cursor.BytesRead, 512L, 580L);
                Assert.InRange(cursor.MaximumRequestedBytes, 1, 512);
            }
        }
    }

    /// <summary>Container validation failures remain null instead of becoming decoder or source failures.</summary>
    /// <param name="format">The recognized container whose header is corrupted.</param>
    /// <param name="fault">The original field validation or signed conversion that must fail.</param>
    [Theory]
    [InlineData("SWAV", "rate")]
    [InlineData("SWAV", "extent")]
    [InlineData("STRM", "rate")]
    [InlineData("STRM", "overflow")]
    [InlineData("HWAS", "rate")]
    [InlineData("HWAS", "extent")]
    public void MalformedMetadataMatchesByteProbeNull(string format, string fault)
    {
        var bytes = BuildFixture(format, 0, 1);
        if (fault == "rate")
        {
            var offset = format switch { "SWAV" => 4106, "STRM" => 28, _ => 8 };
            bytes.AsSpan(offset, format == "HWAS" ? 4 : 2).Clear();
        }
        else if (fault == "overflow")
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(36), uint.MaxValue);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(44), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(60), uint.MaxValue);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(format == "SWAV" ? 4100 : 20), uint.MaxValue);
        }
        Assert.Null(NdsAudioDecoder.Probe(bytes));
        using var cursor = new LatePlatformAudioTestStream(bytes);
        using var source = new WavePassThroughTestSource("malformed." + format.ToLowerInvariant(), () => cursor);

        Assert.Null(NdsAudioDecoder.ProbeSource(source, TestContext.Current.CancellationToken));

        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Incomplete signature prefixes retain the byte probe's foreign-content result.</summary>
    /// <param name="format">The signature whose minimum recognition extent is not present.</param>
    /// <param name="length">The exact incomplete input extent.</param>
    [Theory]
    [InlineData("SWAV", 23)]
    [InlineData("STRM", 63)]
    [InlineData("HWAS", 511)]
    public void ShortRecognitionPrefixMatchesByteProbe(string format, int length)
    {
        var bytes = BuildFixture(format, 0, 1)[..length];
        using var cursor = new LatePlatformAudioTestStream(bytes, seekable: false);
        using var source = new WavePassThroughTestSource("short.dat", () => cursor);

        Assert.Null(NdsAudioDecoder.Probe(bytes));
        Assert.Null(NdsAudioDecoder.ProbeSource(source, TestContext.Current.CancellationToken));
        Assert.True(cursor.Closed);
        Assert.Equal((long)length, cursor.BytesRead);
        Assert.Equal(0, cursor.MetadataReads);
    }

    /// <summary>Metadata keeps zero-frame headers, including STRM's decode-only invalid later block start.</summary>
    /// <param name="format">The original container with no declared samples.</param>
    [Theory]
    [InlineData("SWAV")]
    [InlineData("STRM")]
    [InlineData("HWAS")]
    public void ZeroFrameMetadataDoesNotRunDecodeOnlyValidation(string format)
    {
        var bytes = BuildFixture(format, 0, 1);
        switch (format)
        {
            case "SWAV":
                Array.Resize(ref bytes, 4116);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4100), 20);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4112), 0);
                break;
            case "STRM":
                Array.Resize(ref bytes, 65);
                bytes[26] = 2;
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(36), 0);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), 64);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(44), 2);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(48), 1);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(52), 0);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(56), 0);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(60), 0);
                break;
            default:
                Array.Resize(ref bytes, 512);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20), 0);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), 0);
                break;
        }
        var expected = NdsAudioDecoder.Probe(bytes);
        Assert.NotNull(expected);
        Assert.Equal(0, expected.DurationSeconds);
        using var cursor = new LatePlatformAudioTestStream(bytes);
        using var source = new WavePassThroughTestSource("empty.dat", () => cursor);

        Assert.Equal(expected, NdsAudioDecoder.ProbeSource(source, TestContext.Current.CancellationToken));
        Assert.True(cursor.Closed);
    }

    /// <summary>Header metadata does not acquire the conversion route's interleaved PCM allocation limit.</summary>
    [Fact]
    public void LargeDeclaredFrameCountRetainsByteMetadataWithoutPcmLimit()
    {
        var bytes = BuildStrm(2, 2);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(36), 1200000000);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(44), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(60), 1200000000);
        using var cursor = new LatePlatformAudioTestStream(bytes);
        using var source = new WavePassThroughTestSource("large.strm", () => cursor);

        var actual = NdsAudioDecoder.ProbeSource(source, TestContext.Current.CancellationToken);

        Assert.Equal(new NdsAudioProbeResult(22050, 2, 1200000000d / 22050, "STRM"), actual);
        Assert.Equal(NdsAudioDecoder.Probe(bytes), actual);
        Assert.InRange(cursor.BytesRead, 512L, 580L);
    }

    /// <summary>A sparse HWAS extent preserves the byte probe's signed sample-count arithmetic without allocating its payload.</summary>
    [Fact]
    public void LargeHwasMetadataKeepsOriginalSignedSampleCount()
    {
        var header = BuildHwas(2)[..512];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), 1200000000);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), 1200000000);
        using var cursor = new LatePlatformAudioTestStream(header) { DeclaredLength = 1200000512L };
        using var source = new WavePassThroughTestSource("sparse.hwas", () => cursor);

        var actual = NdsAudioDecoder.ProbeSource(source, TestContext.Current.CancellationToken);

        Assert.Equal(new NdsAudioProbeResult(22019, 2, -1894967296d / 2 / 22019, "HWAS"), actual);
        Assert.Equal(512L, cursor.BytesRead);
        Assert.True(cursor.Closed);
    }

    /// <summary>The actual duration facade projects the same original metadata without requesting source bytes.</summary>
    /// <param name="format">The NDS family selected by the duration caller.</param>
    [Theory]
    [InlineData("SWAV")]
    [InlineData("STRM")]
    [InlineData("HWAS")]
    public void DurationFacadeProjectsSourceMetadata(string format)
    {
        var bytes = BuildFixture(format, 2, 1);
        var expected = NdsAudioDecoder.Probe(bytes);
        Assert.NotNull(expected);
        using var cursor = new LatePlatformAudioTestStream(bytes, seekable: false);
        using var source = new WavePassThroughTestSource("duration.dat", () => cursor);

        var actual = AudioDurationProbe.ProbeNds(source, TestContext.Current.CancellationToken);

        Assert.Equal((double?)expected.DurationSeconds, actual);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Original read failures retain identity even when their type is normally normalized for malformed headers.</summary>
    /// <param name="invalidData">Whether the original access failure has the malformed-container exception type.</param>
    /// <param name="seekable">Whether failure occurs through the borrowed range or snapshot preparation.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void OriginalSourceFailureIsNotNormalized(bool invalidData, bool seekable)
    {
        Exception failure = invalidData ? new InvalidDataException("Original NDS source failed.")
            : new IOException("Original NDS source failed.");
        using var cursor = new LatePlatformAudioTestStream(BuildSwav(2), seekable) { ReadFailure = failure };
        using var source = new WavePassThroughTestSource("failed.swav", () => cursor);

        var actual = Record.Exception(() => NdsAudioDecoder.ProbeSource(source, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation retains the exact token before opening or during a fragmented header read.</summary>
    /// <param name="beforeOpen">Whether cancellation precedes source admission.</param>
    /// <param name="seekable">Whether an admitted cursor uses a borrowed range or the existing forward snapshot.</param>
    /// <returns>Completion after the cancellation callback and owned cursor checks.</returns>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CancellationKeepsTokenAndCursorOwnership(bool beforeOpen, bool seekable)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task cancellationTask = Task.CompletedTask;
        using var cursor = new LatePlatformAudioTestStream(BuildSwav(0), seekable)
        {
            AfterRead = () => cancellationTask = cancellation.CancelAsync()
        };
        using var source = new WavePassThroughTestSource("canceled.swav", () => cursor);
        if (beforeOpen)
        {
            await cancellation.CancelAsync();
        }

        var actual = Assert.Throws<OperationCanceledException>(() =>
            NdsAudioDecoder.ProbeSource(source, cancellation.Token));
        await cancellationTask;

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(beforeOpen ? 0 : 1, source.Opens);
        Assert.Equal(!beforeOpen, cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Failed cursor retirement retains completed metadata and one explicit retry owner.</summary>
    /// <returns>Completion after successful retry of the original failed cursor.</returns>
    [Fact]
    public async Task CloseFailureRetainsMetadataAndRetryableCursor()
    {
        var bytes = BuildHwas(2);
        var failure = new IOException("NDS metadata cursor is still held.");
        using var cursor = new AudioRetirementTestStream(bytes) { CloseFailure = failure, CloseFailuresRemaining = 1 };
        using var source = new WavePassThroughTestSource("owned.hwas", () => cursor);

        var actual = Assert.Throws<IOException>(() =>
            NdsAudioDecoder.ProbeSource(source, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Equal(NdsAudioDecoder.Probe(bytes), actual.Data["AudioSourceInput.OperationResult"]);
        Assert.False(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.False(source.Disposed);
    }

    /// <summary>A lying seekable extent preserves an actual truncated read failure instead of inventing metadata.</summary>
    [Fact]
    public void TruncatedReadableExtentStillThrowsAndClosesCursor()
    {
        var bytes = BuildHwas(1)[..511];
        using var cursor = new LatePlatformAudioTestStream(bytes) { DeclaredLength = 512 };
        using var source = new WavePassThroughTestSource("truncated.hwas", () => cursor);

        Assert.Throws<EndOfStreamException>(() =>
            NdsAudioDecoder.ProbeSource(source, TestContext.Current.CancellationToken));

        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Builds the selected small synthetic container using independent authored header fields.</summary>
    internal static byte[] BuildFixture(string format, int codec, int channels) => format switch
    {
        "SWAV" => BuildSwav(codec),
        "STRM" => BuildStrm(codec, channels),
        _ => BuildHwas(channels)
    };

    /// <summary>Builds a word-aligned mono wave with a large header gap and an 8192-byte encoded payload.</summary>
    private static byte[] BuildSwav(int codec)
    {
        var bytes = new byte[4116 + 8192];
        "SWAV"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), 4096);
        "DATA"u8.CopyTo(bytes.AsSpan(4096));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4100), 8212);
        bytes[4104] = (byte)codec;
        bytes[4105] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4106), 22050);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4112), 2048);
        return bytes;
    }

    /// <summary>Builds two channel-interleaved blocks with independently calculated PCM or ADPCM sample geometry.</summary>
    private static byte[] BuildStrm(int codec, int channels)
    {
        var framesPerBlock = codec switch { 0 => 4096u, 1 => 2048u, _ => 8184u };
        var bytes = new byte[4096 + 8192 * channels];
        "STRM"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), 16);
        "HEAD"u8.CopyTo(bytes.AsSpan(16));
        bytes[24] = (byte)codec;
        bytes[25] = 1;
        bytes[26] = (byte)channels;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(28), 22050);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(36), framesPerBlock * 2);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), 4096);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(44), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(48), 4096);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(52), framesPerBlock);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(56), 4096);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(60), framesPerBlock);
        return bytes;
    }

    /// <summary>Builds 513 audio-bearing ADPCM bytes with retained stored padding and the original nonstandard sample rate.</summary>
    private static byte[] BuildHwas(int channels)
    {
        var bytes = new byte[512 + 8192];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0x68776173);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 64);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 22019);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), channels);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20), 8192);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), 513);
        return bytes;
    }
}
