using System.Globalization;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Adapts one prepared XA channel to Shared's serialized audio-only decoded-media session.</summary>
/// <remarks>Reads and seeks are serialized by Shared. The decoder owns its input on construction entry unless
/// explicitly borrowed, and retained cleanup failures remain retryable without releasing upstream input owners.
/// Sectored playback admits one fixed four-bit coding; changes in rate or interleaving decline admission.</remarks>
internal sealed class XaDecodedMediaDecoder : IDecodedMediaDecoder, IAudioAnalysisIdentityProvider
{
    private const string RawAnalysisRecipe =
        "nmt-xa-raw-v1;128-byte-groups;stereo-37800;double-history;round-to-even;clamp-s16;float-divide-32768";
    private const string ChannelAnalysisRecipe =
        "nmt-xa-channel-v1;2336-byte-sectors;fixed-four-bit-coding;original-channel;double-history;round-to-even;clamp-s16;float-divide-32768";
    private readonly XaPcmCursor _audio;
    private readonly MediaInputOwner? _inputOwner;
    private bool _faulted;
    private bool _disposed;

    /// <summary>Owns the input on entry and admits one bounded original-channel or raw XA cursor.</summary>
    /// <param name="input">The readable, seekable, immutable zero-based input transferred on entry.</param>
    /// <param name="leaveOpen">Borrows the input instead, including when admission fails.</param>
    /// <param name="cancellationToken">Cancels admission before a playable decoder is returned.</param>
    /// <exception cref="ArgumentNullException">The input is null.</exception>
    /// <exception cref="InvalidDataException">A recognized XA layout is malformed.</exception>
    /// <exception cref="NotSupportedException">The layout, channel count or coding is unsupported.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <remarks>Failed construction retires owned input. If retirement also fails, the original exception retains
    /// this otherwise unpublished decoder under IMediaDecoderProvider.PartialDecoderDataKey solely for disposal retry.</remarks>
    internal XaDecodedMediaDecoder(Stream input, bool leaveOpen = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        _inputOwner = leaveOpen ? null : new MediaInputOwner(input);
        try
        {
            _audio = new XaPcmCursor(input, cancellationToken);
            var trackId = _audio.ChannelNumber is { } channel
                ? "audio:xa:channel:" + channel.ToString(CultureInfo.InvariantCulture)
                : "audio:xa:raw";
            Description = new DecodedMediaDescription(
                [new DecodedMediaTrack(trackId, DecodedMediaKind.Audio, "psx-xa", true,
                    NativeIndex: 0, NativeId: _audio.ChannelNumber?.ToString(CultureInfo.InvariantCulture),
                    Audio: new DecodedAudioFormat(_audio.SampleRate, _audio.Channels))],
                TimeSpan.Zero, MediaSampleTime.FromFrames(_audio.FrameCount, _audio.SampleRate),
                DecodedMediaSeekKind.Replay);
            Selection = new DecodedMediaTrackSelection(null, trackId);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception failure)
        {
            try
            {
                DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            catch (Exception cleanup)
            {
                failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] = this;
                failure.Data["XaDecodedMediaDecoder.CleanupFailure"] = cleanup;
            }
            throw;
        }
    }

    /// <summary>The verified four-bit audio track, exact duration and replay seek policy.</summary>
    public DecodedMediaDescription Description { get; }

    /// <summary>The fixed original-channel track selected by preparation.</summary>
    public DecodedMediaTrackSelection Selection { get; }

    /// <summary>Identifies the admitted managed audio implementation without reading or repositioning its cursor.</summary>
    /// <param name="cancellationToken">Cancels identity publication without changing playback state.</param>
    /// <returns>Complete implementation evidence, or null when bounded runtime identity is unavailable.</returns>
    /// <exception cref="ObjectDisposedException">Input retirement has started.</exception>
    /// <exception cref="OperationCanceledException">The original identity request is canceled.</exception>
    public ValueTask<AudioWaveformCacheKey?> GetAnalysisIdentityAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var identity = ManagedAudioAnalysisIdentity.Create(
                _audio.ChannelNumber is null ? RawAnalysisRecipe : ChannelAnalysisRecipe);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<AudioWaveformCacheKey?>(identity);
        }
        catch (NotSupportedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<AudioWaveformCacheKey?>(null);
        }
    }

    /// <summary>Reports the absence of a video track without allocating a sample.</summary>
    /// <param name="cancellationToken">Cancels the request before reporting EOF.</param>
    /// <returns>Null because this decoder is audio-only.</returns>
    public ValueTask<VideoFrame?> ReadVideoAsync(CancellationToken cancellationToken = default)
    {
        ValidateRead(cancellationToken);
        return ValueTask.FromResult<VideoFrame?>(null);
    }

    /// <summary>Reads bounded complete PCM frames into the session's caller-owned storage.</summary>
    /// <param name="samples">Interleaved float storage aligned to the fixed channel count.</param>
    /// <param name="cancellationToken">Cancels source reads or existing kernel work before returning.</param>
    /// <returns>The actual frame position, complete frame count and original timestamp.</returns>
    /// <exception cref="InvalidOperationException">An interrupted read or seek requires successful repositioning.</exception>
    public ValueTask<DecodedAudioReadResult> ReadAudioAsync(Memory<float> samples,
        CancellationToken cancellationToken = default)
    {
        ValidateRead(cancellationToken);
        try
        {
            return ValueTask.FromResult(_audio.Read(samples.Span, cancellationToken));
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Replays predictor history to the requested complete frame using Shared's sample-time conversion.</summary>
    /// <param name="request">The nonnegative timestamp and unchanged fixed audio selection.</param>
    /// <param name="cancellationToken">Cancels replay before a successful new position is published.</param>
    /// <returns>The actual complete-frame timestamp and unchanged selection.</returns>
    /// <exception cref="NotSupportedException">The request attempts to select another track.</exception>
    /// <exception cref="OperationCanceledException">Replay is canceled; another successful seek is required.</exception>
    public ValueTask<DecodedMediaPosition> SeekAsync(DecodedMediaSeekRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Selection);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThan(request.Position, TimeSpan.Zero);
        if (request.Selection != Selection)
        {
            throw new NotSupportedException("The prepared XA input has one fixed audio track.");
        }
        var frame = request.Position >= Description.Duration!.Value
            ? _audio.FrameCount
            : MediaSampleTime.ToFrame(request.Position, _audio.SampleRate);
        try
        {
            _audio.Seek(frame, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _faulted = false;
            return ValueTask.FromResult(new DecodedMediaPosition(
                MediaSampleTime.FromFrames(_audio.FramePosition, _audio.SampleRate), Selection));
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Closes admission and retires the input, permitting retry of a failed close.</summary>
    /// <returns>The owned input's current retirement attempt, or completion for a borrowed input.</returns>
    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return _inputOwner?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    /// <summary>Checks serialized playback admission without touching any cursor state.</summary>
    /// <param name="cancellationToken">The current request token.</param>
    /// <exception cref="ObjectDisposedException">Input retirement has started.</exception>
    /// <exception cref="InvalidOperationException">A previous interrupted operation requires successful seek recovery.</exception>
    private void ValidateRead(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_faulted)
        {
            throw new InvalidOperationException("Seek the XA decoder after an interrupted read or seek.");
        }
    }
}
