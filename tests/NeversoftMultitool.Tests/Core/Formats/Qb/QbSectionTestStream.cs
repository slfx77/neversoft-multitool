namespace NeversoftMultitool.Tests.Core.Formats.Qb;

/// <summary>Generates a sectioned QB extent from a tiny header without retaining the complete encoded payload.</summary>
internal sealed class QbSectionTestStream : Stream
{
    private readonly byte[] _prefix;
    private readonly long _encodedLength;
    private readonly int _origin;
    private readonly int _maximumRead;
    private long _position;

    /// <summary>Creates a borrowed seekable fixture whose trailing bytes are generated on demand.</summary>
    /// <param name="prefix">Small encoded header and explicitly authored sections.</param>
    /// <param name="encodedLength">Complete encoded extent, including generated trailing bytes.</param>
    /// <param name="origin">Ignored prefix preceding the original incoming cursor position.</param>
    /// <param name="maximumRead">Largest actual read, independent of the requested destination length.</param>
    internal QbSectionTestStream(byte[] prefix, long encodedLength, int origin = 0, int maximumRead = 4093)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentOutOfRangeException.ThrowIfLessThan(encodedLength, prefix.Length);
        ArgumentOutOfRangeException.ThrowIfNegative(origin);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumRead);
        _prefix = prefix;
        _encodedLength = encodedLength;
        _origin = origin;
        _maximumRead = maximumRead;
        _position = origin;
    }

    /// <summary>Gets or initializes a generator for bytes beyond the tiny prefix, indexed relative to the captured source origin.</summary>
    internal Func<long, byte>? GeneratedByte { get; init; }

    /// <summary>Gets or sets a controlled observer called after each successful nonempty original read.</summary>
    internal Action? AfterRead { get; set; }

    /// <summary>Gets or initializes the exact fault raised only when explicit restoration assigns the original extent's end.</summary>
    internal IOException? EndPositionFailure { get; init; }

    /// <summary>Gets the complete count of original bytes delivered, including repeated parser reads.</summary>
    internal long BytesRead { get; private set; }

    /// <summary>Gets the largest requested original-source destination.</summary>
    internal int MaximumRequested { get; private set; }

    /// <summary>Gets the number of original read calls.</summary>
    internal int ReadCalls { get; private set; }

    /// <summary>Gets whether a caller disposed this borrowed fixture.</summary>
    internal bool IsDisposed { get; private set; }

    /// <summary>Whether the original fixture remains readable.</summary>
    public override bool CanRead => !IsDisposed;

    /// <summary>Whether the original fixture remains seekable.</summary>
    public override bool CanSeek => !IsDisposed;

    /// <summary>False because encoded fixture writes are forbidden.</summary>
    public override bool CanWrite => false;

    /// <summary>Gets the original complete extent including its ignored prefix.</summary>
    public override long Length => _origin + _encodedLength;

    /// <summary>Gets or assigns the original absolute cursor position without generating skipped bytes.</summary>
    public override long Position
    {
        get => _position;
        set
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            if (value == Length && EndPositionFailure is { } failure)
            {
                throw failure;
            }
            _position = value;
        }
    }

    /// <summary>Validates an array destination and delegates the same bounded generated read.</summary>
    /// <param name="buffer">Borrowed destination.</param>
    /// <param name="offset">Destination start.</param>
    /// <param name="count">Requested byte ceiling.</param>
    /// <returns>The actual generated count.</returns>
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <summary>Generates only the requested bounded window and exposes controlled original-source failures.</summary>
    /// <param name="buffer">Borrowed destination.</param>
    /// <returns>The actual generated count, or zero at the original extent's end.</returns>
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ReadCalls++;
        MaximumRequested = Math.Max(MaximumRequested, buffer.Length);
        var count = (int)Math.Min(Math.Min(buffer.Length, _maximumRead), Math.Max(0, Length - _position));
        for (var index = 0; index < count; index++)
        {
            var relative = _position + index - _origin;
            if (relative < 0)
            {
                buffer[index] = 0xFE;
            }
            else if (relative < _prefix.Length)
            {
                buffer[index] = _prefix[(int)relative];
            }
            else
            {
                buffer[index] = GeneratedByte?.Invoke(relative) ?? 0xA5;
            }
        }
        _position += count;
        BytesRead += count;
        if (count > 0)
        {
            AfterRead?.Invoke();
        }
        return count;
    }

    /// <summary>Moves a permitted absolute coordinate without allocating or generating the skipped payload.</summary>
    /// <param name="offset">Relative movement.</param>
    /// <param name="origin">Coordinate origin.</param>
    /// <returns>The new absolute position.</returns>
    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = checked((origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => _position,
            SeekOrigin.End => Length,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        }) + offset);
        return _position;
    }

    /// <summary>Performs no work for immutable input.</summary>
    public override void Flush() { }

    /// <summary>Rejects resizing generated input.</summary>
    /// <param name="value">Forbidden length.</param>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Rejects replacing generated bytes.</summary>
    /// <param name="buffer">Forbidden bytes.</param>
    /// <param name="offset">Their start.</param>
    /// <param name="count">Their count.</param>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Records explicit caller retirement and preserves the base stream lifecycle.</summary>
    /// <param name="disposing">Whether managed retirement was requested.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            IsDisposed = true;
        }
        base.Dispose(disposing);
    }
}
