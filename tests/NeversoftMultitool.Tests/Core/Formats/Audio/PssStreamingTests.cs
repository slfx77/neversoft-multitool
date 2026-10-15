// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks actual streamed PSS conversion against fixed PCM oracles and borrowed-input lifetime rules.</summary>
public sealed class PssStreamingTests
{
    private static readonly byte[] DeclaredBody = [10, 0, 20, 0, 30, 0, 40, 0];
    private static readonly short[] DeclaredSamples = [10, 20, 30, 40];

    /// <summary>Odd interleave preserves cross-chunk pairs even when a forward-only source returns single bytes.</summary>
    [Fact]
    public void OddInterleavePreservesExactPairOrderWithFragmentedReads()
    {
        using var directory = new AudioConversionTestDirectory();
        var ads = PssStreamingTestData.CreateAds(PssStreamingTestData.OddPcmBody, 2, 3);
        var bytes = PssStreamingTestData.Packetize(ads);
        using var input = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 1, seekable: false);
        var destination = Path.Combine(directory.Path, "odd.wav");

        var success = PssAudioExtractor.TryWriteWav(input, destination, out var error,
            TestContext.Current.CancellationToken);

        Assert.True(success, error);
        Assert.Equal(string.Empty, error);
        AssertWave(destination, 2, PssStreamingTestData.OddPcmSamples);
        Assert.False(input.Closed);
        Assert.InRange(input.MaximumRequested, 1, 64 * 1024);
    }

    /// <summary>A truncated odd-interleave frame keeps the original validation error and does not overwrite prior output.</summary>
    [Fact]
    public void IncompletePcmFramePreservesErrorAndPriorOutput()
    {
        using var directory = new AudioConversionTestDirectory();
        var body = PssStreamingTestData.OddPcmBody.AsSpan(0, 6).ToArray();
        var ads = PssStreamingTestData.CreateAds(body, 2, 3);
        var bytes = PssStreamingTestData.Packetize(ads);
        using var input = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 2, seekable: false);
        var destination = Path.Combine(directory.Path, "incomplete.wav");
        File.WriteAllBytes(destination, PssStreamingTestData.PriorOutput);

        var success = PssAudioExtractor.TryWriteWav(input, destination, out var error,
            TestContext.Current.CancellationToken);

        Assert.False(success);
        var legacyError = Assert.Throws<ArgumentException>(() => WavWriter.WritePcm16(
            Path.Combine(directory.Path, "legacy-incomplete.wav"), 48000, 2,
            PssStreamingTestData.OddPcmSamples[..3]));
        Assert.Equal(legacyError.Message, error);
        Assert.Equal(PssStreamingTestData.PriorOutput, File.ReadAllBytes(destination));
        Assert.False(input.Closed);
    }

    /// <summary>Five-byte interleave stitches ADPCM blocks, keeps channel history/end semantics and pads only the ended lane.</summary>
    [Fact]
    public void UnalignedAdpcmRetainsPredictorsEndFlagsAndLongestLanePadding()
    {
        using var directory = new AudioConversionTestDirectory();
        var body = PssStreamingTestData.CreateUnalignedAdpcmBody();
        var ads = PssStreamingTestData.CreateAds(body, 2, 5, codec: 0x10);
        var bytes = PssStreamingTestData.Packetize(ads, maximumPayload: 19);
        using var input = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3, seekable: false);
        var destination = Path.Combine(directory.Path, "unaligned.wav");

        var success = PssAudioExtractor.TryWriteWav(input, destination, out var error,
            TestContext.Current.CancellationToken);

        Assert.True(success, error);
        AssertWave(destination, 2, PssStreamingTestData.CreateUnalignedAdpcmSamples());
        Assert.False(input.Closed);
    }

    /// <summary>Header bytes may span packets while a second private audio stream never contributes to the selected first stream.</summary>
    [Fact]
    public void FragmentedHeaderIgnoresInterposedOtherAudioStream()
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = PssStreamingTestData.CreateFragmentedFirstStream();
        using var input = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 2, seekable: false);
        var destination = Path.Combine(directory.Path, "selected.wav");

        var success = PssAudioExtractor.TryWriteWav(input, destination, out var error,
            TestContext.Current.CancellationToken);

        Assert.True(success, error);
        AssertWave(destination, 2, PssStreamingTestData.OddPcmSamples);
        Assert.False(input.Closed);
    }

    /// <summary>The first private stream remains selected even when another stream supplies an ADS header sooner.</summary>
    [Fact]
    public void FirstPrivateChoicePrecedesFirstAdsHeader()
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = PssStreamingTestData.CreateFirstChoiceBeforeHeader();
        using var input = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3, seekable: false);
        var destination = Path.Combine(directory.Path, "first-choice.wav");

        var success = PssAudioExtractor.TryWriteWav(input, destination, out var error,
            TestContext.Current.CancellationToken);

        Assert.True(success, error);
        AssertWave(destination, 2, PssStreamingTestData.OddPcmSamples);
        Assert.False(input.Closed);
    }

    /// <summary>Declared shorter bodies exclude trailing bytes; declared longer bodies clamp to available complete samples.</summary>
    /// <param name="declaredLength">The independently authored ADS header extent.</param>
    /// <param name="sampleCount">The exact expected mono sample count.</param>
    [Theory]
    [InlineData(4, 2)]
    [InlineData(12, 4)]
    public void DeclaredBodyExtentPreservesAvailableBytePolicy(int declaredLength, int sampleCount)
    {
        using var directory = new AudioConversionTestDirectory();
        var ads = PssStreamingTestData.CreateAds(DeclaredBody, 1, 0, declaredLength: declaredLength);
        var bytes = PssStreamingTestData.Packetize(ads);
        using var input = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3, seekable: false);
        var destination = Path.Combine(directory.Path, "extent.wav");

        var success = PssAudioExtractor.TryWriteWav(input, destination, out var error,
            TestContext.Current.CancellationToken);

        Assert.True(success, error);
        AssertWave(destination, 1, DeclaredSamples.AsSpan(0, sampleCount).ToArray());
        Assert.False(input.Closed);
    }

    /// <summary>More than one cache/write window preserves every sample while input read requests remain bounded.</summary>
    [Fact]
    public void MultipleBodyWindowsPreserveSamplesWithBoundedReadRequests()
    {
        using var directory = new AudioConversionTestDirectory();
        var body = new byte[64 * 1024 + 2];
        for (var offset = 0; offset < body.Length; offset += 2)
        {
            body[offset] = 0x34;
            body[offset + 1] = 0x12;
        }
        var ads = PssStreamingTestData.CreateAds(body, 1, 0);
        var bytes = PssStreamingTestData.Packetize(ads, maximumPayload: 65000);
        using var input = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 257, seekable: false);
        var destination = Path.Combine(directory.Path, "windows.wav");

        var success = PssAudioExtractor.TryWriteWav(input, destination, out var error,
            TestContext.Current.CancellationToken);

        Assert.True(success, error);
        var expected = new short[body.Length / 2];
        Array.Fill(expected, (short)0x1234);
        AssertWave(destination, 1, expected);
        Assert.InRange(input.MaximumRequested, 1, 64 * 1024);
        Assert.False(input.Closed);
    }

    /// <summary>Cancellation during packet ingestion keeps the caller token and prior output without closing borrowed input.</summary>
    [Fact]
    public void PacketReadCancellationPreservesTokenAndPriorOutput()
    {
        using var directory = new AudioConversionTestDirectory();
        var ads = PssStreamingTestData.CreateAds(PssStreamingTestData.OddPcmBody, 2, 3);
        var bytes = PssStreamingTestData.Packetize(ads);
        using var input = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 2, seekable: false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        input.AfterRead = _ =>
        {
            if (input.BytesRead >= 12)
            {
                cancellation.Cancel();
            }
        };
        var destination = Path.Combine(directory.Path, "cancel.wav");
        File.WriteAllBytes(destination, PssStreamingTestData.PriorOutput);

        var error = Assert.Throws<OperationCanceledException>(() =>
            PssAudioExtractor.TryWriteWav(input, destination, out _, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.True(input.BytesRead >= 12);
        Assert.Equal(PssStreamingTestData.PriorOutput, File.ReadAllBytes(destination));
        Assert.False(input.Closed);
    }

    /// <summary>The actual bounded PCM reader observes cancellation after a fragmented cache read before publishing samples.</summary>
    [Fact]
    public void DecoderReadCancellationPreservesTokenWithoutClosingBorrowedStreams()
    {
        var ads = PssStreamingTestData.CreateAds(PssStreamingTestData.OddPcmBody, 2, 3);
        using var input = new BinkProbeTestStream(ads, ads.Length, maximumRead: 1);
        using var output = new MemoryStream();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        input.AfterRead = count =>
        {
            if (count > 0)
            {
                cancellation.Cancel();
            }
        };
        var reader = new PssAdsBodyReader(input, PssStreamingTestData.OddPcmBody.Length, 2, 3);

        var error = Assert.Throws<OperationCanceledException>(() => reader.WritePcm16(output, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.True(input.BytesRead > 0);
        Assert.Equal(0, output.Length);
        Assert.InRange(input.MaximumRequested, 1, 64 * 1024);
        Assert.False(input.Closed);
        Assert.True(output.CanWrite);
    }

    /// <summary>Closed-form preflight matches legacy pair enumeration over odd/even interleaves and all small body tails without reading input.</summary>
    [Fact]
    public void PcmCountMatchesIndependentLegacyPairEnumerationWithoutReadingBody()
    {
        using var input = new BinkProbeTestStream(Array.Empty<byte>(), 0x28 + 63);
        for (var channels = 1; channels <= 4; channels++)
        {
            for (var interleave = 1; interleave <= 7; interleave++)
            {
                for (var length = 1; length <= 63; length++)
                {
                    var reader = new PssAdsBodyReader(input, length, channels, interleave);
                    var expected = CountLegacyPairPositions(length, channels, interleave);

                    var actual = reader.CountPcmSamples(TestContext.Current.CancellationToken);

                    Assert.Equal((length, channels, interleave, expected), (length, channels, interleave, actual));
                }
            }
        }
        Assert.Equal(0, input.BytesRead);
        Assert.Equal(0, input.Position);
        Assert.False(input.Closed);
    }

    /// <summary>The source duration route uses bounded forward-only reads and retires only its owned cursor.</summary>
    [Fact]
    public void SourceProbePreservesExactDurationWithoutReadBytes()
    {
        var bytes = PssStreamingTestData.CreateFragmentedFirstStream();
        using var input = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 1, seekable: false);
        using var source = new WavePassThroughTestSource("original.pss", () => input);

        var duration = AudioDurationProbe.ProbePss(source, TestContext.Current.CancellationToken);

        Assert.Equal(2 / 48000.0, duration);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.InRange(input.MaximumRequested, 1, 64 * 1024);
        Assert.True(input.Closed);
        Assert.Equal(1, input.DisposeCount);
        Assert.False(source.Disposed);
    }

    /// <summary>A source read error stays primary while failed cursor close retains exact retryable ownership.</summary>
    /// <returns>Completion after the captured original cursor retires through its existing projected owner.</returns>
    [Fact]
    public async Task SourceProbePreservesReadFailureAndRetryableCursorClose()
    {
        var bytes = PssStreamingTestData.CreateFragmentedFirstStream();
        var readFailure = new IOException("Original PSS metadata read failed.");
        var closeFailure = new IOException("Original PSS metadata cursor close failed.");
        using var input = new AudioRetirementTestStream(bytes)
        {
            ReadFailure = readFailure,
            CloseFailure = closeFailure,
            CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("original.pss", () => input);

        var actual = Assert.Throws<IOException>(() =>
            AudioDurationProbe.ProbePss(source, TestContext.Current.CancellationToken));

        Assert.Same(readFailure, actual);
        Assert.Same(closeFailure, actual.Data["AudioSourceInput.InputCleanupFailure"]);
        Assert.Same(input, actual.Data["AudioSourceInput.InputRetirement"]);
        Assert.False(input.Closed);
        Assert.Equal(1, input.DisposeAttempts);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));
        await retirement.DisposeAsync();
        Assert.True(input.Closed);
        Assert.Equal(2, input.DisposeAttempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Source-probe cancellation retains the caller token and cleanly closes the admitted forward-only cursor.</summary>
    [Fact]
    public void SourceProbeCancellationPreservesTokenAndCallerOwnership()
    {
        var bytes = PssStreamingTestData.CreateFragmentedFirstStream();
        using var input = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 2, seekable: false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var source = new WavePassThroughTestSource("original.pss", () => input);
        input.AfterRead = _ =>
        {
            if (input.BytesRead >= 12)
            {
                cancellation.Cancel();
            }
        };

        var actual = Assert.Throws<OperationCanceledException>(() =>
            AudioDurationProbe.ProbePss(source, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.True(input.BytesRead >= 12);
        Assert.True(input.Closed);
        Assert.Equal(1, input.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Enumerates original sample positions instead of reproducing the optimized preflight formula.</summary>
    /// <param name="length">The available body bytes.</param>
    /// <param name="channels">The source lane count.</param>
    /// <param name="interleave">The original physical chunk size.</param>
    /// <returns>The number of global two-byte sample positions that existed in the legacy output order.</returns>
    private static long CountLegacyPairPositions(int length, int channels, int interleave)
    {
        if (channels == 1)
        {
            return length / sizeof(short);
        }
        long samples = 0;
        for (var frame = 0; frame < length; frame += channels * interleave)
        {
            for (var offset = 0; offset < interleave; offset += sizeof(short))
            {
                for (var channel = 0; channel < channels; channel++)
                {
                    if (frame + channel * interleave + offset + 1 < length)
                    {
                        samples++;
                    }
                }
            }
        }
        return samples;
    }

    /// <summary>Checks exact RIFF fields, payload extent and independently expected signed PCM16 samples.</summary>
    /// <param name="path">The actual conversion output.</param>
    /// <param name="channels">The expected channel count.</param>
    /// <param name="expected">The exact interleaved sample oracle.</param>
    private static void AssertWave(string path, int channels, short[] expected)
    {
        var wave = File.ReadAllBytes(path);
        Assert.Equal(44 + expected.Length * sizeof(short), wave.Length);
        Assert.True(wave.AsSpan(0, 4).SequenceEqual("RIFF"u8));
        Assert.True(wave.AsSpan(8, 4).SequenceEqual("WAVE"u8));
        Assert.Equal(wave.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(4, 4)));
        Assert.Equal((ushort)channels, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(22, 2)));
        Assert.Equal(48000, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24, 4)));
        Assert.Equal(expected.Length * sizeof(short), BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(40, 4)));
        var actual = new short[expected.Length];
        for (var index = 0; index < actual.Length; index++)
        {
            actual[index] = BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(44 + index * 2, 2));
        }
        Assert.Equal(expected, actual);
    }
}
