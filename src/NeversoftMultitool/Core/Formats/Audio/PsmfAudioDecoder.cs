// SPDX-License-Identifier: 0BSD

using System.Globalization;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Maps sequential decoded ATRAC samples onto their qualified original PSMF clock.</summary>
/// <remarks>Shared serializes reads and seeks. The existing owning decoder retires the audio child before its
/// compressed preparation; this adapter adds neither a playback clock nor a decoded sample queue.</remarks>
internal sealed class PsmfAudioDecoder : IDecodedMediaDecoder, IAudioAnalysisIdentityProvider
{
    private const int ReplayFrames = 4096;
    private readonly OwnedMediaDecoder _decoder;
    private readonly PsmfAudioClock _clock;
    private readonly DecodedMediaTrackSelection _childSelection;
    private readonly TimeSpan _childOrigin;
    private readonly int _channels;
    private readonly string _identityRecipe;
    private float[]? _replay;
    private long _nextFrame;
    private bool _ready = true;
    private bool _closing;

    /// <summary>Validates the original occurrence and the sole selected ATRAC child before adopting either owner.</summary>
    /// <param name="audioChild">The admitted OMA decoder, initially positioned at decoded frame zero.</param>
    /// <param name="clock">The qualified mapping of original ATRAC frames and source presentation anchors.</param>
    /// <param name="originalTrack">The supported original private audio occurrence, preserving its source identity.</param>
    /// <param name="preparation">The exact generated OMA owner borrowed by the audio child.</param>
    /// <exception cref="ArgumentException">The selected occurrence, clock or actual child format is inconsistent.</exception>
    internal PsmfAudioDecoder(IDecodedMediaDecoder audioChild, PsmfAudioClock clock,
        DecodedMediaTrack originalTrack, PsmfPreparedAudio preparation)
    {
        ArgumentNullException.ThrowIfNull(audioChild);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(originalTrack);
        ArgumentNullException.ThrowIfNull(preparation);
        var metadata = clock.Metadata;
        var nativeId = string.Create(CultureInfo.InvariantCulture, $"0x{metadata.PrivateStreamId:X2}");
        if (!metadata.HasAudio || metadata.SampleRate <= 0 || metadata.Channels is < 1 or > 32 ||
            clock.TotalFrames <= 0 || preparation.Metadata != metadata ||
            originalTrack.Id != $"psmf-private:{nativeId}" || originalTrack.NativeId != nativeId ||
            !IsMatchingAudio(originalTrack, metadata))
        {
            throw new ArgumentException("The original PSMF audio occurrence must match its clock and preparation.",
                nameof(originalTrack));
        }
        var description = audioChild.Description;
        var selection = audioChild.Selection;
        if (description.Tracks.Count != 1 || !IsMatchingAudio(description.Tracks[0], metadata) ||
            selection.VideoTrackId is not null || selection.AudioTrackId != description.Tracks[0].Id ||
            string.IsNullOrWhiteSpace(selection.AudioTrackId) ||
            description.SeekKind is not (DecodedMediaSeekKind.None or DecodedMediaSeekKind.Replay or
                DecodedMediaSeekKind.Indexed))
        {
            throw new ArgumentException("The prepared PSMF input requires one selected matching ATRAC3+ audio decoder.",
                nameof(audioChild));
        }
        _clock = clock;
        _channels = metadata.Channels;
        _childSelection = selection;
        _childOrigin = description.TimelineOrigin;
        Selection = new DecodedMediaTrackSelection(null, originalTrack.Id);
        var origin = clock.Timestamp(0);
        Description = new DecodedMediaDescription([originalTrack], origin, clock.Timestamp(clock.TotalFrames) - origin,
            description.SeekKind == DecodedMediaSeekKind.None ? DecodedMediaSeekKind.None : DecodedMediaSeekKind.Replay);
        _identityRecipe = string.Create(CultureInfo.InvariantCulture,
            $"PsmfAudioDecoder.v1|{clock.Identity}|{originalTrack.Id}|atrac3p|{metadata.SampleRate}|{_channels}|{clock.TotalFrames}|replay-from-zero|no-trim");
        _decoder = new OwnedMediaDecoder(audioChild, preparation);
    }

