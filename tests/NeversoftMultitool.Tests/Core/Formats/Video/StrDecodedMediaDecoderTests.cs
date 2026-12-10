using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks actual STR media output and coordinated cursor behavior through the portable decoder contract.</summary>
public sealed class StrDecodedMediaDecoderTests
{
    /// <summary>Native playback admission discovers XA format without decoding or buffering audio payloads.</summary>
    [Fact]
    public async Task AdmissionReadsOnlyHeadersBeforeFirstAudioRequest()
    {
        var token = TestContext.Current.CancellationToken;
        using var input = new StrObservedStream(StrDecodedMediaTestFixture.Video())
        {
            HeadersOnly = true,
            MaximumRead = 7
        };
        await using var decoder = new StrDecodedMediaDecoder(input, leaveOpen: true, cancellationToken: token);
        var audio = Assert.Single(decoder.Description.Tracks, track => track.Kind == DecodedMediaKind.Audio);
        Assert.Equal(new DecodedAudioFormat(37800, 2), audio.Audio);
        Assert.InRange(input.MaximumRequest, 1, 40);
        Assert.False(input.WasDisposed);

        input.HeadersOnly = false;
        var samples = new float[6];
        var read = await decoder.ReadAudioAsync(samples, token);
        Assert.Equal(0L, read.StartFrame);
        Assert.Equal(3, read.FrameCount);
        StrDecodedMediaTestFixture.AssertStereo(samples, 0.125f, 0.25f);
    }

