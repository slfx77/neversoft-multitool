using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Exercises actual VID1 selection and clock alignment with lazy synthetic PCM, without external codecs or native playback.</summary>
public sealed class Vid1DecodedMediaTrackSelectionTests
{
    private static readonly string[] TrackIds = ["audio:0", "audio:1"];
    private static readonly DecodedMediaTrack[] Tracks =
    [
        new("audio:0", DecodedMediaKind.Audio, "vorbis", true, NativeIndex: 0, Audio: new DecodedAudioFormat(1000, 2)),
        new("audio:1", DecodedMediaKind.Audio, "vorbis", true, NativeIndex: 1, Audio: new DecodedAudioFormat(2000, 1))
    ];
    private static readonly DecodedMediaTrack[] IdentityTracks =
    [
        new("audio:0", DecodedMediaKind.Audio, "vorbis", true, NativeIndex: 0, Audio: new DecodedAudioFormat(1000, 2)),
        new("audio:1", DecodedMediaKind.Audio, "vorbis", true, NativeIndex: 1, Audio: new DecodedAudioFormat(1000, 2))
    ];
    private static readonly float[] TrackOneExpectedSamples = [200f / 32768f, 201f / 32768f];
    private static readonly byte[] IdentityPcm = Convert.FromHexString("000000000100FFFF0200FEFF");
    private static readonly byte[] DecoderIdentity = [0x11, 0x22, 0x33];

    /// <summary>Both production video forms advertise all tracks while opening only the default soundtrack at readiness.</summary>
    /// <param name="indexed">Whether the decoder borrows an indexed stream instead of the eager video document.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DefaultTrackIsLazyUntilPrimeAndDoesNotPrepareOtherTracks(bool indexed)
    {
        var token = TestContext.Current.CancellationToken;
        var first = new Vid1ObservedAudioSource();
        var calls = 0;
        await using var owner = new Vid1AudioTrackOwner(TrackIds, (id, received) =>
        {
            Assert.Equal("audio:0", id);
            Assert.Equal(token, received);
            calls++;
            return Task.FromResult<ISeekableAudioSource>(first);
        });
        await using var decoder = Create(owner, Tracks, indexed, token);
        Assert.Equal(0, calls);
        Assert.False(owner.IsReady);
        Assert.Equal(new DecodedMediaTrackSelection("video:0", "audio:0"), decoder.Selection);
        Assert.Equal(DecodedMediaSeekKind.Replay, decoder.Description.SeekKind);
        var secondTrack = Assert.Single(decoder.Description.Tracks, track => track.Id == "audio:1");
        Assert.True(secondTrack.IsSupported);
        Assert.Equal(new DecodedAudioFormat(2000, 1), secondTrack.Audio);

        await decoder.PrimeAsync(token);

        Assert.Equal(1, calls);
        Assert.Equal("audio:0", owner.CurrentTrackId);
        Assert.Equal(0, first.Reads);
        Assert.Equal(0, first.Seeks);
        Assert.Equal(0, first.FramePosition);
        var read = await decoder.ReadAudioAsync(new float[4], token);
        Assert.Equal(0, read.StartFrame);
        Assert.Equal(2, read.FrameCount);
        Assert.Equal(TimeSpan.Zero, read.Timestamp);
        Assert.Equal(1, calls);
    }

