namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Generates deterministic encoded bytes with short forward-only reads and retryable disposal failures.</summary>
internal sealed class AudioPlaybackTestStream(int length, int maximumRead = 8191) : Stream
{
    private int _position;
    internal int MaximumRequest { get; private set; }
    internal int BytesRead => _position;
    internal int DisposeAttempts { get; private set; }
    internal int DisposeFailures { get; set; }
    internal bool IsDisposed { get; private set; }
    internal Action? AfterRead { get; set; }
    internal Action? BeforeDispose { get; set; }
    public override bool CanRead => !IsDisposed;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    /// <summary>Reads a bounded portion of the deterministic original payload.</summary>
    /// <param name="buffer">The borrowed destination.</param>
    /// <returns>The next short read, or zero at EOF.</returns>
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        MaximumRequest = Math.Max(MaximumRequest, buffer.Length);
        var count = Math.Min(Math.Min(buffer.Length, maximumRead), length - _position);
        for (var index = 0; index < count; index++)
        {
            buffer[index] = (byte)((_position + index) % 251);
        }
        _position += count;
        AfterRead?.Invoke();
        return count;
    }

    /// <summary>Forwards array reads to the observed bounded cursor.</summary>
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>Observes cancellation before performing one short read.</summary>
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(buffer.Span));
    }

    /// <summary>Allows failure before retiring the stream so its owner can explicitly retry.</summary>
    /// <param name="disposing">Whether disposal was explicitly requested.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            DisposeAttempts++;
            BeforeDispose?.Invoke();
            if (DisposeFailures > 0)
            {
                DisposeFailures--;
                throw new IOException("Observed stream retirement failed.");
            }
            IsDisposed = true;
        }
        base.Dispose(disposing);
    }

    /// <summary>Rejects writing to a borrowed encoded source.</summary>
    public override void Flush() => throw new NotSupportedException();

    /// <summary>Rejects seeking so preparation must consume forward reads through EOF.</summary>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <summary>Rejects source mutation.</summary>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Rejects source writes.</summary>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
