using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Owns the original VID1 presentation codec, bounded decode-ahead queue and optional selected-track PCM.</summary>
/// <remarks>The shared session serializes calls. Compressed video may be indexed over a retained stream;
/// PCM is read from a bounded seekable source. Video work drains before audio and input prerequisites retire.</remarks>
internal sealed class Vid1DecodedMediaDecoder : IDecodedMediaDecoder, IAudioAnalysisIdentityProvider
{
    private readonly double _frameRate;
    private readonly int _frameCount;
    private readonly Vid1DecodeQueue _queue;
    private readonly MediaInputOwner _owner;
    private ISeekableAudioSource? _audio;
    private readonly Vid1AudioTrackOwner? _audioTracks;
    private int _audioSampleRate;
    private int _audioChannels;
    private int _audioFrameBytes;
    private int _audioBytesPerSecond;
    private long? _audioFrameCount;
    private long _audioFramePosition;
    private bool _disposed;
    private bool _faulted;

    /// <summary>Starts an independently owned presentation cursor; input ownership transfers only after construction succeeds.</summary>
    /// <param name="file">The existing parser's video document, including original filename variant selection.</param>
    /// <param name="audio">The first-track PCM cursor at frame zero, transferred only on successful construction.
    /// Its frame count may remain unknown until a successful read verifies actual decoded EOF.</param>
    /// <param name="unsupportedAudioTracks">Present audio occurrences whose decoder is unavailable.</param>
    /// <param name="inputOwner">The prepared input prerequisite, released only after video and audio retire.</param>
    /// <param name="options">One immutable diagnostic setting snapshot shared across related decoder reopens.</param>
    /// <param name="timeProvider">Clock used only for the existing startup readiness deadline.</param>
    /// <param name="maximumBufferBytes">Output slots plus recovery-image budget, without resizing frames.</param>
    internal Vid1DecodedMediaDecoder(Vid1VideoFile file, ISeekableAudioSource? audio = null,
        IReadOnlyList<DecodedMediaTrack>? unsupportedAudioTracks = null, IAsyncDisposable? inputOwner = null,
        Vid1DecoderOptions? options = null, TimeProvider? timeProvider = null,
        long maximumBufferBytes = 128 * 1024 * 1024)
        : this(GetHeader(file), file.Variant,
            () => new Vid1BgraPresentationFrameProvider(file, enableSeekAnchors: true,
                options: options ?? Vid1DecoderOptions.Capture()),
            audio, unsupportedAudioTracks, inputOwner, timeProvider, maximumBufferBytes)
    {
    }

    /// <summary>Starts bounded video reads over a borrowed indexed source; ownership transfers only after construction succeeds.</summary>
    /// <param name="source">The complete header census and random-access reader over retained compressed input.</param>
    /// <param name="audio">Optional frame-zero PCM; streaming audio discovers its final frame count at verified EOF.</param>
    /// <param name="unsupportedAudioTracks">Present audio occurrences whose decoder is unavailable.</param>
    /// <param name="inputOwner">Owns the borrowed video range and its input prerequisites, released after video and audio retire.</param>
    /// <param name="options">One immutable diagnostic setting snapshot shared across related decoder reopens.</param>
    /// <param name="timeProvider">Clock used only for the existing startup readiness deadline.</param>
    /// <param name="maximumBufferBytes">Output slots plus recovery-image budget, without resizing frames.</param>
    internal Vid1DecodedMediaDecoder(Vid1VideoStream source, ISeekableAudioSource? audio = null,
        IReadOnlyList<DecodedMediaTrack>? unsupportedAudioTracks = null, IAsyncDisposable? inputOwner = null,
        Vid1DecoderOptions? options = null, TimeProvider? timeProvider = null,
        long maximumBufferBytes = 128 * 1024 * 1024)
        : this(source?.Header ?? throw new ArgumentNullException(nameof(source)), source.Variant,
            () => new Vid1BgraPresentationFrameProvider(source.Header, source.ReadFrame, source.GetSeekFrameInfo,
                enableSeekAnchors: true, options: options ?? Vid1DecoderOptions.Capture()),
            audio, unsupportedAudioTracks, inputOwner, timeProvider, maximumBufferBytes)
    {
    }