    /// <summary>A format-changing track switch drains the old source before opening its replacement and aligns both clocks.</summary>
    /// <param name="indexed">Whether the production decoder uses an indexed compressed source.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchesRateAndChannelsAfterOldSourceRetires(bool indexed)
    {
        var token = TestContext.Current.CancellationToken;
        var first = new Vid1ObservedAudioSource();
        var second = new Vid1ObservedAudioSource { SampleRate = 2000, Channels = 1, FrameCount = 2000 };
        var calls = 0;
        await using var owner = new Vid1AudioTrackOwner(TrackIds, (id, _) =>
        {
            calls++;
            if (id == "audio:1")
            {
                Assert.Equal(1, first.Disposals);
            }
            return Task.FromResult<ISeekableAudioSource>(id == "audio:0" ? first : second);
        });
        await using var decoder = Create(owner, Tracks, indexed, token);
        await decoder.PrimeAsync(token);
        var selected = new DecodedMediaTrackSelection("video:0", "audio:1");

        var actual = await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.FromMilliseconds(100), selected), token);

        Assert.Equal(selected, actual.Selection);
        Assert.Equal(selected, decoder.Selection);
        Assert.Equal(TimeSpan.FromMilliseconds(100), actual.Position);
        Assert.Equal(200, second.LastSeek);
        Assert.Equal(2, calls);
        Assert.Equal("audio:1", owner.CurrentTrackId);
        var samples = new float[2];
        var read = await decoder.ReadAudioAsync(samples, token);
        Assert.Equal(200, read.StartFrame);
        Assert.Equal(2, read.FrameCount);
        Assert.Equal(actual.Position, read.Timestamp);
        Assert.Equal(TrackOneExpectedSamples, samples);
        var video = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
        Assert.Equal(read.Timestamp, video.Timestamp);
        Assert.Equal(1, first.Disposals);
    }

    /// <summary>Video-only selection closes its soundtrack, and re-enabling it prepares a fresh source at the coordinated position.</summary>
    [Fact]
    public async Task VideoOnlyRetiresAudioAndReopensItAtTheRequestedTime()
    {
        var token = TestContext.Current.CancellationToken;
        var first = new Vid1ObservedAudioSource();
        var reopened = new Vid1ObservedAudioSource();
        var calls = 0;
        await using var owner = new Vid1AudioTrackOwner(TrackIds, (id, _) =>
        {
            Assert.Equal("audio:0", id);
            calls++;
            if (calls > 1)
            {
                Assert.Equal(1, first.Disposals);
            }
            return Task.FromResult<ISeekableAudioSource>(calls == 1 ? first : reopened);
        });
        await using var decoder = Create(owner, Tracks, false, token);
        await decoder.PrimeAsync(token);

        var muted = new DecodedMediaTrackSelection("video:0", null);
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.FromMilliseconds(100), muted), token);

        Assert.Equal(muted, decoder.Selection);
        Assert.Equal(1, first.Disposals);
        Assert.False(owner.IsReady);
        Assert.Equal(0, (await decoder.ReadAudioAsync(new float[4], token)).FrameCount);
        Assert.Null(await decoder.GetAnalysisIdentityAsync(token));
        Assert.Equal(1, calls);
        var selected = new DecodedMediaTrackSelection("video:0", "audio:0");
        var actual = await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.FromMilliseconds(200), selected), token);
        Assert.Equal(selected, decoder.Selection);
        Assert.Equal(TimeSpan.FromMilliseconds(200), actual.Position);
        Assert.Equal(200, reopened.LastSeek);
        Assert.Equal(2, calls);
        Assert.Equal(200, (await decoder.ReadAudioAsync(new float[4], token)).StartFrame);
    }

    /// <summary>A failed retirement or factory cannot publish selection or readable samples; an explicit seek can recover.</summary>
    /// <param name="retirementFailure">Whether failure occurs before the factory can reuse the old track's cursor.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedSwitchKeepsPriorSelectionAndRequiresSuccessfulSeek(bool retirementFailure)
    {
        var token = TestContext.Current.CancellationToken;
        var first = new Vid1ObservedAudioSource { DisposeFailuresRemaining = retirementFailure ? 1 : 0 };
        var second = new Vid1ObservedAudioSource { SampleRate = 2000, Channels = 1, FrameCount = 2000 };
        var factoryFailure = new IOException("Synthetic selected-track preparation failure.");
        var alternateCalls = 0;
        await using var owner = new Vid1AudioTrackOwner(TrackIds, (id, _) =>
        {
            if (id == "audio:0")
            {
                return Task.FromResult<ISeekableAudioSource>(first);
            }
            alternateCalls++;
            if (!retirementFailure && alternateCalls == 1)
            {
                throw factoryFailure;
            }
            Assert.Equal(retirementFailure ? 2 : 1, first.Disposals);
            return Task.FromResult<ISeekableAudioSource>(second);
        });
        await using var decoder = Create(owner, Tracks, false, token);
        await decoder.PrimeAsync(token);
        var previous = decoder.Selection;
        var selected = new DecodedMediaTrackSelection("video:0", "audio:1");
        var request = new DecodedMediaSeekRequest(TimeSpan.FromMilliseconds(100), selected);

        var failure = await Assert.ThrowsAsync<IOException>(async () => await decoder.SeekAsync(request, token));

        Assert.Same(retirementFailure ? first.DisposeFailure : factoryFailure, failure);
        Assert.Equal(previous, decoder.Selection);
        Assert.False(owner.IsReady);
        Assert.Equal(retirementFailure ? 0 : 1, alternateCalls);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await decoder.ReadAudioAsync(new float[2], token));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await decoder.ReadVideoAsync(token));
        Assert.Null(await decoder.GetAnalysisIdentityAsync(token));

        var actual = await decoder.SeekAsync(request, token);

        Assert.Equal(selected, decoder.Selection);
        Assert.Equal(selected, actual.Selection);
        Assert.Equal(TimeSpan.FromMilliseconds(100), actual.Position);
        Assert.Equal(retirementFailure ? 1 : 2, alternateCalls);
        Assert.Equal(200, (await decoder.ReadAudioAsync(new float[2], token)).StartFrame);
    }

    /// <summary>Unknown audio or video identities fail before selection, retirement, factories or decoder fault state change.</summary>
    [Fact]
    public async Task UnknownTrackIsRejectedBeforeChangingTheActiveSource()
    {
        var token = TestContext.Current.CancellationToken;
        var first = new Vid1ObservedAudioSource();
        var calls = 0;
        await using var owner = new Vid1AudioTrackOwner(TrackIds, (_, _) =>
        {
            calls++;
            return Task.FromResult<ISeekableAudioSource>(first);
        });
        await using var decoder = Create(owner, Tracks, false, token);
        await decoder.PrimeAsync(token);
        var selected = decoder.Selection;

        await Assert.ThrowsAsync<NotSupportedException>(async () => await decoder.SeekAsync(
            new DecodedMediaSeekRequest(TimeSpan.Zero, new DecodedMediaTrackSelection("video:0", "audio:2")), token));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await decoder.SeekAsync(
            new DecodedMediaSeekRequest(TimeSpan.Zero, new DecodedMediaTrackSelection("video:1", "audio:1")), token));

        Assert.Equal(selected, decoder.Selection);
        Assert.Equal("audio:0", owner.CurrentTrackId);
        Assert.Same(first, owner.Current);
        Assert.Equal(0, first.Disposals);
        Assert.Equal(1, calls);
        Assert.Equal(2, (await decoder.ReadAudioAsync(new float[4], token)).FrameCount);
        Assert.NotNull(await decoder.ReadVideoAsync(token));
    }

    /// <summary>Advertised native formats cannot silently change when an audio factory returns a different rate or channel count.</summary>
    /// <param name="sampleRate">The returned source rate, which must match the second track's 2000 Hz declaration.</param>
    /// <param name="channels">The returned channel count, which must match the second track's mono declaration.</param>
    [Theory]
    [InlineData(1000, 1)]
    [InlineData(2000, 2)]
    public async Task DeclaredFormatMismatchFaultsWithoutPublishingTheNewSelection(int sampleRate, int channels)
    {
        var token = TestContext.Current.CancellationToken;
        var first = new Vid1ObservedAudioSource();
        var invalid = new Vid1ObservedAudioSource { SampleRate = sampleRate, Channels = channels, FrameCount = 2000 };
        var recovered = new Vid1ObservedAudioSource();
        var firstCalls = 0;
        await using var owner = new Vid1AudioTrackOwner(TrackIds, (id, _) =>
        {
            if (id == "audio:1")
            {
                return Task.FromResult<ISeekableAudioSource>(invalid);
            }
            firstCalls++;
            return Task.FromResult<ISeekableAudioSource>(firstCalls == 1 ? first : recovered);
        });
        await using var decoder = Create(owner, Tracks, false, token);
        await decoder.PrimeAsync(token);
        var previous = decoder.Selection;

        var failure = await Assert.ThrowsAsync<InvalidDataException>(async () => await decoder.SeekAsync(
            new DecodedMediaSeekRequest(TimeSpan.Zero, new DecodedMediaTrackSelection("video:0", "audio:1")), token));

        Assert.Contains("declared track format", failure.Message, StringComparison.Ordinal);
        Assert.Equal(previous, decoder.Selection);
        Assert.Equal(0, invalid.Reads);
        Assert.Equal(0, invalid.Seeks);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await decoder.ReadAudioAsync(new float[4], token));
        Assert.Null(await decoder.GetAnalysisIdentityAsync(token));
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, previous), token);
        Assert.Equal(1, invalid.Disposals);
        Assert.Equal(previous, decoder.Selection);
        Assert.Equal(2, (await decoder.ReadAudioAsync(new float[4], token)).FrameCount);
    }

    /// <summary>Same-format soundtrack changes invalidate waveform identity by source ordinal while returning to a track restores its identity.</summary>
    [Fact]
    public async Task WaveformIdentityIncludesSelectedTrackIndexAndSurvivesReopen()
    {
        var token = TestContext.Current.CancellationToken;
        await using var owner = new Vid1AudioTrackOwner(TrackIds,
            (id, preparationToken) => PrepareIdentifiedAudioAsync(id == "audio:0" ? 0 : 1, preparationToken));
        await using var decoder = Create(owner, IdentityTracks, false, token);
        await decoder.PrimeAsync(token);
        var first = await decoder.GetAnalysisIdentityAsync(token);
        Assert.NotNull(first);
        Assert.Equal(0, Assert.IsType<Vid1PreparedAudio>(owner.Current).FramePosition);

        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero,
            new DecodedMediaTrackSelection("video:0", "audio:1")), token);
        var second = await decoder.GetAnalysisIdentityAsync(token);
        Assert.NotNull(second);
        Assert.NotEqual(first, second);
        Assert.Equal(0, Assert.IsType<Vid1PreparedAudio>(owner.Current).FramePosition);

        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero,
            new DecodedMediaTrackSelection("video:0", "audio:0")), token);
        Assert.Equal(first, await decoder.GetAnalysisIdentityAsync(token));
        Assert.Equal(0, Assert.IsType<Vid1PreparedAudio>(owner.Current).FramePosition);
    }

    /// <summary>Constructs either production VID1 adapter with the same existing synthetic compressed frame sequence.</summary>
    /// <param name="owner">The lazy PCM owner transferred after successful decoder construction.</param>
    /// <param name="tracks">Declared supported soundtrack formats.</param>
    /// <param name="indexed">Whether to retain an indexed compressed input stream.</param>
    /// <param name="token">Cancels indexed header census.</param>
    /// <returns>The owning production decoder, with any indexed stream released after its codec and audio owners.</returns>
    private static Vid1DecodedMediaDecoder Create(Vid1AudioTrackOwner owner, IReadOnlyList<DecodedMediaTrack> tracks,
        bool indexed, CancellationToken token)
    {
        var bytes = Vid1DecodedMediaTestFixture.IntraVideo();
        if (!indexed)
        {
            return new Vid1DecodedMediaDecoder(Vid1DecodedMediaTestFixture.Parse(bytes), owner, tracks,
                options: Vid1PosterOptionsFixture.Options());
        }
        var input = new MemoryStream(bytes, writable: false);
        try
        {
            var source = Vid1VideoStream.Open(input, "atvi.vid", token);
            return new Vid1DecodedMediaDecoder(source, owner, tracks, input,
                options: Vid1PosterOptionsFixture.Options());
        }
        catch
        {
            input.Dispose();
            throw;
        }
    }

    /// <summary>Prepares only a few synthetic PCM frames while reusing one fixed external-decoder identity for every track.</summary>
    /// <param name="trackIndex">The exact original source ordinal included in the production waveform recipe.</param>
    /// <param name="token">Cancels bounded first-frame preparation.</param>
    /// <returns>The owning prepared source without invoking an external executable.</returns>
    private static async Task<ISeekableAudioSource> PrepareIdentifiedAudioAsync(int trackIndex, CancellationToken token)
    {
        var audio = new Vid1PreparedAudio(1000, 2, ReadDecoderIdentityAsync, trackIndex);
        try
        {
            await audio.PrepareAsync(cancellationToken =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var stream = new MemoryStream(IdentityPcm, writable: false);
                return Task.FromResult<(Stream Output, IAsyncDisposable Owner)>((stream, stream));
            }, token);
            return audio;
        }
        catch
        {
            await audio.DisposeAsync();
            throw;
        }
    }

    /// <summary>Returns fixed analytical decoder evidence without consuming PCM or changing a track cursor.</summary>
    /// <param name="token">Cancels identity lookup before publication.</param>
    /// <returns>The same borrowed fingerprint for both synthetic soundtracks.</returns>
    private static ValueTask<byte[]?> ReadDecoderIdentityAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return ValueTask.FromResult<byte[]?>(DecoderIdentity);
    }
}
