// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Supplies independently numbered PCM frames and observable reset, cancellation and retirement boundaries.</summary>
internal sealed class PsmfAudioTestDecoder : IDecodedMediaDecoder, IAudioAnalysisIdentityProvider
{
    /// <summary>Creates one selected ATRAC child whose own timeline deliberately differs from the original PSMF clock.</summary>
    /// <param name="frames">The actual complete decoded extent available from this fixture.</param>
    internal PsmfAudioTestDecoder(long frames)
    {
        Frames = frames;
        Description = new DecodedMediaDescription([
            new DecodedMediaTrack("oma-audio", DecodedMediaKind.Audio, "atrac3p", true,
                Audio: new DecodedAudioFormat(44_100, 2))
        ], TimeSpan.FromSeconds(7), null, DecodedMediaSeekKind.Indexed);
        Selection = new DecodedMediaTrackSelection(null, "oma-audio");
    }

    /// <summary>The fixture's available complete decoded frame extent.</summary>
    internal long Frames { get; set; }

    /// <summary>The next frame emitted by the independently numbered PCM fixture.</summary>
    internal long NextFrame { get; private set; }

    /// <summary>An optional independent short-read boundary.</summary>
    internal int MaximumReadFrames { get; set; } = int.MaxValue;

    /// <summary>The exact caller capacities and integer starts reaching the child, including replay.</summary>
    internal List<(long Start, int Samples)> Reads { get; } = [];

    /// <summary>The exact converted-container selection and origin requested for each reset.</summary>
    internal List<DecodedMediaSeekRequest> Seeks { get; } = [];

    /// <summary>The number of completed or deliberately failed child retirement attempts.</summary>
    internal int DisposeAttempts { get; private set; }

    /// <summary>The optional complete external renderer evidence, independent of transient sample position.</summary>
    internal AudioWaveformCacheKey? Identity { get; set; } = new([1, 2, 3]);

    /// <summary>Optional malformed, failing or asynchronously draining child read behavior.</summary>
    internal Func<Memory<float>, CancellationToken, ValueTask<DecodedAudioReadResult>>? Read { get; set; }

    /// <summary>Optional reset failure, returned-position contradiction or asynchronous drain behavior.</summary>
    internal Func<DecodedMediaSeekRequest, CancellationToken, ValueTask<DecodedMediaPosition>>? Seek { get; set; }

    /// <summary>Optional retirement failure or observation before the stage may be released.</summary>
    internal Action<int>? Retire { get; set; }

    /// <inheritdoc />
    public DecodedMediaDescription Description { get; set; }

    /// <inheritdoc />
    public DecodedMediaTrackSelection Selection { get; set; }

    /// <summary>Reports no video without advancing independently numbered audio.</summary>
    /// <param name="cancellationToken">Cancels before returning.</param>
    /// <returns>No video frame.</returns>
    public ValueTask<VideoFrame?> ReadVideoAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<VideoFrame?>(null);
    }

    /// <summary>Records the actual admitted memory and invokes either ordinary PCM or the authored failure boundary.</summary>
    /// <param name="samples">The exact borrowed interleaved memory admitted by the production adapter.</param>
    /// <param name="cancellationToken">Cancellation forwarded by the production adapter.</param>
    /// <returns>Independent numbered PCM or the deliberate child result.</returns>
    public ValueTask<DecodedAudioReadResult> ReadAudioAsync(Memory<float> samples,
        CancellationToken cancellationToken = default)
    {
        Reads.Add((NextFrame, samples.Length));
        return Read is null ? ReadPcm(samples, cancellationToken) : Read(samples, cancellationToken);
    }

    /// <summary>Writes frame times two plus channel, making continuity observable without any compressed-codec implementation.</summary>
    /// <param name="samples">The exact available interleaved memory.</param>
    /// <param name="cancellationToken">Cancels before touching the independent cursor.</param>
    /// <returns>The actual complete frame extent, with a deliberately irrelevant converted timestamp.</returns>
    internal ValueTask<DecodedAudioReadResult> ReadPcm(Memory<float> samples, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var channels = Description.Tracks[0].Audio!.Channels;
        var frames = (int)Math.Min(Math.Min(samples.Length / channels, MaximumReadFrames), Frames - NextFrame);
        var start = NextFrame;
        for (var frame = 0; frame < frames; frame++)
        {
            for (var channel = 0; channel < channels; channel++)
            {
                samples.Span[frame * channels + channel] = checked((float)((start + frame) * 2 + channel));
            }
        }
        NextFrame += frames;
        return ValueTask.FromResult(new DecodedAudioReadResult(start, frames, TimeSpan.FromSeconds(99)));
    }

    /// <summary>Records the requested reset and only resets its cursor after a successful independently authored result.</summary>
    /// <param name="request">The converted source's requested origin and fixed selection.</param>
    /// <param name="cancellationToken">Cancels reset before or through the authored asynchronous callback.</param>
    /// <returns>The child's chosen actual position and selection.</returns>
    public async ValueTask<DecodedMediaPosition> SeekAsync(DecodedMediaSeekRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Seeks.Add(request);
        var actual = Seek is null ? new DecodedMediaPosition(request.Position, request.Selection)
            : await Seek(request, cancellationToken);
        NextFrame = 0;
        Selection = actual.Selection;
        return actual;
    }

    /// <summary>Returns immutable external evidence without reading or seeking the fixture.</summary>
    /// <param name="cancellationToken">Cancels before returning evidence.</param>
    /// <returns>The authored complete external identity, or its deliberate absence.</returns>
    public ValueTask<AudioWaveformCacheKey?> GetAnalysisIdentityAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Identity);
    }

    /// <summary>Records every attempted child retirement and permits independent failure before prerequisite release.</summary>
    /// <returns>Completed retirement unless the authored callback throws.</returns>
    public ValueTask DisposeAsync()
    {
        DisposeAttempts++;
        Retire?.Invoke(DisposeAttempts);
        return ValueTask.CompletedTask;
    }
}
