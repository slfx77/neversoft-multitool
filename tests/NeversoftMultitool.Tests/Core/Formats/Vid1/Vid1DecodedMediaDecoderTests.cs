using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Checks the portable VID1 adapter against actual presentation decoding and independently encoded PCM.</summary>
public sealed class Vid1DecodedMediaDecoderTests(TestPaths paths)
{
    private static readonly int[] MixedPresentationOrder = [0, 2, 1, 4, 3, 5];

    /// <summary>When the one small THAW fixture is available, compares bounded linear and sought output without frame dumps.</summary>
    [Fact]
    public async Task AvailableAtviFixtureMatchesLegacyFramesAndBoundedSeeks()
    {
        var path = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, GC - Final)", "atvi.vid");
        Assert.SkipWhen(path is null, "Optional THAW GC 2005-8-22 Final atvi.vid fixture is unavailable.");
        Assert.True(Vid1VideoFile.TryParse(path, out var parsed, out var error), error);
        var file = Assert.IsType<Vid1VideoFile>(parsed);
        Assert.SkipWhen(file.FrameCount <= 8, "Optional atvi.vid fixture has fewer than nine presentation frames.");
        var options = Vid1DecoderOptions.Capture();
        var expected = new Vid1BgraPresentationFrameProvider(file, enableSeekAnchors: true, options);
        var token = TestContext.Current.CancellationToken;
        await using var decoder = await new Vid1MediaDecoderProvider(options)
            .TryOpenAsync(new MediaDecoderInput(path, Path.GetFileName(path)), token);
        Assert.NotNull(decoder);
        Assert.Equal(Vid1AudioExtractor.ProbeTracks(path).Count,
            decoder.Description.Tracks.Count(static track => track.Kind == DecodedMediaKind.Audio));
        for (var ordinal = 0; ordinal < 3; ordinal++)
        {
            var legacy = Assert.IsType<Vid1DecodedBgraFrame>(expected.DecodeNextFrame(token));
            var actual = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
            Vid1PosterTimingFixture.EqualPixels(legacy, actual.Image);
            Assert.Equal(TimeSpan.FromSeconds(ordinal / file.FrameRate), actual.Timestamp);
        }

