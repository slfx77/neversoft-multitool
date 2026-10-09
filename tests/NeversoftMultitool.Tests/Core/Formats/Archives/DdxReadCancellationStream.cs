namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Triggers cancellation from a successful admitted payload read while delegating bounded-read observation.</summary>
internal sealed class DdxReadCancellationStream : Stream
{
    private readonly Stream _source;
    private readonly long _payloadStart;
    private readonly Action _onPayloadRead;
    private bool _disposed;

    /// <summary>Borrows the existing read probe and captures one callback for the first payload read.</summary>
    /// <param name="source">The caller-owned readable, seekable probe, retained through this wrapper's disposal.</param>
    /// <param name="payloadStart">The independently listed first payload offset, after all table fields.</param>
    /// <param name="onPayloadRead">Cancels the existing operation after its first actual payload read completes.</param>
    internal DdxReadCancellationStream(Stream source, long payloadStart, Action onPayloadRead)
    {
        _source = source;
        _payloadStart = payloadStart;
        _onPayloadRead = onPayloadRead;
    }

    /// <summary>Whether the captured first payload read has already invoked the callback.</summary>
    internal bool Triggered { get; private set; }

    /// <summary>Whether the still-borrowed underlying cursor remains readable.</summary>
    public override bool CanRead => !_disposed && _source.CanRead;
    /// <summary>Whether the still-borrowed underlying cursor remains seekable.</summary>
    public override bool CanSeek => !_disposed && _source.CanSeek;
    /// <summary>Writes are always prohibited through this read-only probe.</summary>
    public override bool CanWrite => false;
    /// <summary>The original cursor's unchanged physical length.</summary>
    public override long Length { get { EnsureOpen(); return _source.Length; } }
    /// <summary>The original cursor's shared position, used by the existing bounded range stream.</summary>
    public override long Position
    {
        get { EnsureOpen(); return _source.Position; }
        set { EnsureOpen(); _source.Position = value; }
    }

    /// <summary>Delegates a short read and invokes the captured callback only after an actual payload byte was read.</summary>
    /// <param name="buffer">The caller's bounded destination.</param>
    /// <returns>The exact short-read count from the original probe.</returns>
    public override int Read(Span<byte> buffer)
    {
        EnsureOpen();
        var position = _source.Position;
        var read = _source.Read(buffer);
        Observe(position, read);
        return read;
    }

    /// <summary>Routes array reads through the same payload observation.</summary>
    /// <param name="buffer">The borrowed destination.</param><param name="offset">Its writable start.</param>
    /// <param name="count">The requested maximum count.</param><returns>The delegated short-read count.</returns>
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>Delegates asynchronous reads with the exact token supplied by the admitted copy.</summary>
    /// <param name="buffer">The bounded borrowed destination.</param>
    /// <param name="cancellationToken">The read token; admitted DDX entries intentionally use a noncancelable copy.</param>
    /// <returns>The delegated read count after the optional first-payload callback completes.</returns>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        var position = _source.Position;
        var read = await _source.ReadAsync(buffer, cancellationToken);
        Observe(position, read);
        return read;
    }

    /// <summary>Moves the borrowed cursor without adding ownership or allocating a payload buffer.</summary>
    /// <param name="offset">The original seek displacement.</param><param name="origin">Its original reference point.</param>
    /// <returns>The underlying resulting position.</returns>
    public override long Seek(long offset, SeekOrigin origin) { EnsureOpen(); return _source.Seek(offset, origin); }

    /// <summary>Validates the still-open read-only wrapper; no output buffering exists to flush.</summary>
    public override void Flush() => EnsureOpen();

    /// <summary>Rejects changes to the original read-only archive length.</summary>
    /// <param name="value">The rejected new length.</param>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Rejects writes to the original read-only archive.</summary>
    /// <param name="buffer">The rejected bytes.</param><param name="offset">Their proposed start.</param>
    /// <param name="count">Their proposed length.</param>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Closes only this wrapper, leaving the borrowed read probe with its original caller.</summary>
    /// <param name="disposing">Whether the wrapper's managed lifetime is ending.</param>
    protected override void Dispose(bool disposing)
    {
        _disposed = true;
        base.Dispose(disposing);
    }

    /// <summary>Invokes the callback once after a successful read starting inside the payload region.</summary>
    /// <param name="position">The original read start, captured before advancing the cursor.</param>
    /// <param name="read">The actual read count.</param>
    private void Observe(long position, int read)
    {
        if (!Triggered && read > 0 && position >= _payloadStart)
        {
            Triggered = true;
            _onPayloadRead();
        }
    }

    /// <summary>Rejects access after this wrapper closes without inspecting or disposing its original probe.</summary>
    private void EnsureOpen() => ObjectDisposedException.ThrowIf(_disposed, this);
}
