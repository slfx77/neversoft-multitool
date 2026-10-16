// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Supplies a borrowed mutable video buffer and observable seek and retirement boundaries to the real PSS composition.</summary>
internal sealed class PssPlaybackTestDecoder : IDecodedMediaDecoder
{
    private readonly byte[] _pixels = [0, 2, 3, 255];
    private int _nextFrame;

    /// <summary>Creates an independently timestamped selected MPEG picture stream with no decoded soundtrack.</summary>
    /// <param name="origin">The actual first presentation timestamp, deliberately independent of PES fixture clocks.</param>
    internal PssPlaybackTestDecoder(TimeSpan? origin = null)
    {
        Origin = origin ?? TimeSpan.FromSeconds(7);
        Description = new DecodedMediaDescription([
            new DecodedMediaTrack("picture", DecodedMediaKind.Video, "mpeg2video", true,
                NativeId: "0x1e0", Video: new DecodedVideoFormat(1, 1, 1, 1))
        ], Origin, TimeSpan.FromSeconds(1), DecodedMediaSeekKind.Replay);
        Selection = new DecodedMediaTrackSelection("picture", null);
    }

    /// <summary>The actual first decoded-picture timestamp.</summary>
    internal TimeSpan Origin { get; }

    /// <summary>The fixed duration used by this small video fixture, independent of audio sample rate.</summary>
    internal TimeSpan FrameDuration { get; set; } = TimeSpan.FromMilliseconds(1);

    /// <summary>The number of complete frames returned before end of video.</summary>
    internal int FrameCount { get; set; } = 4;

    /// <summary>The total picture calls, including explicit end-of-stream reads.</summary>
    internal int VideoReads { get; private set; }

    /// <summary>The number of forbidden audio calls reaching the video-only factory result.</summary>
    internal int AudioReads { get; private set; }

    /// <summary>The number of decoder close attempts, including a caller-authored failed attempt.</summary>
    internal int DisposeAttempts { get; private set; }

    /// <summary>The coordinated video selection and source position requested by the composition.</summary>
    internal List<DecodedMediaSeekRequest> Seeks { get; } = [];

    /// <summary>Optional frame production or cancellation behavior for admission failure cases.</summary>
    internal Func<CancellationToken, ValueTask<VideoFrame?>>? VideoRead { get; set; }

    /// <summary>Optional actual video seek alignment and failure behavior.</summary>
    internal Func<DecodedMediaSeekRequest, CancellationToken, ValueTask<DecodedMediaPosition>>? Seek { get; set; }

    /// <summary>Optional per-attempt retirement observation or failure.</summary>
    internal Action<int>? Retire { get; set; }

    /// <inheritdoc />
    public DecodedMediaDescription Description { get; set; }

    /// <inheritdoc />
    public DecodedMediaTrackSelection Selection { get; set; }

    /// <summary>Mutates the same borrowed pixel storage only when another complete fixture frame is requested.</summary>
    /// <param name="cancellationToken">Cancels before changing the borrowed buffer.</param>
    /// <returns>The next timestamped frame or an explicit end of the small fixture.</returns>
    public ValueTask<VideoFrame?> ReadVideoAsync(CancellationToken cancellationToken = default)
    {
        VideoReads++;
        cancellationToken.ThrowIfCancellationRequested();
        if (VideoRead is not null)
        {
            return VideoRead(cancellationToken);
        }
        if (_nextFrame == FrameCount)
        {
            return ValueTask.FromResult<VideoFrame?>(null);
        }
        _pixels[0] = checked((byte)(_nextFrame + 1));
        var position = Origin + TimeSpan.FromTicks(checked(FrameDuration.Ticks * _nextFrame++));
        return ValueTask.FromResult<VideoFrame?>(new VideoFrame(new DecodedImage(1, 1, _pixels), position,
            FrameDuration));
    }

    /// <summary>Fails if composition accidentally asks a video-only decoder to supply the private ADS soundtrack.</summary>
    /// <param name="samples">Unused caller-owned PCM storage.</param>
    /// <param name="cancellationToken">Unused because this operation must never reach this fixture.</param>
    /// <returns>No result; private audio must come from the original ADS preparation.</returns>
    public ValueTask<DecodedAudioReadResult> ReadAudioAsync(Memory<float> samples,
        CancellationToken cancellationToken = default)
    {
        AudioReads++;
        throw new InvalidOperationException("The video-only provider cannot decode private ADS audio.");
    }

    /// <summary>Records selected-video-only seeks and resets borrowed frame production to the actual aligned position.</summary>
    /// <param name="request">The video seek forwarded by the owning composition.</param>
    /// <param name="cancellationToken">Cancels before repositioning the fixture.</param>
    /// <returns>The independently chosen actual picture alignment.</returns>
    public async ValueTask<DecodedMediaPosition> SeekAsync(DecodedMediaSeekRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Seeks.Add(request);
        var result = Seek is null
            ? new DecodedMediaPosition(request.Position, request.Selection)
            : await Seek(request, cancellationToken);
        Selection = result.Selection;
        _nextFrame = checked((int)Math.Clamp((result.Position - Origin).Ticks / FrameDuration.Ticks, 0, FrameCount));
        return result;
    }

    /// <summary>Records exact disposal attempts without implicitly retiring the provider's borrowed prepared file.</summary>
    /// <returns>Successful release unless a deliberate failure callback throws.</returns>
    public ValueTask DisposeAsync()
    {
        DisposeAttempts++;
        Retire?.Invoke(DisposeAttempts);
        return ValueTask.CompletedTask;
    }
}