    /// <summary>The original audio occurrence with its complete mapped origin and encoded-sample endpoint.</summary>
    public DecodedMediaDescription Description { get; }

    /// <summary>The original fixed private audio selection, independent of the OMA child's track identifier.</summary>
    public DecodedMediaTrackSelection Selection { get; }

    /// <summary>Reports the absence of video without consuming audio.</summary>
    /// <param name="cancellationToken">Cancels before returning the absent frame.</param>
    /// <returns>No video frame.</returns>
    public ValueTask<VideoFrame?> ReadVideoAsync(CancellationToken cancellationToken = default)
    {
        VerifyReady(cancellationToken);
        return ValueTask.FromResult<VideoFrame?>(null);
    }

    /// <summary>Reads caller-owned complete PCM frames without crossing the next original clock anchor.</summary>
    /// <param name="samples">Nonempty caller-owned interleaved storage aligned to the original channel count.</param>
    /// <param name="cancellationToken">Cancels child decoding and returns only after that child call drains.</param>
    /// <returns>The unchanged decoded frame range with its original source-clock timestamp.</returns>
    /// <exception cref="InvalidDataException">The child changes its cursor, exceeds the buffer or ends before the declared extent.</exception>
    public async ValueTask<DecodedAudioReadResult> ReadAudioAsync(Memory<float> samples,
        CancellationToken cancellationToken = default)
    {
        VerifyReady(cancellationToken);
        if (samples.IsEmpty || samples.Length % _channels != 0)
        {
            throw new ArgumentException("The PSMF audio buffer must contain complete nonempty frames.", nameof(samples));
        }
        var start = _nextFrame;
        var maximum = _clock.FramesToNextAnchor(start, samples.Length / _channels);
        if (maximum == 0)
        {
            return new DecodedAudioReadResult(start, 0, _clock.Timestamp(start));
        }
        _ready = false;
        var read = await ReadChildAsync(samples[..checked(maximum * _channels)], start, maximum,
            cancellationToken).ConfigureAwait(false);
        _nextFrame = checked(start + read.FrameCount);
        _ready = true;
        return new DecodedAudioReadResult(start, read.FrameCount, _clock.Timestamp(start));
    }

    /// <summary>Resets to the child's own origin and replays the complete coded prefix in fixed frame windows.</summary>
    /// <param name="request">The original fixed selection and requested source-clock position.</param>
    /// <param name="cancellationToken">Cancels reset or replay; child work drains before cancellation is propagated.</param>
    /// <returns>The first complete decoded sample at or after the request, clamped to the source extent.</returns>
    /// <exception cref="InvalidOperationException">An interrupted seek must complete successfully before another read.</exception>
    /// <exception cref="InvalidDataException">The child cannot reset to frame zero or returns a malformed replay range.</exception>
    public async ValueTask<DecodedMediaPosition> SeekAsync(DecodedMediaSeekRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(_closing, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Selection != Selection)
        {
            throw new NotSupportedException("The PSMF audio decoder has one fixed original audio selection.");
        }
        if (Description.SeekKind == DecodedMediaSeekKind.None)
        {
            throw new NotSupportedException("The prepared PSMF audio decoder cannot replay from its origin.");
        }
        var target = _clock.FrameAtOrAfter(request.Position);
        _ready = false;
        var reset = await _decoder.SeekAsync(new DecodedMediaSeekRequest(_childOrigin, _childSelection),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (reset.Selection != _childSelection || reset.Position != _childOrigin)
        {
            throw new InvalidDataException("The prepared PSMF audio decoder did not reset to its decoded origin.");
        }
        long frame = 0;
        while (frame < target)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _replay ??= new float[checked(ReplayFrames * _channels)];
            var maximum = (int)Math.Min(ReplayFrames, target - frame);
            var read = await ReadChildAsync(_replay.AsMemory(0, checked(maximum * _channels)), frame, maximum,
                cancellationToken).ConfigureAwait(false);
            frame = checked(frame + read.FrameCount);
        }
        cancellationToken.ThrowIfCancellationRequested();
        _nextFrame = frame;
        _ready = true;
        return new DecodedMediaPosition(_clock.Timestamp(frame), Selection);
    }

