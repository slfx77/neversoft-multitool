using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Checks VID1 waveform identity delegation without reading PCM and preserves its existing operation lifetime.</summary>
public sealed class Vid1AudioAnalysisIdentityTests
{
    private static readonly float[] FirstStereoFrame = [0f, 0f];

    /// <summary>The real decoder forwards its prepared-audio identity without consuming PCM, moving selection or masking cancellation.</summary>
    [Fact]
    public async Task KnownPreparedIdentityLeavesAudioReadsAndPositionUntouched()
    {
        var token = TestContext.Current.CancellationToken;
        using var input = new WavePassThroughTestStream(new MemoryStream(Pcm(), writable: false));
        var fingerprintReads = 0;
        await using var audio = new Vid1PreparedAudio(1000, 2, cancellationToken =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            fingerprintReads++;
            return ValueTask.FromResult<byte[]?>([1, 2, 3]);
        });
        await PrepareAsync(audio, () => input, token);
        await using var decoder = Create(audio);
        Assert.Equal(1, (await decoder.ReadAudioAsync(new float[2], token)).FrameCount);
        var bytesRead = input.BytesRead;
        var position = audio.FramePosition;
        var selection = decoder.Selection;

        var identity = await decoder.GetAnalysisIdentityAsync(token);

        Assert.NotNull(identity);
        Assert.Equal(identity, await audio.GetAnalysisIdentityAsync(token));
        Assert.Equal(bytesRead, input.BytesRead);
        Assert.Equal(position, audio.FramePosition);
        Assert.Equal(selection, decoder.Selection);
        Assert.Equal(2, fingerprintReads);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        await canceled.CancelAsync();
        var failure = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            ReadIdentityAsync(decoder, canceled.Token));
        Assert.Equal(canceled.Token, failure.CancellationToken);
        Assert.Equal(2, fingerprintReads);
        var next = new float[2];
        Assert.Equal(1, (await decoder.ReadAudioAsync(next, token)).StartFrame);
        Assert.Equal(new[] { 1f / 32768, -1f / 32768 }, next);
        await decoder.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => ReadIdentityAsync(decoder, token));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => ReadIdentityAsync(audio, token));
        Assert.True(input.Closed);
    }

    /// <summary>Two independently admitted external decoder fingerprints yield different actual VID1 analysis identities.</summary>
    [Fact]
    public async Task DifferentExternalDecodersInvalidatePreparedAudioIdentity()
    {
        var token = TestContext.Current.CancellationToken;
        await using var first = new Vid1PreparedAudio(1000, 2, _ => ValueTask.FromResult<byte[]?>([1, 2, 3]));
        await using var second = new Vid1PreparedAudio(1000, 2, _ => ValueTask.FromResult<byte[]?>([1, 2, 4]));
        await PrepareAsync(first, () => new MemoryStream(Pcm(), writable: false), token);
        await PrepareAsync(second, () => new MemoryStream(Pcm(), writable: false), token);

        var firstIdentity = await first.GetAnalysisIdentityAsync(token);
        var secondIdentity = await second.GetAnalysisIdentityAsync(token);

        Assert.NotNull(firstIdentity);
        Assert.NotNull(secondIdentity);
        Assert.NotEqual(firstIdentity, secondIdentity);
        Assert.Equal(firstIdentity, await first.GetAnalysisIdentityAsync(token));
        Assert.Equal(0, first.FramePosition);
        Assert.Equal(0, second.FramePosition);
    }

    /// <summary>Legacy injected prepared PCM remains playable but has no complete external decoder fingerprint.</summary>
    [Fact]
    public async Task PreparedAudioWithoutExternalIdentityRemainsUncached()
    {
        var token = TestContext.Current.CancellationToken;
        using var input = new WavePassThroughTestStream(new MemoryStream(Pcm(), writable: false));
        await using var audio = new Vid1PreparedAudio(1000, 2);
        await PrepareAsync(audio, () => input, token);
        await using var decoder = Create(audio);
        var before = input.BytesRead;

        Assert.Null(await audio.GetAnalysisIdentityAsync(token));
        Assert.Null(await decoder.GetAnalysisIdentityAsync(token));

        Assert.Equal(before, input.BytesRead);
        Assert.Equal(0, audio.FramePosition);
        Assert.Equal(1, (await decoder.ReadAudioAsync(new float[2], token)).FrameCount);
    }

    /// <summary>An arbitrary injected audio source cannot opt into this adapter's known preparation recipe merely by declaring a key.</summary>
    [Fact]
    public async Task UnknownInjectedIdentityProviderIsNotAdopted()
    {
        var token = TestContext.Current.CancellationToken;
        var audio = new UnknownIdentityAudioSource();
        await using var decoder = Create(audio);
        Assert.Equal(2, (await decoder.ReadAudioAsync(new float[4], token)).FrameCount);
        var reads = audio.Observed.Reads;
        var seeks = audio.Observed.Seeks;
        var position = audio.FramePosition;

        Assert.Null(await decoder.GetAnalysisIdentityAsync(token));

        Assert.Equal(0, audio.IdentityReads);
        Assert.Equal(reads, audio.Observed.Reads);
        Assert.Equal(seeks, audio.Observed.Seeks);
        Assert.Equal(position, audio.FramePosition);
    }

    /// <summary>Absent or explicitly deselected audio does not invoke the external fingerprint resolver.</summary>
    /// <param name="hasAudio">Whether a known source exists but its audio track is deselected.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AbsentOrDeselectedAudioDoesNotResolveIdentity(bool hasAudio)
    {
        var token = TestContext.Current.CancellationToken;
        var calls = 0;
        await using var audio = new Vid1PreparedAudio(1000, 2, _ =>
        {
            calls++;
            return ValueTask.FromResult<byte[]?>([1, 2, 3]);
        });
        if (hasAudio)
        {
            await PrepareAsync(audio, () => new MemoryStream(Pcm(), writable: false), token);
        }
        await using var decoder = Create(hasAudio ? audio : null);
        if (hasAudio)
        {
            await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero,
                new DecodedMediaTrackSelection("video:0", null)), token);
        }
        var position = audio.FramePosition;

        Assert.Null(await decoder.GetAnalysisIdentityAsync(token));

        Assert.Equal(0, calls);
        Assert.Equal(position, audio.FramePosition);
        Assert.Equal(new DecodedMediaTrackSelection("video:0", null), decoder.Selection);
    }

    /// <summary>Identity cancellation drains its admitted callback before releasing input and never faults the pending PCM frame.</summary>
    /// <param name="dispose">Whether source disposal cancels the callback instead of the original request token.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IdentityWorkDrainsBeforeRetirementAndCancellationKeepsPcmUsable(bool dispose)
    {
        var token = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var input = new WavePassThroughTestStream(new MemoryStream(Pcm(), writable: false));
        await using var audio = new Vid1PreparedAudio(1000, 2, async cancellationToken =>
        {
            using var registration = cancellationToken.Register(() => cancellationObserved.TrySetResult());
            entered.TrySetResult();
            await release.Task.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return [1, 2, 3];
        });
        await PrepareAsync(audio, () => input, token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var bytesRead = input.BytesRead;
        var identity = ReadIdentityAsync(audio, cancellation.Token);
        Task? retiring = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            if (dispose)
            {
                retiring = audio.DisposeAsync().AsTask();
            }
            else
            {
                await cancellation.CancelAsync();
            }
            // DisposeAsync closes admission before its asynchronous retirement cancels active operations.
            await cancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            if (retiring is not null)
            {
                Assert.False(retiring.IsCompleted);
            }
            Assert.False(identity.IsCompleted);
            Assert.False(input.Closed);
            Assert.Equal(bytesRead, input.BytesRead);
            Assert.Equal(0, audio.FramePosition);
        }
        finally
        {
            release.TrySetResult();
        }
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => identity);
        if (dispose)
        {
            Assert.NotNull(retiring);
            await retiring.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.True(input.Closed);
        }
        else
        {
            Assert.Equal(cancellation.Token, failure.CancellationToken);
            Assert.NotNull(await audio.GetAnalysisIdentityAsync(token));
            var first = new float[2];
            Assert.Equal(2, await audio.ReadAsync(first, token));
            Assert.Equal(FirstStereoFrame, first);
            Assert.Equal(1, audio.FramePosition);
            Assert.Equal(bytesRead, input.BytesRead);
        }
    }

    /// <summary>Prepares a bounded synthetic PCM stream through the actual source readiness path.</summary>
    /// <param name="audio">The source that owns each returned cursor.</param>
    /// <param name="open">Creates a fresh cursor if the real adapter replays.</param>
    /// <param name="token">The original test token.</param>
    /// <returns>Completion after the first complete frame is ready.</returns>
    private static Task PrepareAsync(Vid1PreparedAudio audio, Func<Stream> open, CancellationToken token) =>
        audio.PrepareAsync(cancellationToken =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var input = open();
            return Task.FromResult<(Stream Output, IAsyncDisposable Owner)>((input, input));
        }, token);

    /// <summary>Constructs the actual VID1 video/audio adapter with existing deterministic codec options.</summary>
    /// <param name="audio">The optional independently owned audio source.</param>
    /// <returns>The real coordinated decoder without invoking FFmpeg.</returns>
    private static Vid1DecodedMediaDecoder Create(ISeekableAudioSource? audio) => new(
        Vid1DecodedMediaTestFixture.Parse(Vid1DecodedMediaTestFixture.IntraVideo(12)), audio,
        options: Vid1PosterOptionsFixture.Options());

    /// <summary>Provides four complete stereo PCM16 frames with independent ramp values.</summary>
    /// <returns>Left equals frame index and right equals its negative.</returns>
    private static byte[] Pcm() => Convert.FromHexString("000000000100FFFF0200FEFF0300FDFF");

    /// <summary>Consumes one identity ValueTask and exposes an ordinary task to assertions and bounded lifetime waits.</summary>
    /// <param name="provider">The prepared source or actual decoder.</param>
    /// <param name="token">The exact request token being tested.</param>
    /// <returns>The single completed identity lookup.</returns>
    private static async Task<AudioWaveformCacheKey?> ReadIdentityAsync(IAudioAnalysisIdentityProvider provider,
        CancellationToken token) => await provider.GetAnalysisIdentityAsync(token).ConfigureAwait(false);

    /// <summary>Wraps an unknown injected PCM source with an untrusted identity declaration to test the real adoption boundary.</summary>
    private sealed class UnknownIdentityAudioSource : ISeekableAudioSource, IAudioAnalysisIdentityProvider
    {
        internal Vid1ObservedAudioSource Observed { get; } = new();
        internal int IdentityReads { get; private set; }
        /// <inheritdoc />
        public int SampleRate => Observed.SampleRate;
        /// <inheritdoc />
        public int Channels => Observed.Channels;
        /// <inheritdoc />
        public long? FrameCount => Observed.FrameCount;
        /// <inheritdoc />
        public long FramePosition => Observed.FramePosition;
        /// <inheritdoc />
        public DecodedMediaSeekKind SeekKind => Observed.SeekKind;
        /// <inheritdoc />
        public ValueTask<int> ReadAsync(Memory<float> samples, CancellationToken cancellationToken = default) =>
            Observed.ReadAsync(samples, cancellationToken);
        /// <inheritdoc />
        public ValueTask<long> SeekAsync(long frameIndex, CancellationToken cancellationToken = default) =>
            Observed.SeekAsync(frameIndex, cancellationToken);
        /// <inheritdoc />
        public ValueTask DisposeAsync() => Observed.DisposeAsync();
        /// <inheritdoc />
        public ValueTask<AudioWaveformCacheKey?> GetAnalysisIdentityAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IdentityReads++;
            return ValueTask.FromResult<AudioWaveformCacheKey?>(new AudioWaveformCacheKey([9, 8, 7]));
        }
    }
}
