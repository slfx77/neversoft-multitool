namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>A bounded synthetic source with deterministic read, cancellation and first-close faults.</summary>
/// <param name="bytes">Borrowed immutable fixture bytes.</param><param name="seekable">The advertised seek capability.</param>
internal sealed class EncodedVideoTestCursor(byte[] bytes, bool seekable = false) : Stream
{
    /// <summary>The next fixture offset.</summary>
    private int _position;
    /// <summary>Whether a successful source retirement has occurred.</summary>
    private bool _disposed;
    /// <summary>An optional cancellation action after the first admitted read.</summary>
    internal Action? AfterFirstRead { get; init; }
    /// <summary>An exact exception injected by source reads.</summary>
    internal IOException? ReadFailure { get; init; }
    /// <summary>An exact exception injected only by the first close attempt.</summary>
    internal IOException? FirstCleanupFailure { get; init; }
    /// <summary>The count of source close attempts, including an injected failure.</summary>
    internal int DisposalAttempts { get; private set; }
    /// <summary>The largest borrowed read request, used to verify bounded staging.</summary>
    internal int MaximumRequestedBytes { get; private set; }
    /// <summary>The number of actual fixture bytes read.</summary>
    internal int BytesRead => _position;
    /// <summary>The number of forbidden length or position observations.</summary>
    internal int MetadataReads { get; private set; }
    /// <summary>Whether this cursor still admits reads.</summary>
    public override bool CanRead => !_disposed;
    /// <summary>The advertised seek capability; staging must not require it.</summary>
    public override bool CanSeek => seekable;
    /// <summary>False because input writes are unsupported.</summary>
    public override bool CanWrite => false;
    /// <summary>Rejects length queries so unknown source lengths remain supported.</summary>
    public override long Length { get { MetadataReads++; throw new NotSupportedException(); } }
    /// <summary>Rejects position access because only forward reads belong to this fixture.</summary>
    public override long Position
    {
        get { MetadataReads++; throw new NotSupportedException(); }
        set => throw new NotSupportedException();
    }
    /// <summary>Delegates array reads to the same bounded span path.</summary>
    /// <param name="buffer">Borrowed destination.</param><param name="offset">Start index.</param><param name="count">Maximum count.</param>
    /// <returns>The actual copied count.</returns>
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    /// <summary>Copies bounded fixture bytes and invokes a single deterministic post-read action.</summary>
    /// <param name="buffer">Borrowed destination.</param><returns>The actual copied count.</returns>
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (ReadFailure is not null)
        {
            throw ReadFailure;
        }
        MaximumRequestedBytes = Math.Max(MaximumRequestedBytes, buffer.Length);
        var count = Math.Min(buffer.Length, bytes.Length - _position);
        bytes.AsSpan(_position, count).CopyTo(buffer);
        _position += count;
        if (_position == count && count > 0)
        {
            AfterFirstRead?.Invoke();
        }
        return count;
    }
    /// <summary>Performs the same immediate controlled read using the caller's cancellation token.</summary>
    /// <param name="buffer">Borrowed destination.</param><param name="cancellationToken">Original token.</param>
    /// <returns>The controlled read completion.</returns>
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(buffer.Span));
    }
    /// <summary>Retires once after an optional first failure, permitting a meaningful ordered retry.</summary>
    /// <param name="disposing">Whether managed cursor cleanup was requested.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposalAttempts++;
#pragma warning disable S3877 // This fixture intentionally tests failed cursor retirement and a later ordered retry.
            if (DisposalAttempts == 1 && FirstCleanupFailure is not null)
            {
                throw FirstCleanupFailure;
            }
#pragma warning restore S3877
            _disposed = true;
        }
        base.Dispose(disposing);
    }
    /// <summary>Rejects flushing a read-only fixture.</summary><exception cref="NotSupportedException">Always thrown.</exception>
    public override void Flush() => throw new NotSupportedException();
    /// <summary>Rejects source seeking.</summary><param name="offset">Unused offset.</param><param name="origin">Unused origin.</param>
    /// <returns>No position.</returns><exception cref="NotSupportedException">Always thrown.</exception>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    /// <summary>Rejects changing source length.</summary><param name="value">Unused length.</param>
    /// <exception cref="NotSupportedException">Always thrown.</exception>
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <summary>Rejects writes.</summary><param name="buffer">Unused bytes.</param><param name="offset">Unused offset.</param>
    /// <param name="count">Unused count.</param><exception cref="NotSupportedException">Always thrown.</exception>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
