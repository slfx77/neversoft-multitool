namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Provides an opaque CUT body through bounded short reads without allocating the virtual payload.</summary>
internal sealed class CutStreamingTestInput : Stream
{
    private readonly byte[] _prefix;
    private readonly long _length;
    private readonly long _readableLength;
    private readonly int _maximumRead;
    private readonly byte _bodyValue;
    private long _position;

    /// <summary>Exposes a small fixed header followed by a generated immutable body.</summary>
    /// <param name="prefix">The unchanged encoded header or complete small fixture.</param>
    /// <param name="length">The declared source extent, which may include a virtual body.</param>
    /// <param name="maximumRead">The largest actual positive read.</param>
    /// <param name="readableLength">An optional premature EOF coordinate.</param>
    /// <param name="bodyValue">The byte used beyond the fixed prefix.</param>
    internal CutStreamingTestInput(byte[] prefix, long length, int maximumRead = 997,
        long? readableLength = null, byte bodyValue = 0x5A)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumRead);
        _prefix = prefix;
        _length = length;
        _readableLength = readableLength ?? length;
        if (_readableLength < 0 || _readableLength > length)
        {
            throw new ArgumentOutOfRangeException(nameof(readableLength));
        }
        _maximumRead = maximumRead;
        _bodyValue = bodyValue;
    }

    /// <summary>The largest requested source read, independently of its actual short completion.</summary>
    internal int MaximumRequestedBytes { get; private set; }
    /// <summary>The total original bytes observed, including repeated range reads.</summary>
    internal long BytesRead { get; private set; }
    /// <summary>The farthest original coordinate validated by a positive read.</summary>
    internal long FurthestRead { get; private set; }
    /// <summary>The original source failure injected at an exact coordinate.</summary>
    internal IOException? ReadFailure { get; init; }
    /// <summary>The absolute coordinate of the injected source failure.</summary>
    internal long FailureOffset { get; init; } = long.MaxValue;
    /// <summary>Observes successful reads without changing the source bytes.</summary>
    internal Action? AfterRead { get; init; }
    /// <summary>An optional one-shot original seek failure enabled only for a specific restoration attempt.</summary>
    internal IOException? NextPositionSetFailure { get; set; }
    /// <summary>An optional original retirement failure consumed by the first managed close attempt.</summary>
    internal IOException? DisposeFailure { get; set; }
    /// <summary>Whether caller-owned source retirement has occurred.</summary>
    internal bool Closed { get; private set; }
    /// <summary>The number of managed source retirement attempts, including an injected failure.</summary>
    internal int DisposeAttempts { get; private set; }
    /// <summary>Whether the immutable original remains readable.</summary>
    public override bool CanRead => !Closed;
    /// <summary>Whether native source coordinates are available.</summary>
    public override bool CanSeek => !Closed;
    /// <summary>False because generated original bytes are immutable.</summary>
    public override bool CanWrite => false;
    /// <summary>The declared extent of a seekable original.</summary>
    public override long Length => _length;
    /// <summary>The seekable original coordinate.</summary>
    public override long Position
    {
        get => _position;
        set
        {
            ObjectDisposedException.ThrowIf(Closed, this);
            if (NextPositionSetFailure is { } failure)
            {
                NextPositionSetFailure = null;
                throw failure;
            }
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    /// <summary>Reads through the same bounded source cursor as the span overload.</summary>
    /// <param name="buffer">The borrowed destination array.</param>
    /// <param name="offset">The destination start.</param>
    /// <param name="count">The requested maximum bytes.</param>
    /// <returns>The actual short read, or zero at EOF.</returns>
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <summary>Generates only requested body bytes while retaining exact source-failure identity.</summary>
    /// <param name="buffer">The borrowed bounded destination.</param>
    /// <returns>The actual short read, or zero at the actual source extent.</returns>
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(Closed, this);
        MaximumRequestedBytes = Math.Max(MaximumRequestedBytes, buffer.Length);
        if (buffer.Length > 64 * 1024)
        {
            throw new InvalidOperationException("CUT source reads must remain bounded to 64 KiB.");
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
        buffer[..count].Fill(_bodyValue);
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

    /// <summary>Moves only a seekable original cursor without allocating a body.</summary>
    /// <param name="offset">The requested displacement.</param>
    /// <param name="origin">The native coordinate origin.</param>
    /// <returns>The new coordinate.</returns>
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

    /// <summary>Performs no work for the immutable source.</summary>
    public override void Flush() { }
    /// <summary>Rejects changing the original extent.</summary>
    /// <param name="value">The forbidden extent.</param>
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <summary>Rejects changing original bytes.</summary>
    /// <param name="buffer">The forbidden bytes.</param>
    /// <param name="offset">Their start.</param>
    /// <param name="count">Their size.</param>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Records caller ownership without closing any external resources.</summary>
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
