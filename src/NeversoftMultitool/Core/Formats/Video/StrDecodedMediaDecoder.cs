using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Adapts the existing STR preview codecs to the shared, coordinated decoded-media timeline.</summary>
/// <remarks>
/// Calls are serialized by the shared session. Video retains one bounded compressed frame at a time;
/// XA retains one normalized sector, its decoded samples and continuous predictor history.
/// The input must remain immutable. Construction transfers stream ownership only on success.
/// </remarks>
internal sealed class StrDecodedMediaDecoder : IDecodedMediaDecoder, IAudioAnalysisIdentityProvider
{
    private const string AnalysisRecipe =
        "nmt-str-xa-v2;lowest-channel-sectors;per-sector-coding;stereo-if-any-sector;continuous-double-history;" +
        "round-to-even;clamp-s16;float-divide-32768";
    private const string VideoTrackId = "video:0";
    private const string AudioTrackId = "audio:0";
    private readonly Stream _input;
    private readonly MediaInputOwner? _inputOwner;
    private readonly StrStreamMetadata _metadata;
    private readonly int _sampleRate = 37800;
    private readonly int _channels = 2;
    private StrStreamReader? _reader;
    private StrPcmCursor? _audio;
    private long _nextVideoFrame;
    private bool _faulted;
    private bool _disposed;

    /// <summary>Scans video and XA metadata without buffering either complete compressed or decoded tracks.</summary>
    /// <param name="input">Readable, seekable immutable input, transferred only after successful construction.</param>
    /// <param name="leaveOpen">Keeps the caller's input open after decoder disposal.</param>
    /// <param name="cancellationToken">Cancels sector scanning and publication after synchronous codec work drains.</param>
    /// <exception cref="InvalidDataException">Recognized input has no complete frames or has malformed XA data.</exception>
    /// <exception cref="NotSupportedException">The input is unrecognized or a decoded video frame exceeds the addressable array size.</exception>
    internal StrDecodedMediaDecoder(Stream input, bool leaveOpen = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        var reader = new StrStreamReader(input, posterProfile: false, cancellationToken);
        if (!reader.IsStrFile(cancellationToken))
        {
            throw new NotSupportedException("Input is not a recognized STR video layout.");
        }
        var metadata = reader.Scan(cancellationToken);
        if (metadata.FrameCount == 0)
        {
            throw new InvalidDataException("Recognized STR input contains no complete video frames.");
        }
        if ((long)metadata.Width * metadata.Height > Array.MaxLength / 4)
        {
            throw new NotSupportedException("STR preview pixels exceed the addressable RGBA array size.");
        }

        TimeSpan duration;
        try
        {
            duration = TimeSpan.FromSeconds(metadata.FrameCount / metadata.FrameRate);
        }
        catch (OverflowException failure)
        {
            throw new InvalidDataException("STR presentation duration cannot be represented.", failure);
        }

        StrPcmCursor? audio = null;
        if (metadata.HasAudio)
        {
            try
            {
                audio = new StrPcmCursor(input, cancellationToken);
                _sampleRate = audio.SampleRate;
                _channels = audio.Channels;
            }
            catch (NotSupportedException)
            {
                // The muxed channel changes sample rate: the video still plays, as the conversion
                // writes it without sound.
            }
        }

        (int Numerator, int Denominator)? nominalFrameRate = metadata.SectorsPerFrame <= int.MaxValue
            ? (150, (int)metadata.SectorsPerFrame)
            : null;
        var tracks = new List<DecodedMediaTrack>
        {
            new(VideoTrackId, DecodedMediaKind.Video, "psx-mdec", true,
                Video: new DecodedVideoFormat(metadata.Width, metadata.Height, metadata.Width, metadata.Height,
                    NominalFrameRate: nominalFrameRate))
        };
        if (audio is not null)
        {
            tracks.Add(new DecodedMediaTrack(AudioTrackId, DecodedMediaKind.Audio, "psx-xa", true,
                Audio: new DecodedAudioFormat(_sampleRate, _channels)));
        }
        cancellationToken.ThrowIfCancellationRequested();
        Description = new DecodedMediaDescription(tracks.AsReadOnly(), TimeSpan.Zero, duration,
            DecodedMediaSeekKind.Replay);
        Selection = new DecodedMediaTrackSelection(VideoTrackId, audio is not null ? AudioTrackId : null);
        _metadata = metadata;
        _audio = audio;
        _reader = reader;
        _input = input;
        _inputOwner = leaveOpen ? null : new MediaInputOwner(input);
    }

    /// <summary>The actual supported video and optional XA soundtrack with their original timing and geometry.</summary>
    public DecodedMediaDescription Description { get; }

    /// <summary>The tracks selected by the last successful coordinated seek.</summary>
    public DecodedMediaTrackSelection Selection { get; private set; }

    /// <summary>Identifies the played channel's XA interpretation without touching either STR cursor.</summary>
    /// <param name="cancellationToken">Cancels identity publication without changing the selected tracks.</param>
    /// <returns>Complete implementation evidence, or null for deselected, absent or unidentifiable audio.</returns>
    /// <exception cref="ObjectDisposedException">Input retirement has started.</exception>
    /// <exception cref="OperationCanceledException">The original identity request is canceled.</exception>
    public ValueTask<AudioWaveformCacheKey?> GetAnalysisIdentityAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (Selection.AudioTrackId is null || _audio is null)
        {
            return ValueTask.FromResult<AudioWaveformCacheKey?>(null);
        }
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

