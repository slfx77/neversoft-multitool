// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Retains one admitted first frame and the actual PSS audio recipe around Shared's owning decoder.</summary>
/// <remarks>The existing decoded session serializes operations and supplies the playback clock. The private first
/// frame copy is bounded by Shared's frame limit and prevents priming from dropping or exposing borrowed pixels.</remarks>
internal sealed class PssDecodedMediaDecoder : IDecodedMediaDecoder, IAudioAnalysisIdentityProvider,
    IVideoAnalysisIdentityProvider
{
    private readonly string? _audioRecipe;
    private readonly IDecodedMediaDecoder _decoder;
    private VideoFrame? _firstFrame;
    private bool _closing;
    private bool _ready = true;
    private Task? _retirement;

    /// <summary>Copies the first borrowed frame before taking ownership of the completed decoder.</summary>
    /// <param name="decoder">The video or Shared combined decoder already owning all retained prerequisites.</param>
    /// <param name="firstFrame">The actual first source frame, or null for a valid empty video.</param>
    /// <param name="audioRecipe">The original layout, WAV digest and established co-start origin, or null without audio.</param>
    /// <exception cref="InvalidDataException">The first frame contradicts the admitted geometry or frame limit.</exception>
    internal PssDecodedMediaDecoder(IDecodedMediaDecoder decoder, VideoFrame? firstFrame, string? audioRecipe = null)
    {
        ArgumentNullException.ThrowIfNull(decoder);
        if (firstFrame is not null)
        {
            var track = decoder.Description.Tracks.SingleOrDefault(item => item.Id == decoder.Selection.VideoTrackId);
            if (track?.Video is not { } format || firstFrame.Image.Width != format.StoredWidth ||
                firstFrame.Image.Height != format.StoredHeight || firstFrame.Duration <= TimeSpan.Zero ||
                firstFrame.Image.Pixels.Length > new DecodedMediaSessionLimits().MaximumVideoSampleBytes)
            {
                throw new InvalidDataException("The first PSS video frame contradicts its admitted format.");
            }
            _firstFrame = new VideoFrame(new DecodedImage(firstFrame.Image.Width, firstFrame.Image.Height,
                firstFrame.Image.Pixels.ToArray()), firstFrame.Timestamp, firstFrame.Duration);
        }
        _audioRecipe = audioRecipe;
        _decoder = decoder;
    }

    /// <summary>The original selected source identities and Shared presentation timeline.</summary>
    public DecodedMediaDescription Description => _decoder.Description;

    /// <summary>The last pair successfully aligned by the owning Shared decoder.</summary>
    public DecodedMediaTrackSelection Selection => _decoder.Selection;

    /// <summary>Returns the retained actual first frame once before continuing the original video cursor.</summary>
    /// <param name="cancellationToken">Cancels decoding before any pending frame is consumed.</param>
    /// <returns>The original source frame, or actual video EOF.</returns>
    public ValueTask<VideoFrame?> ReadVideoAsync(CancellationToken cancellationToken = default)
    {
        VerifyReady(cancellationToken);
        if (_firstFrame is { } first)
        {
            _firstFrame = null;
            return ValueTask.FromResult<VideoFrame?>(first);
        }
        return _decoder.ReadVideoAsync(cancellationToken);
    }

    /// <summary>Delegates bounded original-order PCM reads to Shared without introducing another clock.</summary>
    /// <param name="samples">Caller-owned complete interleaved sample storage.</param>
    /// <param name="cancellationToken">Cancels source decoding.</param>
    /// <returns>The actual complete frame range on the co-start timeline.</returns>
    public ValueTask<DecodedAudioReadResult> ReadAudioAsync(Memory<float> samples,
        CancellationToken cancellationToken = default)
    {
        VerifyReady(cancellationToken);
        return _decoder.ReadAudioAsync(samples, cancellationToken);
    }

    /// <summary>Discards obsolete priming and publishes only a completely aligned Shared seek result.</summary>
    /// <param name="request">The original timeline position and supported selected occurrences.</param>
    /// <param name="cancellationToken">Cancels the serialized repositioning and drains its child work.</param>
    /// <returns>The actual Shared-aligned position, including complete-frame PCM rounding.</returns>
    public async ValueTask<DecodedMediaPosition> SeekAsync(DecodedMediaSeekRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(_closing, this);
        cancellationToken.ThrowIfCancellationRequested();
        _ready = false;
        _firstFrame = null;
        var actual = await _decoder.SeekAsync(request, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        _ready = true;
        return actual;
    }

    /// <summary>Identifies the actual bounded PCM recipe without consuming audio or its retained first video frame.</summary>
    /// <param name="cancellationToken">Cancels optional identity publication.</param>
    /// <returns>The complete managed recipe identity, or null without selected audio or complete runtime evidence.</returns>
    public ValueTask<AudioWaveformCacheKey?> GetAnalysisIdentityAsync(CancellationToken cancellationToken = default)
    {
        VerifyReady(cancellationToken);
        if (_audioRecipe is null || Selection.AudioTrackId is null)
        {
            return ValueTask.FromResult<AudioWaveformCacheKey?>(null);
        }
        try
        {
            var identity = ManagedAudioAnalysisIdentity.Create(_audioRecipe);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<AudioWaveformCacheKey?>(identity);
        }
        catch (NotSupportedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<AudioWaveformCacheKey?>(null);
        }
    }

    /// <summary>Retains the actual admitted pixel decoder's identity rather than inventing a separate rendering recipe.</summary>
    /// <param name="cancellationToken">Cancels optional dependency inspection.</param>
    /// <returns>The video decoder's identity, or null when that implementation cannot establish one.</returns>
    public ValueTask<ThumbnailCacheKey?> GetVideoAnalysisIdentityAsync(CancellationToken cancellationToken = default)
    {
        VerifyReady(cancellationToken);
        return _decoder is IVideoAnalysisIdentityProvider provider
            ? provider.GetVideoAnalysisIdentityAsync(cancellationToken)
            : ValueTask.FromResult<ThumbnailCacheKey?>(null);
    }

    /// <summary>Rejects new work and delegates complete retryable child and input retirement to existing owners.</summary>
    /// <returns>The current complete retirement attempt, without repeating a successful shutdown.</returns>
    public ValueTask DisposeAsync()
    {
        _closing = true;
        _firstFrame = null;
        if (_retirement is null || _retirement.IsFaulted || _retirement.IsCanceled)
        {
            _retirement = _decoder.DisposeAsync().AsTask();
        }
        return new ValueTask(_retirement);
    }

    /// <summary>Rejects cancellation, closed admission and interrupted repositioning before child access.</summary>
    /// <param name="cancellationToken">The current caller's cancellation.</param>
    private void VerifyReady(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_closing, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_ready)
        {
            throw new InvalidOperationException("A complete PSS seek is required before reading again.");
        }
    }
}
