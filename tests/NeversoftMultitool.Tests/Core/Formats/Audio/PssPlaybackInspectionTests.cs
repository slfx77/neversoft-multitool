// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks truthful private-audio admission and conservative source timestamps independently of native playback.</summary>
/// <param name="paths">The existing assembly fixture locating optional private corpus inputs.</param>
public sealed class PssPlaybackInspectionTests(TestPaths paths)
{
    /// <summary>The available THAW PS2 fixture retains ADS metadata and its recognized FF/native-ID/00/00 packet timestamp candidate.</summary>
    [Fact]
    public void RepresentativeThawPssRetainsPrivateAudioWithoutInventingAudioOrigin()
    {
        var inputPath = string.Empty;
        if (paths.SampleBuildsDir is { } buildsRoot)
        {
            inputPath = Path.Combine(buildsRoot, "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)",
                "MOVIES", "ATVI.PSS");
        }
        Assert.SkipWhen(!File.Exists(inputPath), "Representative THAW PS2 PSS sample not found.");
        using var input = File.OpenRead(inputPath);

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PssPlaybackAudioState.SupportedAds, result.State);
        Assert.Equal((byte)0xA0, result.SelectedPrivateStreamId);
        Assert.Equal((byte)0xE0, result.FirstVideoStreamId);
        Assert.NotNull(result.Audio);
        Assert.Equal("ADS PCM16LE", result.Audio.CodecName);
        Assert.Equal(48000, result.Audio.SampleRate);
        Assert.Equal(2, result.Audio.Channels);
        Assert.Equal(512, result.Audio.Interleave);
        Assert.Equal(1U, result.OriginalAdsCodec);
        Assert.True(result.HasEnginePrivatePrefix);
        Assert.Equal(509440 / 48000d, result.Audio.DurationSeconds);
        Assert.Equal(3938L, result.FirstVideoPresentationTimestamp90Khz);
        // The recognized prefix admits the original packet PTS; sample-zero mapping remains a separate engine policy.
        Assert.Equal(3938L, result.FirstAdsPresentationTimestamp90Khz);
    }

    /// <summary>Valid video-only packets establish absence without requiring an ADS parse failure to mean silence.</summary>
    [Fact]
    public void CompleteVideoOnlyListingReportsAbsent()
    {
        using var input = new MemoryStream(PssPlaybackTestData.Pes(0xE0, [1], 3938));

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PssPlaybackAudioState.Absent, result.State);
        Assert.Null(result.Audio);
        Assert.Null(result.Diagnostic);
        Assert.False(result.HasOtherAudioLikePackets);
        Assert.Equal(3938L, result.FirstVideoPresentationTimestamp90Khz);
        Assert.Equal((byte)0xE0, result.FirstVideoStreamId);
        Assert.True(input.CanRead);
    }

    /// <summary>MPEG audio, unknown private packets, and program maps remain explicit other-audio possibilities.</summary>
    /// <param name="streamId">The independent audio-like or unclassified MPEG packet identity.</param>
    [Theory]
    [InlineData(0xC0)]
    [InlineData(0xBD)]
    [InlineData(0xBC)]
    [InlineData(0xBF)]
    public void NonAdsAudioLikePacketsNeverReportAbsent(byte streamId)
    {
        var bytes = PssPlaybackTestData.Join(PssPlaybackTestData.Pes(0xE0, [1], 3938),
            PssPlaybackTestData.Packet(streamId, "unknown audio"u8));
        using var input = new MemoryStream(bytes);

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PssPlaybackAudioState.OtherAudio, result.State);
        Assert.True(result.HasOtherAudioLikePackets);
        Assert.Null(result.Audio);
        Assert.Null(result.SelectedPrivateStreamId);
    }

    /// <summary>First-stream ADS selection retains additional native lanes and MPEG audio without confusing them with silence.</summary>
    [Fact]
    public void SupportedFirstAdsRetainsOtherTrackIdentities()
    {
        var ads = PssStreamingTestData.CreateAds([1, 0, 2, 0], 1, 0);
        var bytes = PssPlaybackTestData.Join(PssPlaybackTestData.Pes(0xE0, [1], 3938),
            PssPlaybackTestData.Private(ads, 3938, 0xA3),
            PssPlaybackTestData.Private(ads, 4000, 0xA4), PssPlaybackTestData.Packet(0xC0, [1]));
        using var input = new MemoryStream(bytes);

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PssPlaybackAudioState.SupportedAds, result.State);
        Assert.Equal((byte)0xA3, result.SelectedPrivateStreamId);
        Assert.True(result.HasAdditionalPrivateAudioStreams);
        Assert.True(result.HasOtherAudioLikePackets);
        Assert.NotNull(result.Audio);
        Assert.Equal("ADS PCM16LE", result.Audio.CodecName);
        Assert.Equal(2 / 48000d, result.Audio.DurationSeconds);
        Assert.Equal(3938L, result.FirstAdsPresentationTimestamp90Khz);
    }

    /// <summary>Valid unimplemented ADS codecs retain their identity and metadata as unsupported rather than absent.</summary>
    [Fact]
    public void UnknownAdsCodecHasExplicitUnsupportedResult()
    {
        var ads = PssStreamingTestData.CreateAds([1, 2, 3, 4], 1, 0, 0xDEADBEEF);
        using var input = new MemoryStream(PssPlaybackTestData.Private(ads, 3938));

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PssPlaybackAudioState.UnsupportedAds, result.State);
        Assert.NotNull(result.Audio);
        Assert.Equal("ADS 0xDEADBEEF", result.Audio.CodecName);
        Assert.Equal(48000, result.Audio.SampleRate);
        Assert.Null(result.Audio.DurationSeconds);
        Assert.Null(result.FirstAdsPresentationTimestamp90Khz);
        Assert.NotNull(result.Diagnostic);
        Assert.Contains("DEADBEEF", result.Diagnostic);
    }

    /// <summary>Missing selected headers, incomplete sample layouts, and non-container bytes are malformed rather than silent.</summary>
    /// <param name="variant">A selected private packet without ADS, incomplete PCM, or unrelated bytes.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void InvalidSelectedAudioAndNonContainerInputsAreMalformed(int variant)
    {
        var bytes = variant switch
        {
            0 => PssPlaybackTestData.Private("not ADS"u8, 3938),
            1 => PssPlaybackTestData.Private(PssStreamingTestData.CreateAds([1], 1, 0), 3938),
            _ => "unrelated bytes"u8.ToArray()
        };
        using var input = new MemoryStream(bytes);

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PssPlaybackAudioState.Malformed, result.State);
        Assert.False(string.IsNullOrWhiteSpace(result.Diagnostic));
    }

    /// <summary>A declared truncated packet or pack header invalidates even a previously complete ADS selection.</summary>
    /// <param name="packHeader">Whether the truncated tail is a pack header rather than a length-delimited PES packet.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TruncatedListingDoesNotAdmitPreviousAudio(bool packHeader)
    {
        var ads = PssStreamingTestData.CreateAds([1, 0], 1, 0);
        byte[] tail = packHeader ? [0, 0, 1, 0xBA, 1] : [0, 0, 1, 0xBD, 0, 10, 1];
        using var input = new MemoryStream(PssPlaybackTestData.Join(PssPlaybackTestData.Private(ads, 3938), tail));

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PssPlaybackAudioState.Malformed, result.State);
        Assert.Null(result.Audio);
    }

    /// <summary>The nonzero packet PTS candidate is retained exactly, including video PES headers with a DTS field.</summary>
    /// <param name="includeDts">Whether the first video packet has both PTS and DTS.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompleteFirstPacketPayloadRetainsNonzeroPts(bool includeDts)
    {
        var ads = PssStreamingTestData.CreateAds([1, 0, 2, 0, 3, 0, 4, 0], 2, 4);
        using var input = new MemoryStream(PssPlaybackTestData.Join(
            PssPlaybackTestData.Pes(0xE0, [1], 3938, includeDts), PssPlaybackTestData.Private(ads, 3938)));

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PssPlaybackAudioState.SupportedAds, result.State);
        Assert.Equal(3938L, result.FirstVideoPresentationTimestamp90Khz);
        Assert.Equal(3938L, result.FirstAdsPresentationTimestamp90Khz);
        Assert.Equal(2, result.Audio!.Channels);
    }

    /// <summary>Legacy raw private packets have supported audio but no invented zero presentation timestamp.</summary>
    [Fact]
    public void RawPrivateEnvelopeKeepsUnknownTiming()
    {
        var ads = PssStreamingTestData.CreateAds([1, 0], 1, 0);
        using var input = new MemoryStream(PssStreamingTestData.Packetize(ads));

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PssPlaybackAudioState.SupportedAds, result.State);
        Assert.Null(result.FirstVideoPresentationTimestamp90Khz);
        Assert.Null(result.FirstAdsPresentationTimestamp90Khz);
    }

    /// <summary>A later timestamp never replaces the missing clock of the first selected video packet.</summary>
    [Fact]
    public void LaterVideoTimestampDoesNotInventFirstVideoOrigin()
    {
        using var input = new MemoryStream(PssPlaybackTestData.Join(
            PssPlaybackTestData.Pes(0xE0, [1], null), PssPlaybackTestData.Pes(0xE0, [2], 3938)));

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PssPlaybackAudioState.Absent, result.State);
        Assert.Null(result.FirstVideoPresentationTimestamp90Khz);
    }

    /// <summary>ADPCM packet timestamp admission requires a complete first block in every virtual channel, including short interleave blocks.</summary>
    /// <param name="completeFirstPacket">Whether every channel's first block fits in the header-bearing packet.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AdpcmPacketTimestampRequiresAllFirstChannelBlocks(bool completeFirstPacket)
    {
        var ads = PssStreamingTestData.CreateAds(PssStreamingTestData.CreateUnalignedAdpcmBody(), 2, 5, 0x10);
        var bytes = completeFirstPacket ? PssPlaybackTestData.Private(ads, 3938)
            : PssPlaybackTestData.Join(PssPlaybackTestData.Private(ads.AsSpan(0, 56), 3938),
                PssPlaybackTestData.Private(ads.AsSpan(56), 7777));
        using var input = new MemoryStream(bytes);

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PssPlaybackAudioState.SupportedAds, result.State);
        Assert.Equal("ADS PSX-ADPCM", result.Audio!.CodecName);
        Assert.Equal(completeFirstPacket ? 3938L : (long?)null, result.FirstAdsPresentationTimestamp90Khz);
    }

    /// <summary>Header fragments, header-only packets, late header discovery, and incomplete channel frames do not admit a packet timestamp candidate.</summary>
    /// <param name="variant">The independently authored packet-boundary ambiguity.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void AmbiguousFirstFrameBoundariesKeepUnknownAdsTiming(int variant)
    {
        var ads = PssStreamingTestData.CreateAds([1, 0, 2, 0, 3, 0, 4, 0], 2, 4);
        var split = variant switch { 0 => 7, 1 => 40, _ => 42 };
        var bytes = variant switch
        {
            2 => PssPlaybackTestData.Join(PssPlaybackTestData.Private("before header"u8, 3938),
                PssPlaybackTestData.Private(ads, 7777)),
            3 => PssPlaybackTestData.Private(PssPlaybackTestData.Join("skip"u8.ToArray(), ads), 3938),
            _ => PssPlaybackTestData.Join(PssPlaybackTestData.Private(ads.AsSpan(0, split), 3938),
                PssPlaybackTestData.Private(ads.AsSpan(split), 7777))
        };
        using var input = new MemoryStream(bytes);

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PssPlaybackAudioState.SupportedAds, result.State);
        Assert.Null(result.FirstAdsPresentationTimestamp90Khz);
    }

    /// <summary>Bad PTS marker bits and invalid PES header extents cannot qualify a source clock.</summary>
    /// <param name="variant">A bad marker, invalid optional extent, or reserved PTS/DTS flags.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void MalformedTimestampHeadersHaveExplicitFailure(int variant)
    {
        var ads = PssStreamingTestData.CreateAds([1, 0], 1, 0);
        var bytes = PssPlaybackTestData.Private(ads, 3938);
        if (variant == 0)
        {
            bytes[11] &= 0xFE;
        }
        else if (variant == 1)
        {
            bytes[8] = byte.MaxValue;
        }
        else
        {
            bytes[7] = 0x40;
        }
        using var input = new MemoryStream(bytes);

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PssPlaybackAudioState.Malformed, result.State);
        Assert.Null(result.FirstAdsPresentationTimestamp90Khz);
    }

    /// <summary>Raw 33-bit values near wrapping remain source values rather than an invented common clock epoch.</summary>
    [Fact]
    public void TimestampWrapIsNotSilentlyUnwrapped()
    {
        var ads = PssStreamingTestData.CreateAds([1, 0], 1, 0);
        using var input = new MemoryStream(PssPlaybackTestData.Join(
            PssPlaybackTestData.Pes(0xE0, [1], (1L << 33) - 5), PssPlaybackTestData.Private(ads, 3)));

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal((1L << 33) - 5, result.FirstVideoPresentationTimestamp90Khz);
        Assert.Equal(3L, result.FirstAdsPresentationTimestamp90Khz);
    }

    /// <summary>Unbounded video packets remain unqualified rather than establishing a complete audio-absence inventory.</summary>
    [Fact]
    public void ZeroLengthVideoPacketDoesNotProveSilence()
    {
        using var input = new MemoryStream(PssPlaybackTestData.Packet(0xE0, []));

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PssPlaybackAudioState.OtherAudio, result.State);
        Assert.Contains("Zero-length", result.Diagnostic!);
        Assert.Null(result.FirstVideoPresentationTimestamp90Khz);
    }

    /// <summary>Engine-prefix admission requires every selected packet and the first header boundary to match without guessing skipped bytes.</summary>
    /// <param name="variant">All-engine framing, a legacy continuation, a preceding selected fragment, or leading bytes before SShd.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void EnginePrefixRequiresConsistentSelectedFraming(int variant)
    {
        var ads = PssStreamingTestData.CreateAds([1, 0, 2, 0], 1, 0);
        var bytes = variant switch
        {
            0 => PssPlaybackTestData.Join(PssPlaybackTestData.EnginePrivate(ads.AsSpan(0, 42), 3938),
                PssPlaybackTestData.EnginePrivate(ads.AsSpan(42), null)),
            1 => PssPlaybackTestData.Join(PssPlaybackTestData.EnginePrivate(ads.AsSpan(0, 42), 3938),
                PssPlaybackTestData.Private(ads.AsSpan(42), null)),
            2 => PssPlaybackTestData.Join(PssPlaybackTestData.EnginePrivate("preamble"u8, 3938),
                PssPlaybackTestData.EnginePrivate(ads, 7777)),
            _ => PssPlaybackTestData.EnginePrivate(PssPlaybackTestData.Join([0], ads), 3938)
        };
        using var input = new MemoryStream(bytes);

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PssPlaybackAudioState.SupportedAds, result.State);
        Assert.Equal(variant == 0, result.HasEnginePrivatePrefix);
        Assert.Equal(1U, result.OriginalAdsCodec);
    }

    /// <summary>Repeated packets retain one video identity, while a distinct native video ID remains explicit for profile admission.</summary>
    /// <param name="differentVideo">Whether the second packet belongs to another native video stream.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AdditionalVideoIdentityRemainsExplicit(bool differentVideo)
    {
        var bytes = PssPlaybackTestData.Join(PssPlaybackTestData.Pes(0xE0, [1], 3938),
            PssPlaybackTestData.Pes(differentVideo ? (byte)0xE1 : (byte)0xE0, [2], 5000));
        using var input = new MemoryStream(bytes);

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal((byte)0xE0, result.FirstVideoStreamId);
        Assert.Equal(differentVideo, result.HasAdditionalVideoStreams);
        Assert.Equal(3938L, result.FirstVideoPresentationTimestamp90Khz);
    }

    /// <summary>Short forward-only reads remain bounded, and the inspection does not close the original cursor.</summary>
    [Fact]
    public void FragmentedForwardOnlyReadsRetainBorrowedInput()
    {
        var ads = PssStreamingTestData.CreateAds(new byte[70000], 1, 0);
        var bytes = PssStreamingTestData.Packetize(ads, 65000);
        using var input = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 997, seekable: false);

        var result = PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PssPlaybackAudioState.SupportedAds, result.State);
        Assert.Equal(bytes.Length, input.BytesRead);
        Assert.InRange(input.MaximumRequested, 1, ushort.MaxValue);
        Assert.False(input.Closed);
    }

    /// <summary>Original operational read failures are preserved instead of becoming malformed or silent-audio results.</summary>
    /// <param name="variant">The exact injected I/O, invalid-operation, disposed-input, or permission failure.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void InputOperationalFailurePropagatesUnchanged(int variant)
    {
        Exception expected = variant switch
        {
            0 => new IOException("Original packet read failed."),
            1 => new InvalidOperationException("Original packet reader is unavailable."),
            2 => new ObjectDisposedException("Original packet reader"),
            _ => new UnauthorizedAccessException("Original packet reader permission failed.")
        };
        using var input = new BinkProbeTestStream([], 0) { ReadFailure = expected, FailAfterBytes = 0 };

        var actual = Assert.ThrowsAny<Exception>(() =>
            PssAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.False(input.Closed);
    }

    /// <summary>Cancellation during a packet read propagates the original token while leaving the borrowed cursor open.</summary>
    [Fact]
    public void CancellationDoesNotBecomeSilenceOrCloseInput()
    {
        var ads = PssStreamingTestData.CreateAds([1, 0], 1, 0);
        var bytes = PssPlaybackTestData.Private(ads, 3938);
        using var cancellation = new CancellationTokenSource();
        using var input = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 1, seekable: false);
        input.AfterRead = _ => cancellation.Cancel();

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            PssAudioExtractor.InspectForPlayback(input, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.False(input.Closed);
    }
}
