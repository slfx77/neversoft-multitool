namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Observes short reads and rejects compressed-payload access when a test permits metadata only.</summary>
internal sealed class StrObservedStream : Stream
{
    private readonly MemoryStream _inner;

    /// <summary>Borrows fixture bytes for read/seek observations.</summary>
    /// <param name="data">Immutable synthetic input.</param>
    internal StrObservedStream(byte[] data) => _inner = new MemoryStream(data, writable: false);

    /// <summary>Whether reads must stay in each normalized sector's first 40 bytes.</summary>
    internal bool HeadersOnly { get; set; }
    /// <summary>The largest actual short read returned.</summary>
    internal int MaximumRead { get; init; } = int.MaxValue;
    /// <summary>A hook that can cancel a request immediately after a successful read.</summary>
    internal Action? AfterRead { get; set; }
    /// <summary>Total source bytes read, excluding seeks.</summary>
    internal long BytesRead { get; private set; }
    /// <summary>The largest requested read size.</summary>
    internal int MaximumRequest { get; private set; }
    /// <summary>Whether a caller disposed the borrowed stream.</summary>
    internal bool WasDisposed { get; private set; }
    /// <inheritdoc />
    public override bool CanRead => _inner.CanRead;
    /// <inheritdoc />
    public override bool CanSeek => _inner.CanSeek;
    /// <inheritdoc />
    public override bool CanWrite => false;
    /// <inheritdoc />
    public override long Length => _inner.Length;
    /// <inheritdoc />
    public override long Position { get => _inner.Position; set => _inner.Position = value; }

    /// <summary>Reads a short range, optionally rejecting any payload bytes, then invokes the test hook.</summary>
    /// <param name="buffer">Caller destination.</param><returns>Actual bytes returned.</returns>
    public override int Read(Span<byte> buffer)
    {
        MaximumRequest = Math.Max(MaximumRequest, buffer.Length);
        if (HeadersOnly && Position % 2336 + buffer.Length > 40)
            throw new InvalidOperationException("Metadata scanning touched compressed payload bytes.");
        var read = _inner.Read(buffer[..Math.Min(MaximumRead, buffer.Length)]);
        BytesRead += read;
        AfterRead?.Invoke();
        return read;
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    /// <inheritdoc />
    public override void Flush() { }
    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    /// <summary>Records ownership release and disposes only the fixture-backed inner stream.</summary>
    /// <param name="disposing">Whether managed resources should be released.</param>
    protected override void Dispose(bool disposing)
    {
        WasDisposed = true;
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }
}