    /// <summary>Owns lazy audio-track selection alongside an eager video document without preparing every soundtrack.</summary>
    /// <param name="file">The original parsed video and variant.</param>
    /// <param name="audioTracks">One active audio cursor owner; transferred only after successful construction.</param>
    /// <param name="tracks">Supported audio occurrences with their exact decoded formats, in original order.</param>
    /// <param name="inputOwner">Protected input prerequisites retired after both decode paths.</param>
    /// <param name="options">The fixed existing codec settings.</param>
    /// <param name="timeProvider">The existing readiness deadline clock.</param>
    /// <param name="maximumBufferBytes">The existing bounded decoded-frame budget.</param>
    internal Vid1DecodedMediaDecoder(Vid1VideoFile file, Vid1AudioTrackOwner audioTracks,
        IReadOnlyList<DecodedMediaTrack> tracks, IAsyncDisposable? inputOwner = null,
        Vid1DecoderOptions? options = null, TimeProvider? timeProvider = null,
        long maximumBufferBytes = 128 * 1024 * 1024)
        : this(GetHeader(file), file.Variant,
            () => new Vid1BgraPresentationFrameProvider(file, enableSeekAnchors: true,
                options: options ?? Vid1DecoderOptions.Capture()),
            null, null, inputOwner, timeProvider, maximumBufferBytes, (audioTracks, tracks))
    {
    }

    /// <summary>Owns lazy audio-track selection over the existing retained indexed VID1 source.</summary>
    /// <param name="source">The original indexed video and retained source handle.</param>
    /// <param name="audioTracks">One active PCM source owner; transferred only on successful construction.</param>
    /// <param name="tracks">Exact supported audio identities and decoded formats in source order.</param>
    /// <param name="inputOwner">Protected input prerequisites, retired after video and audio.</param>
    /// <param name="options">Fixed existing codec settings.</param>
    /// <param name="timeProvider">The existing readiness deadline clock.</param>
    /// <param name="maximumBufferBytes">The existing bounded decoded-frame budget.</param>
    internal Vid1DecodedMediaDecoder(Vid1VideoStream source, Vid1AudioTrackOwner audioTracks,
        IReadOnlyList<DecodedMediaTrack> tracks, IAsyncDisposable? inputOwner = null,
        Vid1DecoderOptions? options = null, TimeProvider? timeProvider = null,
        long maximumBufferBytes = 128 * 1024 * 1024)
        : this(source?.Header ?? throw new ArgumentNullException(nameof(source)), source.Variant,
            () => new Vid1BgraPresentationFrameProvider(source.Header, source.ReadFrame, source.GetSeekFrameInfo,
                enableSeekAnchors: true, options: options ?? Vid1DecoderOptions.Capture()),
            null, null, inputOwner, timeProvider, maximumBufferBytes, (audioTracks, tracks))
    {
    }