    /// <summary>Decodes the next complete frame using the existing opaque-black recovery, normalized to RGBA8.</summary>
    /// <param name="cancellationToken">Cancels frame assembly and publication after the synchronous MDEC call drains.</param>
    /// <returns>One independently owned pixel array at the legacy presentation timestamp, or null at video EOF.</returns>
    public ValueTask<VideoFrame?> ReadVideoAsync(CancellationToken cancellationToken = default)
    {
        ValidateRead(cancellationToken);
        if (Selection.VideoTrackId is null || _nextVideoFrame >= _metadata.FrameCount)
        {
            return ValueTask.FromResult<VideoFrame?>(null);
        }
        try
        {
            var frame = _reader!.ReadNextFrame(cancellationToken)
                ?? throw new InvalidDataException("STR frames ended before their scanned count.");
            var rgba = StrPreviewFrameDecoder.DecodeBgra8OrBlack(frame.Data, _metadata.Width, _metadata.Height);
            cancellationToken.ThrowIfCancellationRequested();
            for (var pixel = 0; pixel < rgba.Length; pixel += 4)
            {
                if ((pixel & 0xFFFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
                (rgba[pixel], rgba[pixel + 2]) = (rgba[pixel + 2], rgba[pixel]);
            }
            cancellationToken.ThrowIfCancellationRequested();
            var result = new VideoFrame(new DecodedImage(_metadata.Width, _metadata.Height, rgba),
                TimeSpan.FromSeconds(_nextVideoFrame / _metadata.FrameRate),
                TimeSpan.FromSeconds(1.0 / _metadata.FrameRate));
            _nextVideoFrame++;
            return ValueTask.FromResult<VideoFrame?>(result);
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Decodes complete interleaved PCM frames into caller-owned memory with bounded sector storage.</summary>
    /// <param name="samples">A buffer whose length is a multiple of the selected channel count.</param>
    /// <param name="cancellationToken">Cancels reads and decoding; interrupted state requires a successful seek.</param>
    /// <returns>The starting PCM frame, complete frame count and existing sample-rate-derived timestamp.</returns>
    public ValueTask<DecodedAudioReadResult> ReadAudioAsync(Memory<float> samples,
        CancellationToken cancellationToken = default)
    {
        ValidateRead(cancellationToken);
        if (Selection.AudioTrackId is null || _audio is null)
        {
            return ValueTask.FromResult(new DecodedAudioReadResult(0, 0, TimeSpan.Zero));
        }
        if (samples.Length % _channels != 0)
        {
            throw new ArgumentException("The PCM destination must contain complete channel frames.", nameof(samples));
        }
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

    /// <summary>Replays video metadata and XA history with the existing video-floor and complete-PCM-frame ceiling alignment.</summary>
    /// <param name="request">A nonnegative timestamp and supported subset of the source tracks.</param>
    /// <param name="cancellationToken">Cancels metadata and audio replay before publishing the accepted track selection.</param>
    /// <returns>The actual video-aligned timestamp and the accepted track selection.</returns>
    public ValueTask<DecodedMediaPosition> SeekAsync(DecodedMediaSeekRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Selection);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThan(request.Position, TimeSpan.Zero);
        var selection = request.Selection;
        if ((selection.VideoTrackId is not null && selection.VideoTrackId != VideoTrackId) ||
            (selection.AudioTrackId is not null && (selection.AudioTrackId != AudioTrackId || _audio is null)) ||
            (selection.VideoTrackId is null && selection.AudioTrackId is null))
        {
            throw new NotSupportedException("The requested STR track selection is unavailable.");
        }
        var aligned = StrMediaSourceSeekAlignment.AlignFrames(request.Position, _metadata.FrameRate,
            _metadata.FrameCount, _sampleRate, _audio?.FrameCount ?? 0);
        try
        {
            var reader = new StrStreamReader(_input, posterProfile: false, cancellationToken);
            for (long ordinal = 0; ordinal < aligned.FrameIndex; ordinal++)
            {
                if (!reader.SkipNextFrame(cancellationToken))
                {
                    throw new InvalidDataException("STR frames ended before the requested position.");
                }
            }
            _audio?.Seek(aligned.AudioFrame, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _reader = reader;
            _nextVideoFrame = aligned.FrameIndex;
            Selection = selection;
            _faulted = false;
            return ValueTask.FromResult(new DecodedMediaPosition(aligned.ActualPosition, Selection));
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Rejects further reads and releases the owned stream, retaining failed cleanup for an explicit retry.</summary>
    /// <returns>Completion of input retirement; borrowed inputs remain open.</returns>
    public ValueTask DisposeAsync()
    {
        _disposed = true;
        _reader = null;
        _audio = null;
        return _inputOwner?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    /// <summary>Checks the shared serialized-call contract before touching either cursor.</summary>
    /// <param name="cancellationToken">The exact caller cancellation token.</param>
    private void ValidateRead(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_faulted)
        {
            throw new InvalidOperationException("Seek the STR decoder after an interrupted read or seek.");
        }
    }
}
