// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Supplies a complete independently indexed PCM timeline to the real PSMF preparation and composition.</summary>
internal sealed class PsmfPlaybackTestDecoder : IDecodedMediaDecoder
{
    private long _nextFrame;

    /// <summary>Creates one selected zero-origin ATRAC decoder with exactly the authored access units' complete PCM capacity.</summary>
    /// <param name="frameCount">The number of decoded complete stereo frames, without inferred presentation trimming.</param>
    internal PsmfPlaybackTestDecoder(int frameCount = 4096)
    {
        FrameCount = frameCount;
        Description = new DecodedMediaDescription([
            new DecodedMediaTrack("stream:0", DecodedMediaKind.Audio, "atrac3p", true,
                NativeIndex: 0, Audio: new DecodedAudioFormat(44_100, 2))
        ], TimeSpan.Zero, MediaSampleTime.FromFrames(frameCount, 44_100), DecodedMediaSeekKind.Replay);
        Selection = new DecodedMediaTrackSelection(null, "stream:0");
    }

    /// <summary>The complete source-decoder capacity rather than a short placeholder audio block.</summary>
    internal int FrameCount { get; }

    /// <summary>The number of actual source-audio reads, including EOF.</summary>
    internal int AudioReads { get; private set; }

    /// <summary>The number of forbidden picture reads reaching this audio-only component.</summary>
    internal int VideoReads { get; private set; }

    /// <summary>The number of real retirement attempts, including deliberate failed attempts.</summary>
    internal int DisposeAttempts { get; private set; }

    /// <summary>The exact selected-audio seeks forwarded to the original zero-origin component.</summary>
    internal List<DecodedMediaSeekRequest> Seeks { get; } = [];

    /// <summary>Optional per-attempt retirement failure or ownership observation.</summary>
    internal Action<int>? Retire { get; set; }

    /// <inheritdoc />
    public DecodedMediaDescription Description { get; set; }

    /// <inheritdoc />
    public DecodedMediaTrackSelection Selection { get; set; }

    /// <summary>Rejects a video request instead of concealing a composition error with an empty picture stream.</summary>
    /// <param name="cancellationToken">Unused because video is never supplied by this fixture.</param>
    /// <returns>No result; picture decoding belongs to the separate H.264 child.</returns>
    public ValueTask<VideoFrame?> ReadVideoAsync(CancellationToken cancellationToken = default)
    {
        VideoReads++;
        throw new InvalidOperationException("The original ATRAC decoder cannot supply a picture.");
    }

    /// <summary>Writes complete frames containing an independent deterministic value for each original sample index and channel.</summary>
    /// <param name="samples">Caller-owned interleaved stereo storage.</param>
    /// <param name="cancellationToken">Cancels before any PCM cursor advancement.</param>
    /// <returns>The actual zero-origin source range, including a complete declared-capacity EOF.</returns>
    public ValueTask<DecodedAudioReadResult> ReadAudioAsync(Memory<float> samples,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AudioReads++;
        var start = _nextFrame;
        var count = checked((int)Math.Min(samples.Length / 2, FrameCount - start));
        var destination = samples.Span;
        for (var frame = 0; frame < count; frame++)
        {
            var value = (start + frame + 1) / 8192f;
            destination[frame * 2] = value;
            destination[frame * 2 + 1] = -value;
        }
        _nextFrame += count;
        return ValueTask.FromResult(new DecodedAudioReadResult(start, count,
            MediaSampleTime.FromFrames(start, 44_100)));
    }

    /// <summary>Repositions the zero-origin PCM cursor once without interpreting the original PSMF presentation clock.</summary>
    /// <param name="request">The original child selection and elapsed PCM position.</param>
    /// <param name="cancellationToken">Cancels before changing the cursor.</param>
    /// <returns>The exact complete-frame boundary selected by the fixture.</returns>
    public ValueTask<DecodedMediaPosition> SeekAsync(DecodedMediaSeekRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Seeks.Add(request);
        Selection = request.Selection;
        _nextFrame = request.Position >= MediaSampleTime.FromFrames(FrameCount, 44_100)
            ? FrameCount : Math.Clamp(MediaSampleTime.ToFrame(request.Position, 44_100), 0, FrameCount);
        return ValueTask.FromResult(new DecodedMediaPosition(MediaSampleTime.FromFrames(_nextFrame, 44_100), Selection));
    }

    /// <summary>Records attempts without taking ownership of the actual OMA file borrowed by the component.</summary>
    /// <returns>Successful retirement unless the deliberate observation callback throws.</returns>
    public ValueTask DisposeAsync()
    {
        DisposeAttempts++;
        Retire?.Invoke(DisposeAttempts);
        return ValueTask.CompletedTask;
    }
}