    /// <summary>Combines the actual external decoder identity with the invariant original-clock interpretation.</summary>
    /// <param name="cancellationToken">Cancels dependency inspection without reading or repositioning samples.</param>
    /// <returns>A complete identity, or null when the actual external decoder or runtime identity is unavailable.</returns>
    public async ValueTask<AudioWaveformCacheKey?> GetAnalysisIdentityAsync(CancellationToken cancellationToken = default)
    {
        VerifyReady(cancellationToken);
        var external = await _decoder.GetAnalysisIdentityAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (external is null)
        {
            return null;
        }
        try
        {
            var identity = ManagedAudioAnalysisIdentity.Create(_identityRecipe, Convert.FromHexString(external.Digest));
            cancellationToken.ThrowIfCancellationRequested();
            return identity;
        }
        catch (NotSupportedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>Closes admission and delegates retryable child-before-preparation retirement to Shared's actual owner.</summary>
    /// <returns>The existing ordered retirement attempt, retaining prerequisites after any failed step.</returns>
    public ValueTask DisposeAsync()
    {
        _closing = true;
        _replay = null;
        return _decoder.DisposeAsync();
    }

    /// <summary>Checks the actual supported ATRAC geometry without inferring a codec from a converted filename.</summary>
    /// <param name="track">The original or decoded occurrence being admitted.</param>
    /// <param name="metadata">The validated original frame format.</param>
    /// <returns>Whether the occurrence has exactly the required implemented audio format.</returns>
    private static bool IsMatchingAudio(DecodedMediaTrack track, PsmfAudioProbeResult metadata) =>
        track.Kind == DecodedMediaKind.Audio && track.IsSupported && track.Codec == "atrac3p" && track.Video is null &&
        track.Audio is { } format && format.SampleRate == metadata.SampleRate && format.Channels == metadata.Channels;

    /// <summary>Awaits one child operation and verifies its original integer sample cursor and complete bounded result.</summary>
    /// <param name="samples">Exactly the permitted caller or fixed replay storage.</param>
    /// <param name="start">The next required zero-based decoded frame.</param>
    /// <param name="maximum">The maximum complete frame count admitted to this call.</param>
    /// <param name="cancellationToken">Cancellation checked again after the child operation drains.</param>
    /// <returns>The actual nonempty contiguous range, without trusting the converted container timestamp.</returns>
    private async ValueTask<DecodedAudioReadResult> ReadChildAsync(Memory<float> samples, long start, int maximum,
        CancellationToken cancellationToken)
    {
        var read = await _decoder.ReadAudioAsync(samples, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (_decoder.Selection != _childSelection || read.StartFrame != start || read.FrameCount <= 0 ||
            read.FrameCount > maximum || read.FrameCount > _clock.TotalFrames - start)
        {
            throw new InvalidDataException("The prepared PSMF audio decoder returned an invalid or premature frame range.");
        }
        return read;
    }

    /// <summary>Rejects closed, canceled or incompletely repositioned work before touching either retained owner.</summary>
    /// <param name="cancellationToken">The current caller's cancellation.</param>
    private void VerifyReady(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_closing, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_ready)
        {
            throw new InvalidOperationException("A complete PSMF audio seek is required before reading again.");
        }
    }
}
