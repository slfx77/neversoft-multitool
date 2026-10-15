namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Observes one complete companion during existing synchronous capture without owning another source or snapshot.</summary>
/// <remarks>The exact opened cursor is owned here and its source lease stays with the existing thumbnail operation.
/// Reads are sequential and bounded by the admitted original extent. Failed close remains retryable through this same stream.</remarks>
/// <param name="input">Exact original cursor whose ownership transfers without another open or source lease.</param>
/// <param name="observer">Borrowed transcript owner, used only by synchronous reads and failure observations.</param>
/// <param name="length">The validated complete extent at offset zero.</param>
/// <param name="cancellationToken">Original capture token checked before and after bounded reads.</param>
internal sealed class MeshThumbnailCompanionStream(Stream input, MeshThumbnailIdentitySource observer,
    long length, CancellationToken cancellationToken) : Stream
{
    private long _position;
    private bool _closing;
    private bool _disposed;

    /// <inheritdoc />
    public override bool CanRead => !_closing && input.CanRead;
    /// <inheritdoc />
    public override bool CanSeek => false;
    /// <inheritdoc />
    public override bool CanWrite => false;
    /// <inheritdoc />
    public override long Length => length;
    /// <inheritdoc />
    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException("Observed companion capture is sequential.");
    }

    /// <summary>Reads and hashes the same original bytes once, without retaining the caller's buffer.</summary>
    /// <param name="buffer">The bounded destination supplied by existing snapshot capture.</param>
    /// <returns>The original read count, or zero after the admitted complete extent.</returns>
    public override int Read(Span<byte> buffer)
    {
        try
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            cancellationToken.ThrowIfCancellationRequested();
            var requested = (int)Math.Min(buffer.Length, length - _position);
            if (requested == 0)
            {
                return 0;
            }
            var count = input.Read(buffer[..requested]);
            if (count == 0)
            {
                throw new EndOfStreamException("The companion ended before its captured extent.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            observer.ObserveCompanionBytes(buffer[..count]);
            _position += count;
            return count;
        }
        catch
        {
            observer.FailCompanionRead();
            throw;
        }
    }

    /// <summary>Forwards the standard array overload to the same single-read observation path.</summary>
    /// <param name="buffer">The borrowed destination array.</param><param name="offset">Destination offset.</param>
    /// <param name="count">Maximum requested bytes.</param><returns>The original read count.</returns>
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>Retires the exact opened cursor before permitting identity publication; a failed close remains retryable.</summary>
    /// <param name="disposing">Whether the existing stream owner requested managed cleanup.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _closing = true;
            try
            {
                input.Dispose();
            }
            catch
            {
                observer.FailCompanionRead();
                throw;
            }
            _disposed = true;
            observer.RetireCompanionRead(_position == length);
        }
        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override void Flush()
    {
        // Read-only observation has no buffered output to flush.
    }
    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException("Observed companion capture is sequential.");
    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException("Observed companions are read-only.");
    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("Observed companions are read-only.");
}
