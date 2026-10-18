using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Adapts the existing VAGp mono interpretation to Shared's serialized native playback and independent analysis owners.</summary>
/// <remarks>The input transfers on constructor entry unless borrowed. Duration remains unknown until independent Shared
/// timeline analysis completes; native transport seeking is unavailable until that measured duration is published.</remarks>
internal sealed class VagDecodedMediaDecoder : IDecodedMediaDecoder, IAudioAnalysisIdentityProvider
{
    private const string TrackId = "audio:vagp:0";
    private const string AnalysisRecipe = "nmt-vagp-legacy-mono-v1;48-byte-header;16-byte-block;28-samples;inclusive-first-end;ignore-partial-tail;integer-spu-history;float-divide-32768";
    private readonly VagPcmCursor _audio;
    private readonly MediaInputOwner? _inputOwner;
    private bool _faulted;
    private bool _disposed;

    /// <summary>Owns or borrows the input and admits its fixed legacy header without preparing complete PCM or a WAV file.</summary>
    /// <param name="input">The immutable zero-based encoded input transferred on entry.</param>
    /// <param name="leaveOpen">Whether input ownership remains with the caller, including failed construction.</param>
    /// <param name="cancellationToken">Cancels header admission while preserving the original token.</param>
    /// <exception cref="ArgumentException">The input cannot be read and sought.</exception>
    /// <exception cref="NotSupportedException">The input requires an existing raw, stereo, KVAG or large-output fallback.</exception>
    /// <exception cref="InvalidDataException">A parsed header declares an incomplete original payload.</exception>
    /// <exception cref="IOException">Input reads or retirement fail.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <remarks>Failed input retirement retains this unpublished decoder under PartialDecoderDataKey solely for disposal retry.</remarks>
    internal VagDecodedMediaDecoder(Stream input, bool leaveOpen = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        _inputOwner = leaveOpen ? null : new MediaInputOwner(input);
        try
        {
            _audio = new VagPcmCursor(input, cancellationToken);
            Description = new DecodedMediaDescription(
                [new DecodedMediaTrack(TrackId, DecodedMediaKind.Audio, "psx-spu-adpcm", true,
                    NativeIndex: 0, Audio: new DecodedAudioFormat(_audio.SampleRate, 1))],
                TimeSpan.Zero, null, DecodedMediaSeekKind.Replay);
            Selection = new DecodedMediaTrackSelection(null, TrackId);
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
                failure.Data["VagDecodedMediaDecoder.CleanupFailure"] = cleanup;
            }
            throw;
        }
    }

    /// <summary>The one legacy mono track, exact rate, zero origin and replay capability; duration requires independent measurement.</summary>
    public DecodedMediaDescription Description { get; }

    /// <summary>The fixed original audio occurrence; it cannot be silently deselected or replaced.</summary>
    public DecodedMediaTrackSelection Selection { get; }

    /// <summary>Identifies the exact managed PCM recipe without consuming playback samples or reading the source.</summary>
    /// <param name="cancellationToken">Cancels identity publication before or after bounded implementation lookup.</param>
    /// <returns>The current managed implementation identity, or null only when runtime identity evidence is unavailable.</returns>
    /// <exception cref="ObjectDisposedException">Decoder retirement has started.</exception>
    /// <exception cref="OperationCanceledException">The original request was canceled.</exception>
    public ValueTask<AudioWaveformCacheKey?> GetAnalysisIdentityAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var identity = ManagedAudioAnalysisIdentity.Create(AnalysisRecipe);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<AudioWaveformCacheKey?>(identity);
        }
        catch (NotSupportedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<AudioWaveformCacheKey?>(null);
        }
    }

    /// <summary>Reports the absence of video without introducing another playback clock or frame producer.</summary>
    /// <param name="cancellationToken">Cancels the request before reporting EOF.</param>
    /// <returns>Null because this decoder has only one audio track.</returns>
    public ValueTask<VideoFrame?> ReadVideoAsync(CancellationToken cancellationToken = default)
    {
        ValidateRead(cancellationToken);
        return ValueTask.FromResult<VideoFrame?>(null);
    }

    /// <summary>Writes bounded complete mono frames into the existing Shared caller-owned PCM window.</summary>
    /// <param name="samples">The writable normalized mono sample destination.</param>
    /// <param name="cancellationToken">Cancels each original bounded read and decode boundary.</param>
    /// <returns>The exact starting frame, written count and source timestamp; zero count denotes EOF.</returns>
    /// <exception cref="InvalidOperationException">A previous interrupted read or seek requires successful repositioning.</exception>
    /// <exception cref="IOException">Original input cannot supply an admitted complete block.</exception>
    /// <exception cref="OperationCanceledException">The original request was canceled after bounded work drained.</exception>
    public ValueTask<DecodedAudioReadResult> ReadAudioAsync(Memory<float> samples, CancellationToken cancellationToken = default)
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

    /// <summary>Replays original predictor history to the exact requested sample or the actual earlier encoded end.</summary>
    /// <param name="request">The nonnegative timestamp and unchanged single-audio-track selection.</param>
    /// <param name="cancellationToken">Cancels obsolete replay before a readable position is published.</param>
    /// <returns>The actual aligned source timestamp and unchanged selection.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The requested timestamp is negative.</exception>
    /// <exception cref="NotSupportedException">The request changes or deselects the fixed audio track.</exception>
    /// <exception cref="IOException">Original input or a replayed complete block cannot be read.</exception>
    /// <exception cref="OperationCanceledException">Replay was canceled; another successful seek is required.</exception>
    public ValueTask<DecodedMediaPosition> SeekAsync(DecodedMediaSeekRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Selection);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThan(request.Position, TimeSpan.Zero);
        if (request.Selection != Selection)
        {
            throw new NotSupportedException("The prepared VAGp input has one fixed legacy mono track.");
        }
        var frame = MediaSampleTime.ToFrame(request.Position, _audio.SampleRate);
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

    /// <summary>Closes decoder admission and retries the same owned input retirement without releasing a borrowed cursor.</summary>
    /// <returns>The retained input owner's current asynchronous close attempt.</returns>
    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return _inputOwner?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    /// <summary>Checks serialized read admission without changing the encoded or predictor position.</summary>
    /// <param name="cancellationToken">The current original request token.</param>
    /// <exception cref="ObjectDisposedException">Input retirement has started.</exception>
    /// <exception cref="InvalidOperationException">An interrupted operation requires a successful seek.</exception>
    /// <exception cref="OperationCanceledException">The original request was canceled.</exception>
    private void ValidateRead(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_faulted)
        {
            throw new InvalidOperationException("Seek the VAGp decoder after an interrupted read or seek.");
        }
    }
}
