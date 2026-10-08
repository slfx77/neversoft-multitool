using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Owns the original VID1 presentation codec, bounded decode-ahead queue and optional first-track PCM.</summary>
/// <remarks>The shared session serializes calls. Compressed video retains its existing whole-input representation;
/// PCM is read from a bounded seekable source. Video work drains before audio and input prerequisites retire.</remarks>
internal sealed class Vid1DecodedMediaDecoder : IDecodedMediaDecoder
{
    private readonly Vid1VideoFile _file;
    private readonly Vid1DecodeQueue _queue;
    private readonly MediaInputOwner _owner;
    private readonly ISeekableAudioSource? _audio;
    private readonly int _audioSampleRate;
    private readonly int _audioChannels;
    private readonly int _audioFrameBytes;
    private readonly int _audioBytesPerSecond;
    private long? _audioFrameCount;
    private long _audioFramePosition;
    private bool _disposed;
    private bool _faulted;

    /// <summary>Starts an independently owned presentation cursor; input ownership transfers only after construction succeeds.</summary>
    /// <param name="file">The existing parser's video document, including original filename variant selection.</param>
    /// <param name="audio">The first-track PCM cursor at frame zero, transferred only on successful construction.
    /// Its frame count may remain unknown until the provider finishes preparation before publishing this decoder.</param>
    /// <param name="unsupportedAudioTracks">Present audio occurrences whose decoder is unavailable.</param>
    /// <param name="inputOwner">The prepared input prerequisite, released only after video and audio retire.</param>
    /// <param name="options">One immutable diagnostic setting snapshot shared across related decoder reopens.</param>
    /// <param name="timeProvider">Clock used only for the existing startup readiness deadline.</param>
    /// <param name="maximumBufferBytes">Output slots plus recovery-image budget, without resizing frames.</param>
    internal Vid1DecodedMediaDecoder(Vid1VideoFile file, ISeekableAudioSource? audio = null,
        IReadOnlyList<DecodedMediaTrack>? unsupportedAudioTracks = null, IAsyncDisposable? inputOwner = null,
        Vid1DecoderOptions? options = null, TimeProvider? timeProvider = null,
        long maximumBufferBytes = 128 * 1024 * 1024)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(file.FrameCount);
        if (!double.IsFinite(file.FrameRate) || file.FrameRate <= 0)
        {
            throw new ArgumentException("VID1 playback requires a finite positive frame rate.", nameof(file));
        }
        Vid1DecodeQueue.AdmitFrameBytes(file.Width, file.Height, maximumBufferBytes);
        if (audio is not null)
        {
            _audioSampleRate = audio.SampleRate;
            _audioChannels = audio.Channels;
            _audioFrameCount = audio.FrameCount;
            if (_audioSampleRate <= 0 || _audioChannels <= 0 ||
                _audioChannels > int.MaxValue / sizeof(short) ||
                (long)_audioSampleRate * _audioChannels * sizeof(short) > int.MaxValue ||
                audio.FramePosition != 0 || audio.SeekKind == DecodedMediaSeekKind.None)
            {
                throw new ArgumentException("VID1 PCM requires a seekable frame-zero cursor with an addressable rate.", nameof(audio));
            }
            _audioFrameBytes = _audioChannels * sizeof(short);
            _audioBytesPerSecond = _audioSampleRate * _audioFrameBytes;
            if (_audioFrameCount is { } frameCount && (frameCount <= 0 || frameCount > long.MaxValue / _audioFrameBytes))
            {
                throw new ArgumentException("VID1 PCM must contain a positive addressable number of complete frames.", nameof(audio));
            }
        }
        var tracks = new List<DecodedMediaTrack>
        {
            new("video:0", DecodedMediaKind.Video, "vid1", true, Revision: file.Variant.ToString(),
                Video: new DecodedVideoFormat(file.Width, file.Height, file.Width, file.Height,
                    NominalFrameRate: (file.FrameRateNumerator, file.FrameRateDenominator)))
        };
        if (audio is not null)
        {
            tracks.Add(new DecodedMediaTrack("audio:0", DecodedMediaKind.Audio, "vorbis", true,
                NativeIndex: 0, Audio: new DecodedAudioFormat(_audioSampleRate, _audioChannels)));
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
        Description = new DecodedMediaDescription(tracks.AsReadOnly(), TimeSpan.Zero, file.Duration,
            DecodedMediaSeekKind.Indexed);
        Selection = new DecodedMediaTrackSelection("video:0", audio is null ? null : "audio:0");
        _file = file;
        _audio = audio;
        var provider = new Vid1BgraPresentationFrameProvider(file, enableSeekAnchors: true,
            options: options ?? Vid1DecoderOptions.Capture());
        _queue = new Vid1DecodeQueue(file.Width, file.Height, file.FrameCount, file.FrameRate,
            (destination, token) => provider.TryDecodeNextFrame(destination.Span, out _, token),
            (target, token) =>
            {
                // A canceled macroblock can leave the active reference planes partial; saved completed anchors remain valid.
                provider.Reset();
                var actual = provider.SeekToEmissionOrdinal(target, () => token.IsCancellationRequested);
                token.ThrowIfCancellationRequested();
                return actual;
            }, timeProvider, maximumBufferBytes);
        var owners = new List<IAsyncDisposable> { _queue };
        if (audio is not null)
        {
            owners.Add(audio);
        }
        if (inputOwner is not null)
        {
            owners.Add(inputOwner);
        }
        _owner = new MediaInputOwner([.. owners]);
    }

