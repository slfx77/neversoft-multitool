using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Exposes strict independently decoded STR frames through the shared timed-poster contract.</summary>
/// <remarks>The caller serializes access and keeps the borrowed input stable until disposal.
/// Seeking scans complete-frame metadata without decoding earlier frames or retaining a movie-sized index.</remarks>
internal sealed class StrPosterSource : IVideoSource
{
    private StrStreamReader? _reader;
    private readonly StrStreamMetadata _metadata;
    private readonly TimeSpan _duration;
    private long _nextOrdinal;
    private bool _faulted;
    private bool _disposed;

    /// <summary>Admits the bounded sector profile and counts complete frames without buffering their payloads.</summary>
    /// <param name="input">A caller-owned readable, seekable stream protected from concurrent reads and mutation.</param>
    /// <param name="cancellationToken">Cancels metadata scanning before the next sector.</param>
    /// <exception cref="InvalidDataException">The container or resulting duration is invalid.</exception>
    /// <exception cref="NotSupportedException">The source exceeds the explicit poster profile.</exception>
    internal StrPosterSource(Stream input, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var reader = new StrStreamReader(input, posterProfile: true, cancellationToken);
        _metadata = reader.Scan(cancellationToken);
        _duration = GetTime(_metadata.FrameCount);
        _reader = reader;
    }

    /// <summary>Complete-frame scanning supports seeking over the stable borrowed input.</summary>
    public bool CanSeek => true;
    /// <summary>Duration uses the existing 150-sectors-per-second interpretation, rounded down to ticks.</summary>
    public TimeSpan? Duration => _duration;

    /// <summary>Assembles and decodes only the next complete frame and returns owned straight RGBA pixels.</summary>
    /// <param name="cancellationToken">Cancels sector reads, MDEC macroblocks and pixel conversion rows.</param>
    /// <returns>The frame at its complete-frame ordinal, or null at the counted end.</returns>
    /// <exception cref="InvalidOperationException">An interrupted read or seek requires a successful reset.</exception>
    /// <exception cref="InvalidDataException">The MDEC header or payload is unsupported, truncated or corrupt.</exception>
    public ValueTask<VideoFrame?> ReadAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_faulted) throw new InvalidOperationException("Reset the STR poster source after an interrupted operation.");
        if (_nextOrdinal >= _metadata.FrameCount) return ValueTask.FromResult<VideoFrame?>(null);
        try
        {
            var frame = _reader!.ReadNextFrame(cancellationToken)
                ?? throw new InvalidDataException("STR frames ended before the metadata count.");
            var rgb = MdecDecoder.DecodeFrame(frame.Data, frame.Width, frame.Height, cancellationToken);
            var rgba = new byte[checked(frame.Width * frame.Height * 4)];
            for (var y = 0; y < frame.Height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (var x = 0; x < frame.Width; x++)
                {
                    var pixel = y * frame.Width + x;
                    rgba[pixel * 4] = rgb[pixel * 3];
                    rgba[pixel * 4 + 1] = rgb[pixel * 3 + 1];
                    rgba[pixel * 4 + 2] = rgb[pixel * 3 + 2];
                    rgba[pixel * 4 + 3] = 255;
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            var start = GetTime(_nextOrdinal);
            var end = GetTime(_nextOrdinal + 1);
            _nextOrdinal++;
            return ValueTask.FromResult<VideoFrame?>(new VideoFrame(
                new DecodedImage(frame.Width, frame.Height, rgba), start, end - start));
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Resets the sector cursor and skips payload assembly until the frame containing the requested time.</summary>
    /// <param name="position">A position from zero through the known duration; the positive end produces EOF.</param>
    /// <param name="cancellationToken">Cancels before state mutation and while scanning complete-frame metadata.</param>
    /// <returns>Synchronous completion; the next read decodes the selected frame.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The requested time is outside the source.</exception>
    public ValueTask SeekAsync(TimeSpan position, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (position < TimeSpan.Zero || position > _duration) throw new ArgumentOutOfRangeException(nameof(position));
        var ordinal = position == _duration && _duration > TimeSpan.Zero ? _metadata.FrameCount :
            position == TimeSpan.Zero ? 0 :
            (long)((((Int128)position.Ticks + 1) * 150 - 1) /
                ((Int128)_metadata.SectorsPerFrame * TimeSpan.TicksPerSecond));
        try
        {
            _faulted = true;
            _reader!.Reset();
            _nextOrdinal = 0;
            if (ordinal == _metadata.FrameCount) _nextOrdinal = ordinal;
            else
            {
                while (_nextOrdinal < ordinal)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!_reader.SkipNextFrame(cancellationToken))
                        throw new InvalidDataException("STR frames ended before the requested position.");
                    _nextOrdinal++;
                }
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

    /// <summary>Converts an ordinal using the exact sector-derived rational timing used by the adapter.</summary>
    /// <param name="ordinal">A nonnegative complete-frame ordinal or the counted end.</param>
    /// <returns>The timestamp rounded down to the nearest TimeSpan tick.</returns>
    /// <exception cref="InvalidDataException">The stream duration cannot be represented.</exception>
    private TimeSpan GetTime(long ordinal)
    {
        var ticks = (Int128)ordinal * _metadata.SectorsPerFrame * TimeSpan.TicksPerSecond / 150;
        if (ticks > long.MaxValue) throw new InvalidDataException("STR duration is outside the supported time range.");
        return TimeSpan.FromTicks((long)ticks);
    }

    /// <summary>Releases the sector reader while leaving the borrowed input and returned pixels with their owners.</summary>
    /// <returns>Idempotent synchronous completion; disposal must not overlap reads or seeks.</returns>
    public ValueTask DisposeAsync()
    {
        _disposed = true;
        _reader = null;
        return ValueTask.CompletedTask;
    }
}