    /// <summary>Interrupted XA decoding faults both coordinated tracks until a seek restores their shared origin.</summary>
    [Fact]
    public async Task InterruptedAudioRequiresCoordinatedSeekBeforeEitherTrackResumes()
    {
        var token = TestContext.Current.CancellationToken;
        using var input = new StrObservedStream(StrDecodedMediaTestFixture.Video()) { MaximumRead = 7 };
        await using var decoder = new StrDecodedMediaDecoder(input, leaveOpen: true, cancellationToken: token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        input.AfterRead = () =>
        {
            if (input.Position > 2336 + 40)
            {
                cancellation.Cancel();
            }
        };

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await decoder.ReadAudioAsync(new float[2], cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        input.AfterRead = null;
        var afterCancellation = input.BytesRead;
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await decoder.ReadAudioAsync(new float[2], token));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await decoder.ReadVideoAsync(token));
        Assert.Equal(afterCancellation, input.BytesRead);
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, decoder.Selection), token);
        var samples = new float[6];
        var audio = await decoder.ReadAudioAsync(samples, token);
        Assert.Equal(0L, audio.StartFrame);
        StrDecodedMediaTestFixture.AssertStereo(samples, 0.125f, 0.25f);
        var video = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
        Assert.Equal(TimeSpan.Zero, video.Timestamp);
        StrDecodedMediaTestFixture.AssertColor(video.Image, 128);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Full playback accepts an addressable wide frame that exceeds the separate poster profile.</summary>
    [Fact]
    public async Task ValidWideFrameDecodesBeyondPosterDimensionLimit()
    {
        const ushort width = 2064;
        const ushort height = 16;
        var sector = StrStreamTestFixture.Video(0, width: width, height: height);
        sector.AsSpan(40, 2016).Clear();
        StrPosterFixture.Frame(width: width, height: height).CopyTo(sector.AsSpan(40, 2016));
        var token = TestContext.Current.CancellationToken;
        using var input = new MemoryStream(sector, writable: false);
        await using var decoder = new StrDecodedMediaDecoder(input, cancellationToken: token);

        var frame = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));

        Assert.Equal(width, frame.Image.Width);
        Assert.Equal(height, frame.Image.Height);
        var pixels = frame.Image.Pixels.Span;
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            Assert.Equal((byte)128, pixels[offset]);
            Assert.Equal((byte)128, pixels[offset + 1]);
            Assert.Equal((byte)128, pixels[offset + 2]);
            Assert.Equal((byte)255, pixels[offset + 3]);
        }
    }

    /// <summary>A shared copied sample survives later reads and seeks and keeps the actual STR input alive during retirement.</summary>
    [Fact]
    public async Task SharedSessionRetainsCopiedPixelsAndDrainsInputAfterLastSample()
    {
        var token = TestContext.Current.CancellationToken;
        using var input = new StrObservedStream(StrDecodedMediaTestFixture.Video(audio: false));
        var decoder = new StrDecodedMediaDecoder(input, cancellationToken: token);
        var session = new DecodedMediaSession(decoder);
        var held = Assert.IsType<DecodedVideoSample>(await session.ReadVideoAsync(token));
        try
        {
            await using (var second = Assert.IsType<DecodedVideoSample>(await session.ReadVideoAsync(token)))
            {
                StrDecodedMediaTestFixture.AssertColor(second.Image, 160);
                StrDecodedMediaTestFixture.AssertColor(held.Image, 128);
            }

            await session.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, session.Selection), token);
            StrDecodedMediaTestFixture.AssertColor(held.Image, 128);
            var retirement = session.DisposeAsync().AsTask();
            Assert.False(retirement.IsCompleted);
            Assert.False(input.WasDisposed);
            await held.DisposeAsync();
            await retirement.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.True(input.WasDisposed);
        }
        finally
        {
            await held.DisposeAsync();
            await session.DisposeAsync();
        }
    }

    /// <summary>Raw and RIFF containers retain authored color, frame timing, EOF and legacy opaque-black recovery.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FramesPreservePixelsTimingAndCorruptionPolicy(bool riff)
    {
        var token = TestContext.Current.CancellationToken;
        using var input = new StrObservedStream(StrDecodedMediaTestFixture.Video(3, audio: false,
            riff: riff, corruptOrdinal: 2)) { MaximumRead = 7 };
        await using var decoder = new StrDecodedMediaDecoder(input, leaveOpen: true, cancellationToken: token);
        var video = Assert.Single(decoder.Description.Tracks);
        Assert.Equal("video:0", video.Id);
        Assert.Equal("psx-mdec", video.Codec);
        Assert.True(video.IsSupported);
        Assert.Equal(DecodedMediaSeekKind.Replay, decoder.Description.SeekKind);
        Assert.Equal(new DecodedMediaTrackSelection("video:0", null), decoder.Selection);
        Assert.Equal(TimeSpan.FromSeconds(3d / 15), decoder.Description.Duration);

        var first = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
        StrDecodedMediaTestFixture.AssertColor(first.Image, 128);
        Assert.Equal(TimeSpan.Zero, first.Timestamp);
        var second = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
        StrDecodedMediaTestFixture.AssertColor(second.Image, 160);
        Assert.Equal(TimeSpan.FromSeconds(1d / 15), second.Timestamp);
        var corrupt = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
        StrDecodedMediaTestFixture.AssertColor(corrupt.Image, 0);
        Assert.Equal(TimeSpan.FromSeconds(2d / 15), corrupt.Timestamp);
        Assert.True(first.Duration > TimeSpan.Zero);
        Assert.True(second.Duration > TimeSpan.Zero);
        Assert.Null(await decoder.ReadVideoAsync(token));
        var audio = await decoder.ReadAudioAsync(new float[4], token);
        Assert.Equal(0, audio.FrameCount);
    }

    /// <summary>Caller buffer sizes do not restart or duplicate stereo XA samples at sector boundaries.</summary>
    [Fact]
    public async Task AudioReadsActualStereoSamplesAcrossPartialBuffersAndEof()
    {
        var token = TestContext.Current.CancellationToken;
        using var input = new MemoryStream(StrDecodedMediaTestFixture.Video());
        await using var decoder = new StrDecodedMediaDecoder(input, cancellationToken: token);
        var audio = Assert.Single(decoder.Description.Tracks, track => track.Kind == DecodedMediaKind.Audio);
        Assert.Equal("audio:0", audio.Id);
        Assert.Equal("psx-xa", audio.Codec);
        Assert.True(audio.IsSupported);
        var format = Assert.IsType<DecodedAudioFormat>(audio.Audio);
        Assert.Equal(37800, format.SampleRate);
        Assert.Equal(2, format.Channels);

        var firstSamples = new float[6];
        var first = await decoder.ReadAudioAsync(firstSamples, token);
        Assert.Equal(0, first.StartFrame);
        Assert.Equal(3, first.FrameCount);
        Assert.Equal(TimeSpan.Zero, first.Timestamp);
        StrDecodedMediaTestFixture.AssertStereo(firstSamples, 0.125f, 0.25f);

        var remainingFirstSector = new float[(StrDecodedMediaTestFixture.AudioFramesPerSector - 3) * 2];
        var remainder = await decoder.ReadAudioAsync(remainingFirstSector, token);
        Assert.Equal(3, remainder.StartFrame);
        Assert.Equal(2013, remainder.FrameCount);
        StrDecodedMediaTestFixture.AssertStereo(remainingFirstSector, 0.125f, 0.25f);

        var secondSamples = new float[10];
        var second = await decoder.ReadAudioAsync(secondSamples, token);
        Assert.Equal(2016, second.StartFrame);
        Assert.Equal(5, second.FrameCount);
        Assert.Equal(TimeSpan.FromSeconds(2016d / 37800), second.Timestamp);
        StrDecodedMediaTestFixture.AssertStereo(secondSamples, 0.25f, 0.375f);

        var tail = new float[4 * StrDecodedMediaTestFixture.AudioFramesPerSector * 2];
        var last = await decoder.ReadAudioAsync(tail, token);
        Assert.Equal(2021, last.StartFrame);
        Assert.Equal(8064 - 2021, last.FrameCount);
        var end = await decoder.ReadAudioAsync(new float[2], token);
        Assert.Equal(8064, end.StartFrame);
        Assert.Equal(0, end.FrameCount);
    }

    /// <summary>
    ///     When the muxed channel (the lowest channel byte) changes sample rate, the video still plays and no audio
    ///     track is published, as the conversion writes such a file without sound.
    /// </summary>
    [Fact]
    public async Task MuxedChannelThatChangesRatePlaysTheVideoAlone()
    {
        var token = TestContext.Current.CancellationToken;
        var data = StrDecodedMediaTestFixture.Video();
        SetAudioSector(data, frame: 2, channel: 3, coding: 0x05);
        using var input = new MemoryStream(data);
        await using var decoder = new StrDecodedMediaDecoder(input, cancellationToken: token);

        Assert.DoesNotContain(decoder.Description.Tracks, track => track.Kind == DecodedMediaKind.Audio);
        Assert.Equal(new DecodedMediaTrackSelection("video:0", null), decoder.Selection);
        var frame = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
        StrDecodedMediaTestFixture.AssertColor(frame.Image, 128);
    }

    /// <summary>
    ///     The soundtrack is the lowest channel's sectors, the channel the conversion muxes: a higher channel at
    ///     another rate is neither played nor a reason to drop the sound.
    /// </summary>
    [Fact]
    public async Task SoundtrackPlaysTheLowestChannelAndIgnoresAHigherOneAtAnotherRate()
    {
        var token = TestContext.Current.CancellationToken;
        var data = StrDecodedMediaTestFixture.Video();
        SetAudioSector(data, frame: 1, channel: 5, coding: 0x05);
        using var input = new MemoryStream(data);
        await using var decoder = new StrDecodedMediaDecoder(input, cancellationToken: token);
        var audio = Assert.Single(decoder.Description.Tracks, track => track.Kind == DecodedMediaKind.Audio);
        Assert.Equal(new DecodedAudioFormat(37800, 2), audio.Audio);

        var first = new float[StrDecodedMediaTestFixture.AudioFramesPerSector * 2];
        Assert.Equal(StrDecodedMediaTestFixture.AudioFramesPerSector,
            (await decoder.ReadAudioAsync(first, token)).FrameCount);
        StrDecodedMediaTestFixture.AssertStereo(first, 0.125f, 0.25f);
        // Frame 1's sector is channel 5, so frame 2's sector follows frame 0's.
        var next = new float[6];
        await decoder.ReadAudioAsync(next, token);
        StrDecodedMediaTestFixture.AssertStereo(next, 0.375f, 0.5f);
    }

    /// <summary>Changes the channel and coding of one frame's audio sector in both copies of its subheader.</summary>
    /// <param name="data">A fixture video with audio.</param>
    /// <param name="frame">The frame whose audio sector changes.</param>
    /// <param name="channel">The new channel byte.</param>
    /// <param name="coding">The new coding byte.</param>
    private static void SetAudioSector(byte[] data, int frame, byte channel, byte coding)
    {
        var offset = (frame * 10 + 1) * 2336;
        data[offset + 1] = data[offset + 5] = channel;
        data[offset + 3] = data[offset + 7] = coding;
    }

    /// <summary>Non-frame requests align both streams, while invalid selection leaves the current cursors usable.</summary>
    [Fact]
    public async Task SeekAlignsAudioWithVideoAndSupportsTrackDeselection()
    {
        var token = TestContext.Current.CancellationToken;
        using var input = new MemoryStream(StrDecodedMediaTestFixture.Video());
        await using var decoder = new StrDecodedMediaDecoder(input, cancellationToken: token);
        var both = decoder.Selection;
        var sought = await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.FromMilliseconds(90), both), token);
        Assert.Equal(TimeSpan.FromSeconds(1d / 15), sought.Position);
        Assert.Equal(both, sought.Selection);
        await Assert.ThrowsAsync<NotSupportedException>(async () => await decoder.SeekAsync(new DecodedMediaSeekRequest(
            TimeSpan.Zero, new DecodedMediaTrackSelection("missing", "audio:0")), token));
        Assert.Equal(both, decoder.Selection);

        var frame = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
        Assert.Equal(sought.Position, frame.Timestamp);
        StrDecodedMediaTestFixture.AssertColor(frame.Image, 160);
        var samples = new float[4];
        var audio = await decoder.ReadAudioAsync(samples, token);
        Assert.Equal(2520, audio.StartFrame);
        Assert.True(audio.Timestamp >= sought.Position);
        StrDecodedMediaTestFixture.AssertStereo(samples, 0.25f, 0.375f);

        var audioOnly = new DecodedMediaTrackSelection(null, "audio:0");
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, audioOnly), token);
        Assert.Equal(audioOnly, decoder.Selection);
        Assert.Null(await decoder.ReadVideoAsync(token));
        Assert.Equal(0, (await decoder.ReadAudioAsync(samples, token)).StartFrame);
        StrDecodedMediaTestFixture.AssertStereo(samples, 0.125f, 0.25f);

        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, both), token);
        StrDecodedMediaTestFixture.AssertColor(Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token)).Image, 128);
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero,
            new DecodedMediaTrackSelection("video:0", null)), token);
        Assert.Equal(0, (await decoder.ReadAudioAsync(samples, token)).FrameCount);
    }

    /// <summary>Interrupted reads require a successful reset; precancellation and ownership semantics remain explicit.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationRecoversBySeekAndDisposesOnlyOwnedInput(bool leaveOpen)
    {
        var token = TestContext.Current.CancellationToken;
        using var input = new StrObservedStream(StrDecodedMediaTestFixture.Video(audio: false)) { MaximumRead = 7 };
        var decoder = new StrDecodedMediaDecoder(input, leaveOpen, token);
        try
        {
            var selection = decoder.Selection;
            await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.FromMilliseconds(90), selection), token);
            using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
            await canceled.CancelAsync();
            var beforeRead = input.BytesRead;
            var preCanceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, selection), canceled.Token));
            Assert.Equal(canceled.Token, preCanceled.CancellationToken);
            Assert.Equal(beforeRead, input.BytesRead);
            StrDecodedMediaTestFixture.AssertColor(Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token)).Image, 160);

            using var interrupted = CancellationTokenSource.CreateLinkedTokenSource(token);
            input.AfterRead = interrupted.Cancel;
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await decoder.ReadVideoAsync(interrupted.Token));
            Assert.Equal(interrupted.Token, failure.CancellationToken);
            input.AfterRead = null;
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await decoder.ReadVideoAsync(token));
            await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, selection), token);
            StrDecodedMediaTestFixture.AssertColor(Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token)).Image, 128);
        }
        finally
        {
            await decoder.DisposeAsync();
        }

        Assert.Equal(!leaveOpen, input.WasDisposed);
        await decoder.DisposeAsync();
    }
}
