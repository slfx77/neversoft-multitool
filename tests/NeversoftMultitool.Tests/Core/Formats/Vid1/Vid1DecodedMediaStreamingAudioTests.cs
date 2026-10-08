using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Verifies bounded source delegation, coordinated recovery and ordered streamed-audio ownership.</summary>
public sealed class Vid1DecodedMediaStreamingAudioTests
{
    private static readonly float[] FirstStereoFrame = [0f, 0f];

    /// <summary>Each adapter read forwards once, preserves partial output and never asks the source for an empty buffer.</summary>
    [Fact]
    public async Task PartialReadsPreserveSamplesAndEmptyReadDoesNotTouchSource()
    {
        var token = TestContext.Current.CancellationToken;
        var audio = new Vid1ObservedAudioSource();
        await using var decoder = Create(audio);
        var samples = Enumerable.Repeat(float.NaN, 10).ToArray();

        var first = await decoder.ReadAudioAsync(samples, token);

        Assert.Equal(1, audio.Reads);
        Assert.Equal(0L, first.StartFrame);
        Assert.Equal(2, first.FrameCount);
        Assert.Equal(new[] { 0f, 0f, 1f / 32768, -1f / 32768 }, samples[..4]);
        Assert.All(samples.Skip(4), sample => Assert.True(float.IsNaN(sample)));
        var empty = await decoder.ReadAudioAsync(Memory<float>.Empty, token);
        Assert.Equal(1, audio.Reads);
        Assert.Equal(2L, empty.StartFrame);
        Assert.Equal(0, empty.FrameCount);
        Assert.Equal(TimeSpan.FromMilliseconds(2), empty.Timestamp);
        var second = await decoder.ReadAudioAsync(samples, token);
        Assert.Equal(2, audio.Reads);
        Assert.Equal(2L, second.StartFrame);
        Assert.Equal(2, second.FrameCount);
        Assert.Equal(new[] { 2f / 32768, -2f / 32768, 3f / 32768, -3f / 32768 }, samples[..4]);
    }

    /// <summary>Prepared streaming audio publishes its first frame before its extent is known and discovers the count only at EOF.</summary>
    [Fact]
    public async Task UnknownExtentPlaysBeforeAlignedEofPublishesCount()
    {
        var token = TestContext.Current.CancellationToken;
        await using var audio = new Vid1PreparedAudio(1000, 2);
        await audio.PrepareAsync(cancellationToken =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stream = new MemoryStream(Convert.FromHexString("000000000100FFFF0200FEFF"), writable: false);
            return Task.FromResult<(Stream Output, IAsyncDisposable Owner)>((stream, stream));
        }, token);
        await using var decoder = Create(audio);
        Assert.Null(audio.FrameCount);
        Assert.Equal(0L, audio.FramePosition);
        Assert.Equal(DecodedMediaSeekKind.Replay, decoder.Description.SeekKind);
        Assert.Equal(new DecodedMediaTrackSelection("video:0", "audio:0"), decoder.Selection);

        var samples = Enumerable.Repeat(float.NaN, 8).ToArray();
        var first = await decoder.ReadAudioAsync(samples, token);

