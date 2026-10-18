namespace NeversoftMultitool.Tests.Core.Formats.Gob;

/// <summary>A caller-owned seekable test source with independent physical and advertised extents.</summary>
internal sealed class GobIndexStreamTestSource : Stream
{
    private readonly Func<long, byte> _byteAt;
    private readonly long _reportedLength;
    private readonly int _maximumRead;
    private long _position;

    /// <summary>Exposes literal bytes without copying them into another encoded array.</summary>
    /// <param name="bytes">The independent literal fixture.</param>
    /// <param name="maximumRead">The largest successful read, including deliberately short reads.</param>
    /// <param name="reportedLength">An optional dishonest advertised length.</param>
    public GobIndexStreamTestSource(byte[] bytes, int maximumRead = int.MaxValue, long? reportedLength = null)
        : this(bytes.LongLength, position => bytes[(int)position], maximumRead, reportedLength)
    {
    }

    /// <summary>Generates a bounded test table without retaining its encoded representation.</summary>
    /// <param name="physicalLength">The number of bytes actually readable before EOF.</param>
    /// <param name="byteAt">Returns one independently constructed byte at an absolute position.</param>
    /// <param name="maximumRead">The maximum number of bytes returned by a read.</param>
    /// <param name="reportedLength">The advertised stream length, defaulting to actual extent.</param>
    public GobIndexStreamTestSource(long physicalLength, Func<long, byte> byteAt,
        int maximumRead = int.MaxValue, long? reportedLength = null)
    {
        PhysicalLength = physicalLength;
        _byteAt = byteAt;
        _maximumRead = maximumRead;
        _reportedLength = reportedLength ?? physicalLength;
    }

    /// <summary>The current physical extent, which a test may shorten after first-pass verification.</summary>
    public long PhysicalLength { get; set; }

    /// <summary>Whether the parser incorrectly disposed its borrowed input.</summary>
    public bool Disposed { get; private set; }

    /// <summary>Whether this source advertises read support.</summary>
    public bool Readable { get; init; } = true;

    /// <summary>Whether this source advertises seek support.</summary>
    public bool Seekable { get; init; } = true;

    /// <summary>The number of read attempts, including EOF and fault attempts.</summary>
    public int ReadCalls { get; private set; }

    /// <summary>The number of actual bytes delivered, excluding EOF attempts.</summary>
    public long BytesRead { get; private set; }

    /// <summary>The largest requested source read, independent of short-read behavior.</summary>
    public int MaximumRequestedRead { get; private set; }

    /// <summary>The number of explicit position changes made by the parser or test.</summary>
    public int PositionChanges { get; private set; }

    /// <summary>The read ordinal at which to throw the exact supplied I/O failure.</summary>
    public int FailureReadCall { get; init; }

    /// <summary>The exact failure instance retained by the caller.</summary>
    public IOException? Failure { get; init; }

    /// <summary>An optional synchronous observation after a successful read, including EOF.</summary>
    public Action? AfterRead { get; set; }

    /// <summary>An optional observation after the parser seeks back for its second pass.</summary>
    public Action? AfterPositionChange { get; set; }

    /// <inheritdoc />
    public override bool CanRead => Readable && !Disposed;

    /// <inheritdoc />
    public override bool CanSeek => Seekable && !Disposed;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => _reportedLength;

    /// <inheritdoc />
    public override long Position
    {
        get => _position;
        set
        {
            _position = value;
            PositionChanges++;
            AfterPositionChange?.Invoke();
        }
    }

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        ReadCalls++;
        MaximumRequestedRead = Math.Max(MaximumRequestedRead, buffer.Length);
        if (ReadCalls == FailureReadCall && Failure is not null)
        {
            throw Failure;
        }
        var available = Math.Max(0, PhysicalLength - _position);
        var count = (int)Math.Min(Math.Min(buffer.Length, _maximumRead), available);
        for (var i = 0; i < count; i++)
        {
            buffer[i] = _byteAt(_position + i);
        }
        _position += count;
        BytesRead += count;
        AfterRead?.Invoke();
        return count;
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        return Read(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            SeekOrigin.End => Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        return Position;
    }

    /// <inheritdoc />
    public override void Flush()
    {
    }

    /// <inheritdoc />
    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count)
    {
        throw new NotSupportedException();
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }
}
