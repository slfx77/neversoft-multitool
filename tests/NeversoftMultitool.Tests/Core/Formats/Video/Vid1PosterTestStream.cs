namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Provides bounded synthetic short reads and records borrowed-stream ownership without allocating a sparse tail.</summary>
internal sealed class Vid1PosterTestStream : Stream
{
    private readonly byte[] _data;
    private readonly long _length;
    private long _position;

    /// <summary>Borrows a byte prefix and optionally exposes a zero-filled logical tail.</summary>
    /// <param name="data">The synthetic container prefix.</param>
    /// <param name="length">The logical stream length, or null for the exact byte count.</param>
    public Vid1PosterTestStream(byte[] data, long? length = null)
    {
        _data = data;
        _length = length ?? data.Length;
    }

    /// <summary>Whether read capability is advertised to the caller.</summary>
    public bool Readable { get; init; } = true;
    /// <summary>Whether seeking is advertised to the caller.</summary>
    public bool Seekable { get; init; } = true;
    /// <summary>The maximum bytes returned by any successful read.</summary>
    public int MaximumRead { get; init; } = int.MaxValue;
    /// <summary>The exclusive position at which attempted reads fail rather than touching forbidden payload bytes.</summary>
    public long ReadLimit { get; init; } = long.MaxValue;
    /// <summary>The actual readable end when a test needs EOF before the advertised stream length.</summary>
    public long EofAt { get; init; } = long.MaxValue;
    /// <summary>A test callback invoked immediately before each actual read.</summary>
    public Action? BeforeRead { get; set; }
    /// <summary>The number of bytes actually returned, excluding skipped stream regions.</summary>
    public long BytesRead { get; private set; }
    /// <summary>The farthest actual read end, excluding seeks.</summary>
    public long MaximumReadEnd { get; private set; }
    /// <summary>Whether any caller disposed the borrowed stream.</summary>
    public bool WasDisposed { get; private set; }
    /// <summary>Reports the configured readable capability.</summary>
    public override bool CanRead => Readable && !WasDisposed;
    /// <summary>Reports the configured seek capability.</summary>
    public override bool CanSeek => Seekable && !WasDisposed;
    /// <summary>The synthetic stream never accepts writes.</summary>
    public override bool CanWrite => false;
    /// <summary>The configured logical length without allocating its tail.</summary>
    public override long Length => _length;
    /// <summary>Gets or sets the seek position without changing actual read statistics.</summary>
    public override long Position
    {
        get => _position;
        set => _position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>Returns a short synthetic read while recording exactly which bytes were touched.</summary>
    /// <param name="buffer">The caller-owned destination.</param>
    /// <returns>The bytes actually written to the destination.</returns>
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(WasDisposed, this);
        if (!Readable) throw new NotSupportedException();
        BeforeRead?.Invoke();
        var count = (int)Math.Min(Math.Min(buffer.Length, MaximumRead), Math.Max(0, Math.Min(_length, EofAt) - _position));
        if (_position + count > ReadLimit) throw new InvalidOperationException("The reader touched a forbidden payload region.");
        buffer[..count].Clear();
        var available = (int)Math.Min(count, Math.Max(0L, _data.Length - _position));
        if (available > 0) _data.AsSpan(checked((int)_position), available).CopyTo(buffer);
        _position += count;
        BytesRead += count;
        MaximumReadEnd = Math.Max(MaximumReadEnd, _position);
        return count;
    }

    /// <summary>Forwards array reads through the same observed short-read implementation.</summary>
    /// <param name="buffer">The caller destination array.</param><param name="offset">Its first destination index.</param>
    /// <param name="count">Its requested byte count.</param><returns>The actual bytes read.</returns>
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>Moves within the logical stream without reading payloads.</summary>
    /// <param name="offset">The signed offset from the chosen origin.</param><param name="origin">The seek origin.</param>
    /// <returns>The resulting absolute position.</returns>
    public override long Seek(long offset, SeekOrigin origin)
    {
        if (!Seekable) throw new NotSupportedException();
        Position = checked(offset + (origin switch { SeekOrigin.Begin => 0, SeekOrigin.Current => Position, SeekOrigin.End => Length, _ => throw new ArgumentOutOfRangeException(nameof(origin)) }));
        return Position;
    }

    /// <summary>Has no buffered writes to flush.</summary>
    public override void Flush() { }
    /// <summary>Rejects changing the synthetic length.</summary>
    /// <param name="value">The unsupported replacement length.</param>
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <summary>Rejects payload mutation.</summary>
    /// <param name="buffer">The unsupported source bytes.</param><param name="offset">The source offset.</param><param name="count">The source length.</param>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    /// <summary>Records explicit disposal for borrowed-stream assertions.</summary>
    /// <param name="disposing">Whether managed teardown was requested.</param>
    protected override void Dispose(bool disposing)
    {
        WasDisposed = true;
        base.Dispose(disposing);
    }
}