        foreach (var ordinal in new[] { 8, 1 })
        {
            Assert.Equal(ordinal, expected.SeekToEmissionOrdinal(ordinal, cancellationToken: TestContext.Current.CancellationToken));
            await decoder.SeekAsync(new DecodedMediaSeekRequest(
                TimeSpan.FromSeconds((ordinal + 0.25) / file.FrameRate), decoder.Selection), token);
            var legacy = Assert.IsType<Vid1DecodedBgraFrame>(expected.DecodeNextFrame(token));
            var actual = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
            Vid1PosterTimingFixture.EqualPixels(legacy, actual.Image);
            Assert.Equal(TimeSpan.FromSeconds(ordinal / file.FrameRate), actual.Timestamp);
        }
    }

    /// <summary>Reordered frame pixels use emission timestamps, and seeks reproduce the same presentation tail.</summary>
    [Fact]
    public async Task MixedReferenceAndBFramesRetainPresentationOrderAcrossSeeks()
    {
        var token = TestContext.Current.CancellationToken;
        var file = Vid1DecodedMediaTestFixture.Parse(Vid1DecodedMediaTestFixture.MixedVideo());
        var options = Vid1PosterOptionsFixture.Options();
        var expected = Vid1DecodedMediaTestFixture.LegacyFrames(file, options);
        Assert.Equal(MixedPresentationOrder, expected.Select(static frame => frame.FrameIndex));
        await using var decoder = new Vid1DecodedMediaDecoder(file, options: options);
        await decoder.PrimeAsync(token);
        Assert.Equal(DecodedMediaSeekKind.Indexed, decoder.Description.SeekKind);

        for (var ordinal = 0; ordinal < expected.Count; ordinal++)
        {
            var frame = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
            Vid1PosterTimingFixture.EqualPixels(expected[ordinal], frame.Image);
            Assert.Equal(TimeSpan.FromSeconds(ordinal / file.FrameRate), frame.Timestamp);
            Assert.Equal(TimeSpan.FromSeconds(1d / file.FrameRate), frame.Duration);
        }

        Assert.Null(await decoder.ReadVideoAsync(token));
        foreach (var ordinal in new[] { 3, 0, 4 })
        {
            var seek = await decoder.SeekAsync(new DecodedMediaSeekRequest(
                TimeSpan.FromSeconds((ordinal + 0.25) / file.FrameRate), decoder.Selection), token);
            Assert.Equal(TimeSpan.FromSeconds(ordinal / file.FrameRate), seek.Position);
            var frame = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
            Assert.Equal(seek.Position, frame.Timestamp);
            Vid1PosterTimingFixture.EqualPixels(expected[ordinal], frame.Image);
        }
    }

    /// <summary>Known PCM samples retain stereo order and align to the same floored sample position as legacy playback.</summary>
    [Fact]
    public async Task AudioConversionAndCoordinatedSeekPreserveCompletePcmFrames()
    {
        var token = TestContext.Current.CancellationToken;
        var file = Vid1DecodedMediaTestFixture.Parse(Vid1DecodedMediaTestFixture.IntraVideo());
        await using var decoder = new Vid1DecodedMediaDecoder(file, Vid1DecodedMediaTestFixture.PcmRamp(),
            options: Vid1PosterOptionsFixture.Options());
        var selection = decoder.Selection;
        Assert.Equal(new DecodedMediaTrackSelection("video:0", "audio:0"), selection);
        var audioTrack = Assert.Single(decoder.Description.Tracks, static track => track.Kind == DecodedMediaKind.Audio);
        Assert.Equal(new DecodedAudioFormat(1000, 2), audioTrack.Audio);
        var samples = new float[6];
        var initial = await decoder.ReadAudioAsync(samples, token);
        Assert.Equal(0, initial.StartFrame);
        Assert.Equal(3, initial.FrameCount);
        Assert.Equal(new[] { 0f, 0f, 1f / 32768, -1f / 32768, 2f / 32768, -2f / 32768 }, samples);

        var position = await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.FromMilliseconds(75), selection), token);
        Assert.Equal(TimeSpan.FromMilliseconds(66), position.Position);
        var frame = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
        Assert.Equal(TimeSpan.FromSeconds(2d / 30), frame.Timestamp);
        Vid1PosterOptionsFixture.AssertColor(frame.Image, 130, 130, 130);
        var aligned = await decoder.ReadAudioAsync(samples, token);
        Assert.Equal(66, aligned.StartFrame);
        Assert.Equal(position.Position, aligned.Timestamp);
        Assert.Equal(new[] { 66f / 32768, -66f / 32768, 67f / 32768, -67f / 32768, 68f / 32768, -68f / 32768 }, samples);

        await Assert.ThrowsAsync<ArgumentException>(() => decoder.ReadAudioAsync(new float[3], token).AsTask());
        var next = await decoder.ReadAudioAsync(samples, token);
        Assert.Equal(69, next.StartFrame);
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero,
            new DecodedMediaTrackSelection("video:0", null)), token);
        Assert.Equal(0, (await decoder.ReadAudioAsync(samples, token)).FrameCount);
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, selection), token);
        Assert.Equal(0, (await decoder.ReadAudioAsync(samples, token)).StartFrame);
    }

    /// <summary>An unavailable source track stays visible and cannot be silently selected as decoded audio.</summary>
    [Fact]
    public async Task UnsupportedAudioRemainsDescribedAndFailedSelectionPreservesVideo()
    {
        var token = TestContext.Current.CancellationToken;
        var unsupported = new DecodedMediaTrack("audio:2", DecodedMediaKind.Audio, "vorbis", false,
            UnsupportedReason: "Synthetic unavailable decoder", NativeIndex: 2);
        var file = Vid1DecodedMediaTestFixture.Parse(Vid1DecodedMediaTestFixture.IntraVideo());
        await using var decoder = new Vid1DecodedMediaDecoder(file, unsupportedAudioTracks: [unsupported],
            options: Vid1PosterOptionsFixture.Options());
        Assert.Contains(unsupported, decoder.Description.Tracks);
        var original = decoder.Selection;

        await Assert.ThrowsAsync<NotSupportedException>(() => decoder.SeekAsync(new DecodedMediaSeekRequest(
            TimeSpan.Zero, new DecodedMediaTrackSelection("video:0", "audio:2")), token).AsTask());

        Assert.Equal(original, decoder.Selection);
        Assert.Null(original.AudioTrackId);
        var frame = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
        Assert.Equal(TimeSpan.Zero, frame.Timestamp);
        Vid1PosterOptionsFixture.AssertColor(frame.Image, 130, 130, 130);
    }

    /// <summary>Shared copied samples retain prepared-input ownership until their own retirement completes.</summary>
    [Fact]
    public async Task SharedSessionRetainsSampleAndOwnerUntilDrain()
    {
        var token = TestContext.Current.CancellationToken;
        var owner = new Vid1DecodedMediaInputOwner();
        var file = Vid1DecodedMediaTestFixture.Parse(Vid1DecodedMediaTestFixture.IntraVideo());
        var decoder = new Vid1DecodedMediaDecoder(file, inputOwner: owner, options: Vid1PosterOptionsFixture.Options());
        var session = new DecodedMediaSession(decoder);
        var held = Assert.IsType<DecodedVideoSample>(await session.ReadVideoAsync(token));
        try
        {
            await using (var second = Assert.IsType<DecodedVideoSample>(await session.ReadVideoAsync(token)))
            {
                Assert.True(second.Timestamp > held.Timestamp);
            }

            await session.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.FromMilliseconds(200), session.Selection), token);
            Vid1PosterOptionsFixture.AssertColor(held.Image, 130, 130, 130);
            var retirement = session.DisposeAsync().AsTask();
            Assert.False(retirement.IsCompleted);
            Assert.Equal(0, owner.Disposals);
            await held.DisposeAsync();
            await retirement.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(1, owner.Disposals);
        }
        finally
        {
            await held.DisposeAsync();
            await session.DisposeAsync();
        }

        Assert.Equal(1, owner.Disposals);
    }
}
