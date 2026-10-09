namespace NeversoftMultitool.Tests.Core.BinaryIO;

/// <summary>Observes bounded borrowed I/O while supplying short reads or an exact output failure.</summary>
internal sealed class LzssStreamProbe : Stream
{
    private readonly Stream _inner;
    private readonly int _readChunk;
    private readonly int _maximumRequest;
    private readonly Exception? _writeFailure;
    private readonly int _failureWriteCall;

    /// <summary>Wraps test-owned storage without changing its bytes or seek semantics.</summary>
    /// <param name="inner">The storage disposed with this test probe.</param>
    /// <param name="readChunk">Maximum bytes returned by one read.</param>
    /// <param name="maximumRequest">Largest permitted read or write request.</param>
    /// <param name="writeFailure">Optional exact exception raised at the selected write call.</param>
    /// <param name="failureWriteCall">One-based write call on which to fail.</param>
    internal LzssStreamProbe(Stream inner, int readChunk = int.MaxValue, int maximumRequest = 65536,
        Exception? writeFailure = null, int failureWriteCall = 1)
    {
        _inner = inner;
        _readChunk = readChunk;
        _maximumRequest = maximumRequest;
        _writeFailure = writeFailure;
        _failureWriteCall = failureWriteCall;
    }

    internal int ReadCalls { get; private set; }
    internal int WriteCalls { get; private set; }
    internal int MaximumReadRequest { get; private set; }
    internal int MaximumWriteRequest { get; private set; }
    internal bool IsDisposed { get; private set; }
    public override bool CanRead => !IsDisposed && _inner.CanRead;
    public override bool CanSeek => !IsDisposed && _inner.CanSeek;
    public override bool CanWrite => !IsDisposed && _inner.CanWrite;
    public override long Length => _inner.Length;

    /// <summary>Forwards cursor observations to the test storage.</summary>
    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    /// <summary>Applies the same short-read observation to array callers.</summary>
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>Records requested size and supplies an intentionally short physical read.</summary>
    public override int Read(Span<byte> buffer)
    {
        ReadCalls++;
        MaximumReadRequest = Math.Max(MaximumReadRequest, buffer.Length);
        if (buffer.Length > _maximumRequest)
        {
            throw new InvalidOperationException("Decoder requested an unbounded input read.");
        }
        return _inner.Read(buffer[..Math.Min(buffer.Length, _readChunk)]);
    }

    /// <summary>Applies the same bounded-write observation to array callers.</summary>
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    /// <summary>Records output request size and optionally throws the caller's exact failure.</summary>
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        WriteCalls++;
        MaximumWriteRequest = Math.Max(MaximumWriteRequest, buffer.Length);
        if (buffer.Length > _maximumRequest)
        {
            throw new InvalidOperationException("Decoder requested an unbounded output write.");
        }
        if (_writeFailure is not null && WriteCalls == _failureWriteCall)
        {
            throw _writeFailure;
        }
        _inner.Write(buffer);
    }

    /// <summary>Forwards flushing without adding behavior.</summary>
    public override void Flush() => _inner.Flush();

    /// <summary>Forwards seeking to the test storage.</summary>
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    /// <summary>Forwards resizing to the test storage.</summary>
    public override void SetLength(long value) => _inner.SetLength(value);

    /// <summary>Records explicit test retirement and then closes its storage.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            _inner.Dispose();
            IsDisposed = true;
        }
        base.Dispose(disposing);
    }
}