    /// <summary>Validates both track descriptions before allocating codec planes or starting the shared retirement chain.</summary>
    /// <param name="header">Original video dimensions, frame count and rational timing.</param>
    /// <param name="variant">The original filename/container variant classification.</param>
    /// <param name="createProvider">Creates codec state only after every admission check succeeds.</param>
    /// <param name="audio">Optional first-track PCM source transferred on successful construction.</param>
    /// <param name="unsupportedAudioTracks">Distinct unavailable audio occurrences and their reasons.</param>
    /// <param name="inputOwner">Borrowed-input prerequisites retired after both decode paths.</param>
    /// <param name="timeProvider">The existing startup readiness clock.</param>
    /// <param name="maximumBufferBytes">The original decoded-frame allocation budget.</param>
    /// <param name="selectableAudio">Optional lazy audio owner and complete supported occurrence catalog.</param>
    private Vid1DecodedMediaDecoder(Vid1VideoHeader header, Vid1VideoVariant variant,
        Func<Vid1BgraPresentationFrameProvider> createProvider, ISeekableAudioSource? audio,
        IReadOnlyList<DecodedMediaTrack>? unsupportedAudioTracks, IAsyncDisposable? inputOwner,
        TimeProvider? timeProvider, long maximumBufferBytes,
        (Vid1AudioTrackOwner Owner, IReadOnlyList<DecodedMediaTrack> Tracks)? selectableAudio = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(header.FrameCount);
        var frameRate = header.FrameRateDenominator > 0
            ? header.FrameRateNumerator / (double)header.FrameRateDenominator
            : 0;
        if (!double.IsFinite(frameRate) || frameRate <= 0)
        {
            throw new ArgumentException("VID1 playback requires a finite positive frame rate.", nameof(header));
        }
        Vid1DecodeQueue.AdmitFrameBytes(header.Width, header.Height, maximumBufferBytes);
        if (audio is not null)
        {
            CaptureAudioFormat(audio);
        }
        if (selectableAudio is { } selection)
        {
            ArgumentNullException.ThrowIfNull(selection.Owner);
            ArgumentNullException.ThrowIfNull(selection.Tracks);
            if (audio is not null || selection.Tracks.Count == 0)
            {
                throw new ArgumentException("Selectable VID1 audio requires a nonempty catalog and no separate PCM source.", nameof(selectableAudio));
            }
            _audioTracks = selection.Owner;
        }
        var tracks = new List<DecodedMediaTrack>
        {
            new("video:0", DecodedMediaKind.Video, "vid1", true, Revision: variant.ToString(),
                Video: new DecodedVideoFormat(header.Width, header.Height, header.Width, header.Height,
                    NominalFrameRate: (header.FrameRateNumerator, header.FrameRateDenominator)))
        };
        if (audio is not null)
        {
            tracks.Add(new DecodedMediaTrack("audio:0", DecodedMediaKind.Audio, "vorbis", true,
                NativeIndex: 0, Audio: new DecodedAudioFormat(_audioSampleRate, _audioChannels)));
        }
        if (selectableAudio is { } available)
        {
            var identities = new HashSet<string>(StringComparer.Ordinal) { "video:0" };
            foreach (var track in available.Tracks)
            {
                ArgumentNullException.ThrowIfNull(track);
                if (string.IsNullOrWhiteSpace(track.Id) || !identities.Add(track.Id) ||
                    track.Kind != DecodedMediaKind.Audio || !track.IsSupported || track.UnsupportedReason is not null ||
                    track.Audio is not { } format || format.SampleRate <= 0 || format.Channels is < 1 or > 32 ||
                    (long)format.SampleRate * format.Channels * sizeof(short) > int.MaxValue)
                {
                    throw new ArgumentException("Selectable VID1 tracks require distinct supported audio identities and addressable PCM formats.", nameof(selectableAudio));
                }
                tracks.Add(track);
            }
        }
        if (unsupportedAudioTracks is not null)
        {
            foreach (var track in unsupportedAudioTracks)
            {
                ArgumentNullException.ThrowIfNull(track);
                if (track.Kind != DecodedMediaKind.Audio || track.IsSupported || string.IsNullOrWhiteSpace(track.UnsupportedReason) ||
                    tracks.Any(existing => existing.Id == track.Id))
                {
                    throw new ArgumentException("Unavailable VID1 tracks require distinct audio identities and reasons.", nameof(unsupportedAudioTracks));
                }
                tracks.Add(track);
            }
        }
        Description = new DecodedMediaDescription(tracks.AsReadOnly(), TimeSpan.Zero, TimeSpan.FromSeconds(header.FrameCount / frameRate),
            _audioTracks is not null || audio?.SeekKind == DecodedMediaSeekKind.Replay ? DecodedMediaSeekKind.Replay : DecodedMediaSeekKind.Indexed);
        Selection = new DecodedMediaTrackSelection("video:0", selectableAudio?.Tracks[0].Id ?? (audio is null ? null : "audio:0"));
        _frameRate = frameRate;
        _frameCount = header.FrameCount;
        _audio = audio;
        var provider = createProvider();
        _queue = new Vid1DecodeQueue(header.Width, header.Height, header.FrameCount, frameRate,
            (destination, token) => provider.TryDecodeNextFrame(destination.Span, out _, token),
            (target, token) =>
            {
                // A canceled macroblock can leave the active reference planes partial; saved completed anchors remain valid.
                provider.Reset();
                var actual = provider.SeekToEmissionOrdinal(target, () => token.IsCancellationRequested, token);
                token.ThrowIfCancellationRequested();
                return actual;
            }, timeProvider, maximumBufferBytes);
        var owners = new List<IAsyncDisposable> { _queue };
        if (_audioTracks is not null)
        {
            owners.Add(_audioTracks);
        }
        else if (audio is not null)
        {
            owners.Add(audio);
        }
        if (inputOwner is not null)
        {
            owners.Add(inputOwner);
        }
        _owner = new MediaInputOwner([.. owners]);
    }