    /// <summary>The original video variant and every provided supported or unavailable audio occurrence.</summary>
    public DecodedMediaDescription Description { get; }
    /// <summary>The supported tracks aligned by the last successful seek.</summary>
    public DecodedMediaTrackSelection Selection { get; private set; }

    /// <summary>Warms six frames, reaches EOF, or releases the original 500 ms gate without consuming a sample.</summary>
    internal Task PrimeAsync(CancellationToken cancellationToken = default) => _queue.PrimeAsync(cancellationToken);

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
            var frameCount = GetAudioFrameCount();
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
            if (end > frameCount || _audio.FramePosition != end || (count == 0 && start < frameCount))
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
            (selection.AudioTrackId is not null && (selection.AudioTrackId != "audio:0" || _audio is null)) ||
            (selection.VideoTrackId is null && selection.AudioTrackId is null))
        {
            throw new NotSupportedException("The requested VID1 track selection is unavailable.");
        }
        var target = (int)Math.Clamp(Math.Floor(request.Position.TotalSeconds * _file.FrameRate), 0, _file.FrameCount - 1);
        _faulted = true;
        try
        {
            var actual = await _queue.SeekAsync(target, cancellationToken).ConfigureAwait(false);
            var position = TimeSpan.FromSeconds(actual / _file.FrameRate);
            if (_audio is not null)
            {
                var bytes = checked(GetAudioFrameCount() * _audioFrameBytes);
                var requestedBytes = position.TotalSeconds * _audioBytesPerSecond;
                var offset = requestedBytes >= bytes ? bytes : checked((long)Math.Max(0, requestedBytes));
                var frame = (offset - offset % _audioFrameBytes) / _audioFrameBytes;
                var audioPosition = await _audio.SeekAsync(frame, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (audioPosition != frame || _audio.FramePosition != frame)
                {
                    throw new InvalidDataException("VID1 PCM did not seek to the exact coordinated frame.");
                }
                _audioFramePosition = frame;
                if (selection.AudioTrackId is not null)
                {
                    position = AudioTimestamp(frame);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            Selection = selection;
            _faulted = false;
            return new DecodedMediaPosition(position, Selection);
        }
        catch
        {
            await _queue.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Closes admission and retires the codec worker before releasing any source prerequisite; failures remain retryable.</summary>
    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return _owner.DisposeAsync();
    }

    /// <summary>Captures the completed PCM extent and rejects metadata changes after source preparation.</summary>
    /// <returns>The positive complete-frame count, addressable in the original PCM16 byte timeline.</returns>
    private long GetAudioFrameCount()
    {
        var source = _audio!;
        if (source.FrameCount is not { } frameCount)
        {
            throw new InvalidOperationException("VID1 audio preparation has not completed.");
        }
        if (source.SampleRate != _audioSampleRate || source.Channels != _audioChannels ||
            frameCount <= 0 || frameCount > long.MaxValue / _audioFrameBytes ||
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
