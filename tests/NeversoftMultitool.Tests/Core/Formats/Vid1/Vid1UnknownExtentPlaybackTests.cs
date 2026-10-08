using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Exercises coordinated VID1 playback when streaming PCM learns its extent during reads or replay.</summary>
public sealed class Vid1UnknownExtentPlaybackTests
{
    private static readonly float[] FirstStereoFrame = [0f, 0f];

    /// <summary>Video presentation alignment retains the original PCM byte-floor rounding before the audio count is known.</summary>
    /// <param name="milliseconds">The requested presentation time between two video frames.</param>
    /// <param name="audioFrame">The independently expected floored PCM frame.</param>
    /// <param name="videoFrame">The independently expected video emission ordinal.</param>
    [Theory]
    [InlineData(75, 66, 2)]
    [InlineData(250, 233, 7)]
    public async Task ReplaySeekAlignsUnknownAudioToVideoBoundary(int milliseconds, long audioFrame, int videoFrame)
    {
        var token = TestContext.Current.CancellationToken;
        await using var audio = await PrepareAudioAsync(() => RampBytes(400), token);
        await using var decoder = Create(audio);
        Assert.Null(audio.FrameCount);
        Assert.Equal(DecodedMediaSeekKind.Replay, decoder.Description.SeekKind);

        var position = await decoder.SeekAsync(new DecodedMediaSeekRequest(
            TimeSpan.FromMilliseconds(milliseconds), decoder.Selection), token);

        Assert.Equal(TimeSpan.FromMilliseconds(audioFrame), position.Position);
        Assert.Equal(audioFrame, audio.FramePosition);
        Assert.Null(audio.FrameCount);
        var video = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
        Assert.Equal(TimeSpan.FromSeconds(videoFrame / 30d), video.Timestamp);
        Vid1PosterOptionsFixture.AssertColor(video.Image, 130, 130, 130);
        var samples = new float[6];
        var read = await decoder.ReadAudioAsync(samples, token);
        Assert.Equal(audioFrame, read.StartFrame);
        Assert.Equal(3, read.FrameCount);
        Assert.Equal(position.Position, read.Timestamp);
        Assert.Equal(new[]
        {
            audioFrame / 32768f, -audioFrame / 32768f,
            (audioFrame + 1) / 32768f, -(audioFrame + 1) / 32768f,
            (audioFrame + 2) / 32768f, -(audioFrame + 2) / 32768f
        }, samples);

        var rewind = await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, decoder.Selection), token);
        Assert.Equal(TimeSpan.Zero, rewind.Position);
        Assert.Equal(TimeSpan.Zero, Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token)).Timestamp);
        Assert.Equal(0L, (await decoder.ReadAudioAsync(samples, token)).StartFrame);
        Assert.Equal(FirstStereoFrame, samples[..2]);
    }

    /// <summary>Replay may discover a shorter audio stream and clamp to verified EOF while preserving the sought video ordinal.</summary>
    [Fact]
    public async Task SeekPastUnknownAudioEndUsesDiscoveredCountAndCanRewind()
    {
        var token = TestContext.Current.CancellationToken;
        await using var audio = await PrepareAudioAsync(() => RampBytes(3), token);
        await using var decoder = Create(audio);
        Assert.Null(audio.FrameCount);

        var position = await decoder.SeekAsync(new DecodedMediaSeekRequest(
            TimeSpan.FromMilliseconds(75), decoder.Selection), token);

        Assert.Equal(3L, audio.FrameCount);
        Assert.Equal(3L, audio.FramePosition);
        Assert.Equal(TimeSpan.FromMilliseconds(3), position.Position);
        var eof = await decoder.ReadAudioAsync(new float[4], token);
        Assert.Equal(3L, eof.StartFrame);
        Assert.Equal(0, eof.FrameCount);
        Assert.Equal(position.Position, eof.Timestamp);
        var video = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
        Assert.Equal(TimeSpan.FromSeconds(2d / 30), video.Timestamp);
        Vid1PosterOptionsFixture.AssertColor(video.Image, 130, 130, 130);

        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, decoder.Selection), token);
        var samples = new float[2];
        var first = await decoder.ReadAudioAsync(samples, token);
        Assert.Equal(0L, first.StartFrame);
        Assert.Equal(1, first.FrameCount);
        Assert.Equal(FirstStereoFrame, samples);
        Assert.Equal(TimeSpan.Zero, Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token)).Timestamp);
    }

    /// <summary>A malformed streaming tail faults both tracks, and reopening a corrected stream needs an explicit coordinated seek.</summary>
    [Fact]
    public async Task PartialPcmTailFaultsBothTracksUntilReplaySeekRecovers()
    {
        var token = TestContext.Current.CancellationToken;
        var openings = 0;
        await using var audio = await PrepareAudioAsync(() =>
        {
            openings++;
            return openings == 1 ? [.. RampBytes(2), 0x7F] : RampBytes(4);
        }, token);
        var owner = new Vid1DecodedMediaInputOwner();
        await using var decoder = Create(audio, owner);
        await decoder.PrimeAsync(token);
        var samples = new float[4];
        Assert.Equal(1, (await decoder.ReadAudioAsync(samples, token)).FrameCount);
        var prefix = await decoder.ReadAudioAsync(samples, token);
        Assert.Equal(1L, prefix.StartFrame);
        Assert.Equal(1, prefix.FrameCount);
        Assert.Equal(new[] { 1f / 32768, -1f / 32768 }, samples[..2]);

        await Assert.ThrowsAsync<EndOfStreamException>(async () => await decoder.ReadAudioAsync(samples, token));

        Assert.Null(audio.FrameCount);
        Assert.Equal(0, owner.Disposals);
        await AssertFaultedAsync(decoder, token);
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, decoder.Selection), token);
        Assert.Equal(2, openings);
        Assert.Equal(0L, (await decoder.ReadAudioAsync(samples, token)).StartFrame);
        Assert.Equal(FirstStereoFrame, samples[..2]);
        var recovered = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
        Assert.Equal(TimeSpan.Zero, recovered.Timestamp);
        Vid1PosterOptionsFixture.AssertColor(recovered.Image, 130, 130, 130);
        await decoder.DisposeAsync();
        Assert.Equal(1, owner.Disposals);
    }

    /// <summary>A producer failure after valid PCM is preserved and prevents either track from continuing before seek recovery.</summary>
    [Fact]
    public async Task LateReadFailurePreservesOriginalErrorAndRequiresCoordinatedRecovery()
    {
        var token = TestContext.Current.CancellationToken;
        var failure = new IOException("Synthetic producer failure after a complete PCM frame.");
        var audio = new Vid1ObservedAudioSource { FrameCount = null };
        audio.ReadOperation = (samples, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(token, cancellationToken);
            if (audio.FramePosition != 0)
            {
                return ValueTask.FromException<int>(failure);
            }
            samples.Span[0] = 0.5f;
            samples.Span[1] = -0.5f;
            audio.FramePosition = 1;
            return ValueTask.FromResult(2);
        };
        await using var decoder = Create(audio);
        await decoder.PrimeAsync(token);
        var samples = new float[2];
        Assert.Equal(1, (await decoder.ReadAudioAsync(samples, token)).FrameCount);
        Assert.Equal(new[] { 0.5f, -0.5f }, samples);

        var actual = await Assert.ThrowsAsync<IOException>(async () => await decoder.ReadAudioAsync(samples, token));

        Assert.Same(failure, actual);
        await AssertFaultedAsync(decoder, token);
        audio.FrameCount = 3;
        audio.ReadOperation = null;
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, decoder.Selection), token);
        Assert.Equal(0L, (await decoder.ReadAudioAsync(samples, token)).StartFrame);
        Assert.Equal(FirstStereoFrame, samples);
        Assert.Equal(TimeSpan.Zero, Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token)).Timestamp);
    }

    /// <summary>Zero samples cannot establish EOF without an extent that agrees with the already published PCM position.</summary>
    /// <param name="announcedCount">Missing, shorter or longer EOF metadata after two valid frames.</param>
    [Theory]
    [InlineData(null)]
    [InlineData(1L)]
    [InlineData(3L)]
    public async Task MissingOrContradictoryEofMetadataFaultsBothTracks(long? announcedCount)
    {
        var token = TestContext.Current.CancellationToken;
        var audio = new Vid1ObservedAudioSource { FrameCount = null };
        audio.ReadOperation = (samples, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (audio.FramePosition == 0)
            {
                samples.Span[..4].Clear();
                audio.FramePosition = 2;
                return ValueTask.FromResult(4);
            }
            audio.FrameCount = announcedCount;
            return ValueTask.FromResult(0);
        };
        await using var decoder = Create(audio);
        Assert.Equal(2, (await decoder.ReadAudioAsync(new float[4], token)).FrameCount);

        await Assert.ThrowsAsync<InvalidDataException>(async () => await decoder.ReadAudioAsync(new float[4], token));

        await AssertFaultedAsync(decoder, token);
        audio.FrameCount ??= 3;
        audio.ReadOperation = null;
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, decoder.Selection), token);
        Assert.Equal(0L, (await decoder.ReadAudioAsync(new float[2], token)).StartFrame);
        Assert.Equal(TimeSpan.Zero, Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token)).Timestamp);
    }

    /// <summary>A short seek result cannot masquerade as EOF while the extent is still unknown or commit a new selection.</summary>
    [Fact]
    public async Task ShortSeekWithoutVerifiedEofFaultsBothTracksAndPreservesSelection()
    {
        var token = TestContext.Current.CancellationToken;
        var audio = new Vid1ObservedAudioSource
        {
            FrameCount = null,
            SeekResultDelta = -1,
            SeekPositionDelta = -1
        };
        await using var decoder = Create(audio);
        var original = decoder.Selection;

        await Assert.ThrowsAsync<InvalidDataException>(async () => await decoder.SeekAsync(
            new DecodedMediaSeekRequest(TimeSpan.FromMilliseconds(75), new DecodedMediaTrackSelection("video:0", null)), token));

        Assert.Equal(66L, audio.LastSeek);
        Assert.Null(audio.FrameCount);
        Assert.Equal(original, decoder.Selection);
        await AssertFaultedAsync(decoder, token);
        audio.SeekResultDelta = audio.SeekPositionDelta = 0;
        audio.FrameCount = 1000;
        var recovered = await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.FromMilliseconds(75), original), token);
        Assert.Equal(TimeSpan.FromMilliseconds(66), recovered.Position);
        Assert.Equal(66L, (await decoder.ReadAudioAsync(new float[2], token)).StartFrame);
        Assert.Equal(TimeSpan.FromSeconds(2d / 30), Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token)).Timestamp);
    }

    /// <summary>Creates the production replay source over independently encoded bytes without running an external decoder.</summary>
    /// <param name="createBytes">Fresh PCM bytes for the initial opening and each explicit replay.</param>
    /// <param name="cancellationToken">Cancels initial readiness through the actual production source.</param>
    /// <returns>A ready source whose first frame remains unread and whose extent is unknown.</returns>
    private static async Task<Vid1PreparedAudio> PrepareAudioAsync(Func<byte[]> createBytes, CancellationToken cancellationToken)
    {
        var audio = new Vid1PreparedAudio(1000, 2);
        try
        {
            await audio.PrepareAsync(token =>
            {
                token.ThrowIfCancellationRequested();
                var stream = new MemoryStream(createBytes(), writable: false);
                return Task.FromResult<(Stream Output, IAsyncDisposable Owner)>((stream, stream));
            }, cancellationToken);
            return audio;
        }
        catch
        {
            await audio.DisposeAsync();
            throw;
        }
    }

    /// <summary>Creates real video decoding around one source so every failure and seek exercises both track cursors.</summary>
    /// <param name="audio">The PCM source transferred after successful construction.</param>
    /// <param name="inputOwner">Optional prerequisite whose retirement follows both tracks.</param>
    /// <returns>The coordinated VID1 decoder with deterministic video settings.</returns>
    private static Vid1DecodedMediaDecoder Create(ISeekableAudioSource audio, IAsyncDisposable? inputOwner = null)
    {
        var file = Vid1DecodedMediaTestFixture.Parse(Vid1DecodedMediaTestFixture.IntraVideo(32));
        return new Vid1DecodedMediaDecoder(file, audio, inputOwner: inputOwner,
            options: Vid1PosterOptionsFixture.Options());
    }

    /// <summary>Independently encodes left=n and right=-n PCM16 frames without querying production conversion.</summary>
    /// <param name="frames">The small synthetic complete-frame count.</param>
    /// <returns>Little-endian stereo sample bytes at the tests' fixed 1000 Hz rate.</returns>
    private static byte[] RampBytes(int frames)
    {
        var bytes = new byte[frames * 4];
        for (var frame = 0; frame < frames; frame++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(frame * 4), checked((short)frame));
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(frame * 4 + 2), checked((short)-frame));
        }
        return bytes;
    }

    /// <summary>Verifies that no queued video or subsequent PCM can escape after a source operation fails.</summary>
    /// <param name="decoder">The decoder whose last source operation failed.</param>
    /// <param name="cancellationToken">The live test token, distinct from a failed operation.</param>
    /// <returns>Completion after both public read paths reject continuation.</returns>
    private static async Task AssertFaultedAsync(Vid1DecodedMediaDecoder decoder, CancellationToken cancellationToken)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await decoder.ReadAudioAsync(new float[2], cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await decoder.ReadVideoAsync(cancellationToken));
    }
}