    /// <summary>Adapts an eager document's metadata without allocating codec state or transferring its input ownership.</summary>
    /// <param name="file">The existing parsed document, required before constructing the provider factory.</param>
    /// <returns>The exact original video dimensions and timing.</returns>
    private static Vid1VideoHeader GetHeader(Vid1VideoFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return new Vid1VideoHeader(file.Width, file.Height, file.FrameCount,
            file.FrameRateNumerator, file.FrameRateDenominator);
    }

    /// <summary>The original video variant and every provided supported or unavailable audio occurrence.</summary>
    public DecodedMediaDescription Description { get; }
    /// <summary>The supported tracks aligned by the last successful seek.</summary>
    public DecodedMediaTrackSelection Selection { get; private set; }

    /// <summary>Forwards the selected track's complete identity without reading, seeking or selecting either stream.</summary>
    /// <param name="cancellationToken">Cancels identity work through the prepared audio's existing lifetime owner.</param>
    /// <returns>The actual VID1 PCM recipe identity, or null for absent, deselected or unknown injected audio.</returns>
    /// <remarks>The known prepared source drains identity work before its PCM process and input prerequisites retire.
    /// Arbitrary injected audio sources do not establish the executable or remux used by this adapter.</remarks>
    public ValueTask<AudioWaveformCacheKey?> GetAnalysisIdentityAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        return !_faulted && Selection.AudioTrackId is not null && _audio is Vid1PreparedAudio prepared
            ? prepared.GetAnalysisIdentityAsync(cancellationToken)
            : ValueTask.FromResult<AudioWaveformCacheKey?>(null);
    }

    /// <summary>Prepares only the default audio track and warms the existing bounded video queue without consuming presentation samples.</summary>
    /// <param name="cancellationToken">Cancels readiness while the decoder retains partial audio and video ownership.</param>
    internal async Task PrimeAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        _faulted = true;
        try
        {
            if (_audioTracks is not null && Selection.AudioTrackId is { } id)
            {
                await SelectAudioAsync(id, cancellationToken).ConfigureAwait(false);
            }
            await _queue.PrimeAsync(cancellationToken).ConfigureAwait(false);
            _faulted = false;
        }
        catch (Exception failure)
        {
            await CancelVideoAfterFailureAsync(failure).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Returns the next borrowed RGBA presentation frame, timestamped by emission ordinal rather than decode index.</summary>
    public async ValueTask<VideoFrame?> ReadVideoAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            Validate(cancellationToken);
            return Selection.VideoTrackId is null ? null : await _queue.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _faulted = true;
            await _queue.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Reads bounded complete PCM frames into the caller's float buffer without retaining its memory.</summary>
    /// <param name="samples">An interleaved destination aligned to the selected channel count.</param>
    /// <param name="cancellationToken">Cancels the audio read and drains concurrent video prefetch before returning failure.</param>
    /// <returns>The actual complete PCM frame range and original byte-rate-derived timestamp.</returns>
    public async ValueTask<DecodedAudioReadResult> ReadAudioAsync(Memory<float> samples,
        CancellationToken cancellationToken = default)
    {
        Validate(cancellationToken);
        if (Selection.AudioTrackId is null || _audio is null)
        {
            return new DecodedAudioReadResult(0, 0, TimeSpan.Zero);
        }
        if (samples.Length % _audioChannels != 0)
        {
            throw new ArgumentException("VID1 audio destinations must contain complete channel frames.", nameof(samples));
        }
        try
        {
            _ = GetAudioFrameCount();
            var start = _audioFramePosition;
            if (_audio.FramePosition != start)
            {
                throw new InvalidDataException("VID1 PCM cursor moved outside its coordinated read or seek.");
            }
            // The legacy decoder permits empty reads; IAudioSource requires a positive destination.
            if (samples.Length == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new DecodedAudioReadResult(start, 0, AudioTimestamp(start));
            }
            var count = await _audio.ReadAsync(samples, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (count < 0 || count > samples.Length || count % _audioChannels != 0)
            {
                throw new InvalidDataException("VID1 PCM returned an invalid complete-frame sample count.");
            }
            var end = checked(start + count / _audioChannels);
            var frameCount = GetAudioFrameCount();
            if (end > long.MaxValue / _audioFrameBytes ||
                (frameCount is { } known && end > known) || _audio.FramePosition != end ||
                (count == 0 && frameCount != start))
            {
                throw new InvalidDataException("VID1 PCM returned an inconsistent position or ended before its declared frame count.");
            }
            var result = new DecodedAudioReadResult(start, count / _audioChannels, AudioTimestamp(start));
            _audioFramePosition = end;
            return result;
        }
        catch
        {
            _faulted = true;
            await _queue.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Repositions the original anchored provider and preserves legacy floor-aligned PCM and readiness behavior.</summary>
    /// <param name="request">A nonnegative timestamp and supported track subset.</param>
    /// <param name="cancellationToken">Cancels replay and drains the worker before returning.</param>
    /// <returns>The legacy PCM-aligned start when audio is selected, otherwise the video presentation boundary.</returns>
    public async ValueTask<DecodedMediaPosition> SeekAsync(DecodedMediaSeekRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Selection);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThan(request.Position, TimeSpan.Zero);
        var selection = request.Selection;
        if ((selection.VideoTrackId is not null && selection.VideoTrackId != "video:0") ||
            (selection.AudioTrackId is not null && !Description.Tracks.Any(track =>
                track.Id == selection.AudioTrackId && track.Kind == DecodedMediaKind.Audio && track.IsSupported)) ||
            (selection.VideoTrackId is null && selection.AudioTrackId is null))
        {
            throw new NotSupportedException("The requested VID1 track selection is unavailable.");
        }
        var target = (int)Math.Clamp(Math.Floor(request.Position.TotalSeconds * _frameRate), 0, _frameCount - 1);
        _faulted = true;
        try
        {
            if (_audioTracks is not null)
            {
                if (selection.AudioTrackId is { } id)
                {
                    await SelectAudioAsync(id, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await _audioTracks.ClearAsync(cancellationToken).ConfigureAwait(false);
                    _audio = null;
                }
            }
            var actual = await _queue.SeekAsync(target, cancellationToken).ConfigureAwait(false);
            var position = TimeSpan.FromSeconds(actual / _frameRate);
            if (_audio is not null)
            {
                var frameCount = GetAudioFrameCount();
                var bytes = checked((frameCount ?? long.MaxValue / _audioFrameBytes) * _audioFrameBytes);
                var requestedBytes = position.TotalSeconds * _audioBytesPerSecond;
                var offset = requestedBytes >= bytes ? bytes : checked((long)Math.Max(0, requestedBytes));
                var frame = (offset - offset % _audioFrameBytes) / _audioFrameBytes;
                var audioPosition = await _audio.SeekAsync(frame, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                var finalFrameCount = GetAudioFrameCount();
                var expected = finalFrameCount is { } known ? Math.Min(frame, known) : frame;
                if (audioPosition != expected || _audio.FramePosition != expected)
                {
                    throw new InvalidDataException("VID1 PCM did not seek to the exact coordinated frame.");
                }
                _audioFramePosition = audioPosition;
                if (selection.AudioTrackId is not null)
                {
                    position = AudioTimestamp(audioPosition);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            Selection = selection;
            _faulted = false;
            return new DecodedMediaPosition(position, Selection);
        }
        catch (Exception failure)
        {
            await CancelVideoAfterFailureAsync(failure).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Closes admission and retires the codec worker before releasing any source prerequisite; failures remain retryable.</summary>
    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return _owner.DisposeAsync();
    }

    /// <summary>Drains video after failed readiness or seeking without replacing the original audio or cancellation failure.</summary>
    /// <param name="failure">The original error; any cleanup error is attached while the decoder retains retirement ownership.</param>
    private async Task CancelVideoAfterFailureAsync(Exception failure)
    {
        try { await _queue.CancelAsync().ConfigureAwait(false); }
        catch (Exception cleanup) { failure.Data["Vid1DecodedMediaDecoder.VideoCleanupFailure"] = cleanup; }
    }

    /// <summary>Prepares the selected source lazily and checks its actual format against the advertised native track.</summary>
    /// <param name="id">A supported stable audio occurrence identity.</param>
    /// <param name="cancellationToken">Cancels preparation through the existing owning track helper.</param>
    private async Task SelectAudioAsync(string id, CancellationToken cancellationToken)
    {
        var source = await _audioTracks!.EnsureTrackAsync(id, cancellationToken).ConfigureAwait(false);
        if (ReferenceEquals(source, _audio))
        {
            _ = GetAudioFrameCount();
            return;
        }
        var declared = Description.Tracks.Single(track => track.Id == id).Audio!;
        if (source.SampleRate != declared.SampleRate || source.Channels != declared.Channels)
        {
            throw new InvalidDataException("VID1 decoded audio does not match its declared track format.");
        }
        CaptureAudioFormat(source);
        _audio = source;
        _audioFramePosition = 0;
    }

    /// <summary>Admits frame-zero PCM and captures the exact format for coordinated reads and seeks.</summary>
    /// <param name="source">The newly prepared source retained by the decoder or lazy track owner.</param>
    /// <exception cref="ArgumentException">The source has an unsupported rate, extent, starting position or seek mode.</exception>
    private void CaptureAudioFormat(ISeekableAudioSource source)
    {
        var rate = source.SampleRate;
        var channels = source.Channels;
        var frameCount = source.FrameCount;
        if (rate <= 0 || channels <= 0 || channels > int.MaxValue / sizeof(short) ||
            (long)rate * channels * sizeof(short) > int.MaxValue ||
            source.FramePosition != 0 || source.SeekKind == DecodedMediaSeekKind.None)
        {
            throw new ArgumentException("VID1 PCM requires a seekable frame-zero cursor with an addressable rate.", nameof(source));
        }
        var frameBytes = channels * sizeof(short);
        if (frameCount is { } count && (count <= 0 || count > long.MaxValue / frameBytes))
        {
            throw new ArgumentException("VID1 PCM must contain a positive addressable number of complete frames.", nameof(source));
        }
        _audioSampleRate = rate;
        _audioChannels = channels;
        _audioFrameBytes = frameBytes;
        _audioBytesPerSecond = rate * frameBytes;
        _audioFrameCount = frameCount;
    }

    /// <summary>Validates the immutable PCM format and captures its actual extent once verified by the source.</summary>
    /// <returns>The complete-frame count addressable in the original PCM16 byte timeline, or null before actual EOF.</returns>
    private long? GetAudioFrameCount()
    {
        var source = _audio!;
        var frameCount = source.FrameCount;
        if (source.SampleRate != _audioSampleRate || source.Channels != _audioChannels ||
            (frameCount is { } count && (count <= 0 || count > long.MaxValue / _audioFrameBytes)) ||
            (_audioFrameCount is { } captured && frameCount != captured))
        {
            throw new InvalidDataException("VID1 PCM metadata changed or has an invalid complete-frame extent.");
        }
        _audioFrameCount = frameCount;
        return frameCount;
    }

    /// <summary>Preserves the original PCM-byte-rate timestamp calculation with an addressable long byte offset.</summary>
    /// <param name="frame">The complete PCM frame position.</param>
    /// <returns>The original byte-derived presentation time.</returns>
    private TimeSpan AudioTimestamp(long frame)
    {
        return TimeSpan.FromSeconds((double)checked(frame * _audioFrameBytes) / _audioBytesPerSecond);
    }

    /// <summary>Rejects closed or interrupted calls without advancing either selected stream.</summary>
    private void Validate(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_faulted)
        {
            throw new InvalidOperationException("Seek the VID1 decoder after an interrupted operation.");
        }
    }
}
