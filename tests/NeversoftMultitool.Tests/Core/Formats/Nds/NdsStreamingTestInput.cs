namespace NeversoftMultitool.Tests.Core.Formats.Nds;

/// <summary>Exposes a fixed ROM prefix and an opaque virtual body through bounded seekable short reads.</summary>
internal sealed class NdsStreamingTestInput : Stream
{
    private readonly byte[] _prefix;
    private readonly long _length;
    private readonly long _readableLength;
    private readonly int _maximumRead;
    private long _position;

    /// <summary>Creates an immutable original without allocating its virtual body.</summary>
    /// <param name="prefix">The independently encoded header and small filesystem metadata.</param>
    /// <param name="length">The complete declared ROM extent.</param>
    /// <param name="maximumRead">The largest actual positive read.</param>
    /// <param name="readableLength">An optional earlier source EOF.</param>
    internal NdsStreamingTestInput(byte[] prefix, long length, int maximumRead = 4093, long? readableLength = null)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumRead);
        _prefix = prefix;
        _length = length;
        _maximumRead = maximumRead;
        _readableLength = readableLength ?? length;
        if (_readableLength < 0 || _readableLength > length)
        {
            throw new ArgumentOutOfRangeException(nameof(readableLength));
        }
    }

    /// <summary>The largest requested source read.</summary>
    internal int MaximumRequestedBytes { get; private set; }
    /// <summary>The total original bytes read, including subsequent metadata reads.</summary>
    internal long BytesRead { get; private set; }
    /// <summary>The furthest complete-source coordinate reached by a positive read.</summary>
    internal long FurthestRead { get; private set; }
    /// <summary>An exact original source failure at the configured coordinate.</summary>
    internal IOException? ReadFailure { get; init; }
    /// <summary>The absolute start of the injected original read failure.</summary>
    internal long FailureOffset { get; init; } = long.MaxValue;
    /// <summary>A caller observation invoked after each successful read.</summary>
    internal Action? AfterRead { get; init; }
    /// <summary>A one-shot original retirement failure, leaving the source live until a retry succeeds.</summary>
    internal IOException? DisposeFailure { get; set; }
    /// <summary>Whether the original source has successfully retired.</summary>
    internal bool Closed { get; private set; }
    /// <summary>The number of original managed retirement attempts.</summary>
    internal int DisposeAttempts { get; private set; }
    /// <summary>Whether the original remains readable.</summary>
    public override bool CanRead => !Closed;
    /// <summary>Whether original zero-based coordinates remain available.</summary>
    public override bool CanSeek => !Closed;
    /// <summary>False because the original is immutable.</summary>
    public override bool CanWrite => false;
    /// <summary>The declared complete extent, including the opaque virtual body.</summary>
    public override long Length => _length;
    /// <summary>The caller's independent original cursor.</summary>
    public override long Position
    {
        get => _position;
        set
        {
            ObjectDisposedException.ThrowIf(Closed, this);
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    /// <summary>Reads through the same bounded cursor as the span overload.</summary>
    /// <param name="buffer">The destination array.</param>
    /// <param name="offset">The destination start.</param>
    /// <param name="count">The requested maximum bytes.</param>
    /// <returns>The actual short read, or zero at source EOF.</returns>
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <summary>Generates only requested bytes and preserves injected original I/O failure identity.</summary>
    /// <param name="buffer">The borrowed bounded destination.</param>
    /// <returns>The actual positive short read, or zero at the actual extent.</returns>
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(Closed, this);
        MaximumRequestedBytes = Math.Max(MaximumRequestedBytes, buffer.Length);
        if (buffer.Length > 64 * 1024)
        {
            throw new InvalidOperationException("NDS original reads must remain bounded to 64 KiB.");
        }
        if (_position >= FailureOffset && ReadFailure is { } failure)
        {
            throw failure;
        }
        var count = (int)Math.Min(Math.Min(buffer.Length, _maximumRead), Math.Max(0, _readableLength - _position));
        if (ReadFailure is not null && FailureOffset > _position)
        {
            count = (int)Math.Min(count, FailureOffset - _position);
        }
        if (count == 0)
        {
            return 0;
        }
        buffer[..count].Fill(0x5A);
        if (_position < _prefix.Length)
        {
            var prefixCount = (int)Math.Min(count, _prefix.Length - _position);
            _prefix.AsSpan((int)_position, prefixCount).CopyTo(buffer);
        }
        _position += count;
        BytesRead += count;
        FurthestRead = Math.Max(FurthestRead, _position);
        AfterRead?.Invoke();
        return count;
    }

    /// <summary>Moves only the original cursor without reading or allocating body bytes.</summary>
    /// <param name="offset">The requested displacement.</param>
    /// <param name="origin">The origin for that displacement.</param>
    /// <returns>The new original coordinate.</returns>
    public override long Seek(long offset, SeekOrigin origin)
    {
        var start = origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => Position,
            SeekOrigin.End => Length,
            _ => throw new ArgumentException("Unknown seek origin.", nameof(origin))
        };
        Position = checked(start + offset);
        return Position;
    }

    /// <summary>Performs no work on the immutable original.</summary>
    public override void Flush() { }
    /// <summary>Rejects changing the original extent.</summary>
    /// <param name="value">The forbidden extent.</param>
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <summary>Rejects changing the original bytes.</summary>
    /// <param name="buffer">The forbidden bytes.</param>
    /// <param name="offset">Their start.</param>
    /// <param name="count">Their extent.</param>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Records the real retirement boundary and retains failed original ownership for explicit retry.</summary>
    /// <param name="disposing">Whether managed retirement was requested.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !Closed)
        {
            DisposeAttempts++;
            if (DisposeFailure is { } failure)
            {
                DisposeFailure = null;
                throw failure;
            }
            Closed = true;
        }
        base.Dispose(disposing);
    }
}