        Assert.Equal(0L, first.StartFrame);
        Assert.Equal(1, first.FrameCount);
        Assert.Equal(TimeSpan.Zero, first.Timestamp);
        Assert.Equal(FirstStereoFrame, samples[..2]);
        Assert.All(samples.Skip(2), sample => Assert.True(float.IsNaN(sample)));
        Assert.Null(audio.FrameCount);
        var empty = await decoder.ReadAudioAsync(Memory<float>.Empty, token);
        Assert.Equal(1L, empty.StartFrame);
        Assert.Equal(0, empty.FrameCount);
        Assert.Equal(TimeSpan.FromMilliseconds(1), empty.Timestamp);
        Assert.Equal(1L, audio.FramePosition);
        Assert.Null(audio.FrameCount);
        var last = await decoder.ReadAudioAsync(samples, token);
        Assert.Equal(1L, last.StartFrame);
        Assert.Equal(2, last.FrameCount);
        Assert.Equal(TimeSpan.FromMilliseconds(1), last.Timestamp);
        Assert.Equal(new[] { 1f / 32768, -1f / 32768, 2f / 32768, -2f / 32768 }, samples[..4]);
        Assert.Null(audio.FrameCount);
        var end = await decoder.ReadAudioAsync(new float[2], token);
        Assert.Equal(3L, end.StartFrame);
        Assert.Equal(0, end.FrameCount);
        Assert.Equal(TimeSpan.FromMilliseconds(3), end.Timestamp);
        Assert.Equal(3L, audio.FrameCount);
        var repeatedEnd = await decoder.ReadAudioAsync(new float[2], token);
        Assert.Equal(end, repeatedEnd);
        Assert.Equal(TimeSpan.Zero, Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token)).Timestamp);
    }

    /// <summary>Large sparse source positions retain legacy PCM16 byte-floor alignment and byte-rate timestamps.</summary>
    [Fact]
    public async Task LongAudioPositionsPreserveLegacyByteBasedRounding()
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = Vid1VideoTestBuilder.CreateVideoVid1(16, 16, frameRateNumerator: 7,
            frameRateDenominator: 65535, frames: Enumerable.Range(0, 8).Select(static _ =>
                new Vid1SyntheticVideoFrameSpec(0x20FF, IntraDcThresholdIndex: 7, Quantizer: 31,
                    CodedPayload: [0x8C, 0, 0, 0])).ToArray());
        var file = Vid1DecodedMediaTestFixture.Parse(bytes);
        var audio = new Vid1ObservedAudioSource { SampleRate = 48000, FrameCount = 4_000_000_000L };
        await using var decoder = new Vid1DecodedMediaDecoder(file, audio, options: Vid1PosterOptionsFixture.Options());

        var seek = await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.FromSeconds(60000), decoder.Selection), token);

        const long expectedFrame = 2_696_297_142L;
        var expectedTimestamp = TimeSpan.FromSeconds((double)(expectedFrame * 4) / 192000);
        Assert.Equal(expectedFrame, audio.LastSeek);
        Assert.Equal(expectedTimestamp, seek.Position);
        var read = await decoder.ReadAudioAsync(new float[4], token);
        Assert.Equal(expectedFrame, read.StartFrame);
        Assert.Equal(2, read.FrameCount);
        Assert.Equal(expectedTimestamp, read.Timestamp);
    }

    /// <summary>Invalid sample counts or cursor advances cannot be published as valid decoded audio.</summary>
    /// <param name="reportedSamples">The source's returned interleaved sample count.</param>
    /// <param name="advance">The source's advertised frame advance.</param>
    [Theory]
    [InlineData(-2, 0)]
    [InlineData(0, 0)]
    [InlineData(3, 1)]
    [InlineData(8, 4)]
    [InlineData(4, 1)]
    public async Task InvalidReadResultsRequireCoordinatedRecovery(int reportedSamples, long advance)
    {
        var token = TestContext.Current.CancellationToken;
        var audio = new Vid1ObservedAudioSource { ReportedSamples = reportedSamples, ReadFrameAdvance = advance };
        await using var decoder = Create(audio);

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await decoder.ReadAudioAsync(new float[6], token);
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => decoder.ReadVideoAsync(token).AsTask());
        audio.ReportedSamples = null;
        audio.ReadFrameAdvance = null;
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, decoder.Selection), token);
        Assert.Equal(0L, (await decoder.ReadAudioAsync(new float[4], token)).StartFrame);
    }

    /// <summary>A seek must report and retain the exact requested audio frame before either track becomes usable.</summary>
    /// <param name="resultDelta">Injected difference in the returned frame.</param>
    /// <param name="positionDelta">Injected difference in the source's actual cursor.</param>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    public async Task InexactAudioSeekRequiresSuccessfulRecovery(long resultDelta, long positionDelta)
    {
        var token = TestContext.Current.CancellationToken;
        var audio = new Vid1ObservedAudioSource { SeekResultDelta = resultDelta, SeekPositionDelta = positionDelta };
        await using var decoder = Create(audio);

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await decoder.SeekAsync(new DecodedMediaSeekRequest(
                TimeSpan.FromMilliseconds(75), decoder.Selection), token);
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => decoder.ReadAudioAsync(new float[2], token).AsTask());
        audio.SeekResultDelta = audio.SeekPositionDelta = 0;
        var aligned = await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.FromMilliseconds(75), decoder.Selection), token);
        Assert.Equal(TimeSpan.FromMilliseconds(66), aligned.Position);
        Assert.Equal(66L, (await decoder.ReadAudioAsync(new float[2], token)).StartFrame);
    }

    /// <summary>Cancellation waits for source work to finish, faults both tracks, and permits an explicit coordinated reset.</summary>
    [Fact]
    public async Task CancellationDrainsSourceWorkBeforeReturningAndSeekRestoresBothTracks()
    {
        var token = TestContext.Current.CancellationToken;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var audio = new Vid1ObservedAudioSource();
        audio.ReadOperation = async (_, cancellationToken) =>
        {
            started.SetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                canceled.SetResult();
                await release.Task.WaitAsync(token);
                throw;
            }
            return 0;
        };
        await using var decoder = Create(audio);
        await decoder.PrimeAsync(token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        Func<Task> readAsync = async () =>
        {
            await decoder.ReadAudioAsync(new float[4], cancellation.Token);
        };
        var reading = readAsync();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            await cancellation.CancelAsync();
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.False(reading.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => decoder.ReadVideoAsync(token).AsTask());
        audio.ReadOperation = null;
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, decoder.Selection), token);
        Assert.Equal(0L, (await decoder.ReadAudioAsync(new float[4], token)).StartFrame);
        Assert.Equal(TimeSpan.Zero, Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token)).Timestamp);
        Assert.Equal(0, audio.Disposals);
    }

    /// <summary>A failed audio retirement retains the input prerequisite and retries only unfinished cleanup.</summary>
    [Fact]
    public async Task AudioCleanupFailureRetainsInputOwnerUntilRetry()
    {
        var audio = new Vid1ObservedAudioSource { DisposeFailuresRemaining = 1 };
        var inputOwner = new Vid1DecodedMediaInputOwner();
        var decoder = Create(audio, inputOwner);
        try
        {
            var failure = await Assert.ThrowsAsync<IOException>(() => decoder.DisposeAsync().AsTask());
            Assert.Same(audio.DisposeFailure, failure);
            Assert.Equal(1, audio.Disposals);
            Assert.Equal(0, inputOwner.Disposals);
            await decoder.DisposeAsync();
            Assert.Equal(2, audio.Disposals);
            Assert.Equal(1, inputOwner.Disposals);
            await decoder.DisposeAsync();
            Assert.Equal(2, audio.Disposals);
            Assert.Equal(1, inputOwner.Disposals);
        }
        finally
        {
            await decoder.DisposeAsync();
        }
    }

    /// <summary>A copied Shared audio sample retains both the streamed source and its input until sample retirement.</summary>
    [Fact]
    public async Task HeldSharedAudioSampleKeepsSourceAndInputAlive()
    {
        var token = TestContext.Current.CancellationToken;
        var audio = new Vid1ObservedAudioSource();
        var inputOwner = new Vid1DecodedMediaInputOwner();
        var session = new DecodedMediaSession(Create(audio, inputOwner));
        var held = Assert.IsType<DecodedAudioSample>(await session.ReadAudioAsync(2, token));
        try
        {
            var retirement = session.DisposeAsync().AsTask();
            Assert.False(retirement.IsCompleted);
            Assert.Equal(0, audio.Disposals);
            Assert.Equal(0, inputOwner.Disposals);
            Assert.Equal(new[] { 0f, 0f, 1f / 32768, -1f / 32768 }, held.Samples.ToArray());
            await held.DisposeAsync();
            await retirement.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(1, audio.Disposals);
            Assert.Equal(1, inputOwner.Disposals);
        }
        finally
        {
            await held.DisposeAsync();
            await session.DisposeAsync();
        }
    }

    /// <summary>Rejected admission leaves both the supplied audio and its input prerequisite with the caller.</summary>
    [Fact]
    public async Task ConstructorFailureDoesNotTakeSourceOwnership()
    {
        var audio = new Vid1ObservedAudioSource { FramePosition = 1 };
        var inputOwner = new Vid1DecodedMediaInputOwner();
        try
        {
            Assert.Throws<ArgumentException>(() => Create(audio, inputOwner));
            Assert.Equal(0, audio.Disposals);
            Assert.Equal(0, inputOwner.Disposals);
        }
        finally
        {
            await audio.DisposeAsync();
            await inputOwner.DisposeAsync();
        }
    }

    /// <summary>Creates actual synthetic video decoding around one independently owned audio source.</summary>
    /// <param name="audio">The streamed PCM source transferred on successful construction.</param>
    /// <param name="inputOwner">Optional retained source prerequisite.</param>
    /// <returns>The owning coordinated VID1 adapter.</returns>
    private static Vid1DecodedMediaDecoder Create(ISeekableAudioSource audio, IAsyncDisposable? inputOwner = null)
    {
        var file = Vid1DecodedMediaTestFixture.Parse(Vid1DecodedMediaTestFixture.IntraVideo(32));
        return new Vid1DecodedMediaDecoder(file, audio, inputOwner: inputOwner,
            options: Vid1PosterOptionsFixture.Options());
    }
}
