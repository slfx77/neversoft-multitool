using System.Buffers.Binary;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Owns the original VID1 presentation codec, bounded decode-ahead queue and optional first-track PCM.</summary>
/// <remarks>The shared session serializes calls. Compressed frames and PCM retain the existing whole-input representation;
/// background video work drains before any source prerequisite is released. Diagnostic options are captured once.</remarks>
internal sealed class Vid1DecodedMediaDecoder : IDecodedMediaDecoder
{
    private readonly Vid1VideoFile _file;
    private readonly Vid1DecodeQueue _queue;
    private readonly MediaInputOwner _owner;
    private Vid1AudioExtractor.Vid1PcmAudio? _audio;
    private int _audioByteOffset;
    private bool _disposed;
    private bool _faulted;

    /// <summary>Starts an independently owned presentation cursor; input ownership transfers only after construction succeeds.</summary>
    /// <param name="file">The existing parser's video document, including original filename variant selection.</param>
    /// <param name="audio">The existing first-track PCM16, or null when absent or unavailable.</param>
    /// <param name="unsupportedAudioTracks">Present audio occurrences whose decoder is unavailable.</param>
    /// <param name="inputOwner">The prepared input prerequisite, released only after the video worker drains.</param>
    /// <param name="options">One immutable diagnostic setting snapshot shared across related decoder reopens.</param>
    /// <param name="timeProvider">Clock used only for the existing startup readiness deadline.</param>
    /// <param name="maximumBufferBytes">Output slots plus recovery-image budget, without resizing frames.</param>
    internal Vid1DecodedMediaDecoder(Vid1VideoFile file, Vid1AudioExtractor.Vid1PcmAudio? audio = null,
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
        if (audio is not null && (audio.SampleRate <= 0 || audio.Channels <= 0 ||
            audio.Channels > int.MaxValue / sizeof(short) || audio.Pcm16.Length == 0 ||
            audio.Pcm16.Length % (audio.Channels * sizeof(short)) != 0 ||
            (long)audio.SampleRate * audio.Channels * sizeof(short) > int.MaxValue))
        {
            throw new ArgumentException("VID1 PCM must contain complete frames with an addressable rate.", nameof(audio));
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
                NativeIndex: 0, Audio: new DecodedAudioFormat(audio.SampleRate, audio.Channels)));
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
        _owner = inputOwner is null ? new MediaInputOwner(_queue) : new MediaInputOwner(_queue, inputOwner);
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

    /// <summary>Converts complete PCM16 frames into the caller's float buffer without retaining its memory.</summary>
    /// <param name="samples">An interleaved destination aligned to the selected channel count.</param>
    /// <param name="cancellationToken">Cancels copying and drains any concurrent video prefetch before returning.</param>
    /// <returns>The actual complete PCM frame range and original byte-rate-derived timestamp.</returns>
    public async ValueTask<DecodedAudioReadResult> ReadAudioAsync(Memory<float> samples,
        CancellationToken cancellationToken = default)
    {
        Validate(cancellationToken);
        if (Selection.AudioTrackId is null || _audio is null)
        {
            return new DecodedAudioReadResult(0, 0, TimeSpan.Zero);
        }
        if (samples.Length % _audio.Channels != 0)
        {
            throw new ArgumentException("VID1 audio destinations must contain complete channel frames.", nameof(samples));
        }
        try
        {
            var start = _audioByteOffset;
            var count = Math.Min(samples.Length, (_audio.Pcm16.Length - start) / sizeof(short));
            for (var index = 0; index < count; index++)
            {
                if ((index & 0x3FFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
                samples.Span[index] = BinaryPrimitives.ReadInt16LittleEndian(
                    _audio.Pcm16.AsSpan(start + index * sizeof(short))) / 32768f;
            }
            cancellationToken.ThrowIfCancellationRequested();
            _audioByteOffset += count * sizeof(short);
            return new DecodedAudioReadResult(start / (_audio.Channels * sizeof(short)), count / _audio.Channels,
                TimeSpan.FromSeconds((double)start / _audio.BytesPerSecond));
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
        var actual = await _queue.SeekAsync(target, cancellationToken).ConfigureAwait(false);
        var position = TimeSpan.FromSeconds(actual / _file.FrameRate);
        if (_audio is not null)
        {
            var offset = (int)Math.Clamp(position.TotalSeconds * _audio.BytesPerSecond, 0, _audio.Pcm16.Length);
            _audioByteOffset = offset - offset % (_audio.Channels * sizeof(short));
            if (selection.AudioTrackId is not null)
            {
                position = TimeSpan.FromSeconds((double)_audioByteOffset / _audio.BytesPerSecond);
            }
        }
        Selection = selection;
        _faulted = false;
        return new DecodedMediaPosition(position, Selection);
    }

    /// <summary>Closes admission and retires the codec worker before releasing any source prerequisite; failures remain retryable.</summary>
    public ValueTask DisposeAsync()
    {
        _disposed = true;
        _audio = null;
        return _owner.DisposeAsync();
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
