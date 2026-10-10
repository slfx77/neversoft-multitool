namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Supplies a sparse deterministic extent and observes bounded reads without allocating its payload.</summary>
/// <param name="prefix">The literal initial bytes, followed by readable zero-filled sparse bytes.</param>
/// <param name="declaredLength">The length exposed through seekable metadata.</param>
/// <param name="actualLength">The real readable extent, independently adjustable to detect lying metadata.</param>
/// <param name="maximumRead">The maximum returned bytes per read, independent of the requested size.</param>
/// <param name="seekable">Whether the cursor admits length, position and seek operations.</param>
internal sealed class BinkProbeTestStream(byte[] prefix, long declaredLength, long? actualLength = null,
    int maximumRead = 7, bool seekable = true) : Stream
{
    private long _position;

    /// <summary>Gets or sets independently reported metadata to simulate growth during inspection.</summary>
    internal long ReportedLength { get; set; } = declaredLength;
    /// <summary>Gets the readable sparse extent, which is not inferred from reported metadata.</summary>
    internal long ActualLength { get; } = actualLength ?? declaredLength;
    /// <summary>Gets the total bytes actually delivered to the caller.</summary>
    internal long BytesRead { get; private set; }
    /// <summary>Gets how many delivered bytes were beyond the supplied metadata prefix.</summary>
    internal long PayloadBytesRead { get; private set; }
    /// <summary>Gets the largest requested read buffer, independent of fragmentation.</summary>
    internal int MaximumRequested { get; private set; }
    /// <summary>Gets the number of first disposal attempts, including a deliberate close fault.</summary>
    internal int DisposeCount { get; private set; }
    /// <summary>Gets whether the request owner closed the cursor.</summary>
    internal bool Closed { get; private set; }
    /// <summary>Gets whether an injected read exception has been raised.</summary>
    internal bool ReadFailureRaised { get; private set; }
    /// <summary>Gets or sets the original exception raised once the configured byte boundary is reached.</summary>
    internal Exception? ReadFailure { get; init; }
    /// <summary>Gets the successful-byte boundary after which the next read raises the original exception.</summary>
    internal long FailAfterBytes { get; init; } = long.MaxValue;
    /// <summary>Gets the independent exception raised by the first cursor disposal.</summary>
    internal Exception? CloseFailure { get; init; }
    /// <summary>Gets or sets the callback after each read, including EOF, for deterministic cancellation.</summary>
    internal Action<int>? AfterRead { get; set; }
    /// <summary>Gets or sets a position callback for deterministic restoration failure.</summary>
    internal Action<long>? BeforePositionSet { get; set; }

    /// <inheritdoc />
    public override bool CanRead => !Closed;
    /// <inheritdoc />
    public override bool CanSeek => seekable && !Closed;
    /// <inheritdoc />
    public override bool CanWrite => false;
    /// <inheritdoc />
    public override long Length => seekable ? ReportedLength : throw new NotSupportedException();
    /// <inheritdoc />
    public override long Position
    {
        get => seekable ? _position : throw new NotSupportedException();
        set
        {
            ObjectDisposedException.ThrowIf(Closed, this);
            if (!seekable)
            {
                throw new NotSupportedException();
            }

            ArgumentOutOfRangeException.ThrowIfNegative(value);
            BeforePositionSet?.Invoke(value);
            _position = value;
        }
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(Closed, this);
        MaximumRequested = Math.Max(MaximumRequested, buffer.Length);
        if (BytesRead >= FailAfterBytes && ReadFailure is { } failure)
        {
            ReadFailureRaised = true;
            throw failure;
        }

        var count = (int)Math.Min(Math.Min(buffer.Length, maximumRead), Math.Max(0, ActualLength - _position));
        var output = buffer[..count];
        output.Clear();
        if (_position < prefix.Length)
        {
            var copied = (int)Math.Min(count, prefix.Length - _position);
            prefix.AsSpan((int)_position, copied).CopyTo(output);
        }

        PayloadBytesRead += Math.Max(0, _position + count - Math.Max(_position, prefix.Length));
        _position += count;
        BytesRead += count;
        AfterRead?.Invoke(count);
        return count;
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => checked(_position + offset),
            SeekOrigin.End => checked(Length + offset),
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        Position = target;
        return _position;
    }

    /// <summary>Records one retirement attempt and raises a deliberate close failure only once.</summary>
    /// <param name="disposing">Whether the managed cursor may retire.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !Closed)
        {
            Closed = true;
            DisposeCount++;
            if (CloseFailure is { } failure)
            {
                throw failure;
            }
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override void Flush() => throw new NotSupportedException();
    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
