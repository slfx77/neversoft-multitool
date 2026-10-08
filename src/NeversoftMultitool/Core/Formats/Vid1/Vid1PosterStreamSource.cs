using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Provides bounded VID1 presentation frames and reset-and-forward seeking over a borrowed stream.</summary>
/// <remarks>The caller serializes all access and keeps the input stable and open until disposal.
/// This source does not start playback or audio. Each decode pass has an explicit compressed-frame budget.</remarks>
internal sealed class Vid1PosterStreamSource : IVideoSource
{
    private Vid1PosterFrames? _frames;
    private Vid1BgraPresentationFrameProvider? _provider;
    private readonly Vid1VideoHeader _header;
    private readonly Vid1DecoderOptions _options;
    private readonly TimeSpan _duration;
    private byte[]? _rgba;
    private int _nextOrdinal;
    private bool _faulted;
    private bool _disposed;

    /// <summary>Scans metadata and admits dimensions without allocating decoder planes or buffering the video.</summary>
    /// <param name="input">Borrowed readable, seekable input, protected from concurrent access and mutation.</param>
    /// <param name="sourceName">Original filename for variant classification.</param>
    /// <param name="cancellationToken">Cancels the bounded chunk/tag census.</param>
    /// <param name="options">The cache caller's fixed settings, or null to capture effective settings once before scanning.</param>
    /// <exception cref="InvalidDataException">The source metadata is malformed or its duration is outside TimeSpan range.</exception>
    internal Vid1PosterStreamSource(Stream input, string? sourceName, CancellationToken cancellationToken = default,
        Vid1DecoderOptions? options = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _options = options ?? Vid1DecoderOptions.Capture();
        var scan = Vid1PosterReader.Scan(input, sourceName, cancellationToken);
        _header = scan.Header;
        _duration = GetTime(_header.FrameCount);
        _frames = new Vid1PosterFrames(input, scan);
    }

    /// <summary>Reset-and-forward seeking is supported within the explicit poster decode budget.</summary>
    public bool CanSeek => true;
    /// <summary>The original video's duration, rounded down to 100-nanosecond ticks.</summary>
    public TimeSpan? Duration => _duration;

    /// <summary>Reads the next presentation frame through the same provider used by existing playback.</summary>
    /// <param name="cancellationToken">Cancels compressed reads, macroblock decoding and pixel-row conversion.</param>
    /// <returns>Borrowed straight RGBA pixels, valid until the next read/seek/disposal, or null at EOF.</returns>
    /// <exception cref="InvalidOperationException">A preceding interrupted operation requires a seek/reset.</exception>
    /// <exception cref="NotSupportedException">This decode pass exceeds its frame or payload budget.</exception>
    public ValueTask<VideoFrame?> ReadAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_faulted) throw new InvalidOperationException("Reset the VID1 poster source after an interrupted operation.");
        if (_nextOrdinal >= _header.FrameCount) return ValueTask.FromResult<VideoFrame?>(null);
        try
        {
            EnsureProvider();
            if (!_provider!.TryDecodeNextFrame(_rgba!, out _, cancellationToken))
                throw new InvalidDataException("VID1 presentation ended before its declared frame count.");
            var ordinal = _nextOrdinal++;
            for (var y = 0; y < _header.Height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (var x = 0; x < _header.Width; x++)
                {
                    var offset = (y * _header.Width + x) * 4;
                    (_rgba![offset], _rgba[offset + 2]) = (_rgba[offset + 2], _rgba[offset]);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            var start = GetTime(ordinal);
            return ValueTask.FromResult<VideoFrame?>(new VideoFrame(
                new DecodedImage(_header.Width, _header.Height, _rgba!), start, GetTime(ordinal + 1) - start));
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Resets reference, sprite and presentation state, then advances to the frame containing the requested time.</summary>
    /// <param name="position">A position from zero through the known duration; seeking to the end produces EOF.</param>
    /// <param name="cancellationToken">Cancels before state changes and between bounded presentation steps.</param>
    /// <returns>Synchronous completion; the next read emits the selected frame.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The position is outside the video.</exception>
    /// <exception cref="NotSupportedException">Reaching the position would exceed the admitted decode budget.</exception>
    public ValueTask SeekAsync(TimeSpan position, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (position < TimeSpan.Zero || position > _duration) throw new ArgumentOutOfRangeException(nameof(position));
        // Select against the same floored tick boundaries emitted by GetTime, including exact frame timestamps.
        var ordinal = position == _duration && _duration > TimeSpan.Zero ? _header.FrameCount :
            position == TimeSpan.Zero ? 0 :
            (int)((((Int128)position.Ticks + 1) * _header.FrameRateNumerator - 1) /
                  ((Int128)_header.FrameRateDenominator * TimeSpan.TicksPerSecond));
        if (ordinal < _header.FrameCount && Math.Min((long)_header.FrameCount, (long)ordinal + 2) > Vid1PosterFrames.MaximumDecodedFrames)
            throw new NotSupportedException("VID1 poster position exceeds the bounded decode profile.");
        try
        {
            _faulted = true;
            _frames!.Reset();
            _provider?.Reset();
            _nextOrdinal = 0;
            if (ordinal == _header.FrameCount)
            {
                _nextOrdinal = ordinal;
                _faulted = false;
                return ValueTask.CompletedTask;
            }
            if (ordinal > 0) EnsureProvider();
            while (_nextOrdinal < ordinal)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!_provider!.TryDecodeNextFrame(_rgba!, out _, cancellationToken))
                    throw new InvalidDataException("VID1 presentation ended before the requested position.");
                _nextOrdinal++;
            }
            cancellationToken.ThrowIfCancellationRequested();
            _faulted = false;
            return ValueTask.CompletedTask;
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Allocates admitted decoder/reorder buffers lazily without retaining previously parsed frames.</summary>
    private void EnsureProvider()
    {
        _provider ??= new Vid1BgraPresentationFrameProvider(_header, _frames!.Read, _options);
        _rgba ??= new byte[checked(_header.Width * _header.Height * 4)];
    }

    /// <summary>Converts presentation ordinals to monotonic times with exact rational integer arithmetic.</summary>
    /// <param name="ordinal">Nonnegative presentation ordinal or the declared end ordinal.</param>
    /// <returns>The original rational time rounded down to one TimeSpan tick.</returns>
    /// <exception cref="InvalidDataException">The declared timing cannot be represented by TimeSpan.</exception>
    private TimeSpan GetTime(int ordinal)
    {
        var ticks = (Int128)ordinal * _header.FrameRateDenominator * TimeSpan.TicksPerSecond / _header.FrameRateNumerator;
        if (ticks > long.MaxValue) throw new InvalidDataException("VID1 duration is outside the supported time range.");
        return TimeSpan.FromTicks((long)ticks);
    }

    /// <summary>Releases managed decoder, cursor and pixel references while leaving the borrowed input open.</summary>
    /// <returns>Synchronous idempotent completion; disposal must not overlap another operation.</returns>
    public ValueTask DisposeAsync()
    {
        _disposed = true;
        _frames = null;
        _provider = null;
        _rgba = null;
        return ValueTask.CompletedTask;
    }
}
