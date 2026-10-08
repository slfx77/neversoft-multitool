namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Supplies small forward-only PCM fragments and independently controlled decoder EOF validation.</summary>
internal sealed class Vid1PlaybackTestStream(byte[] bytes) : Stream
{
    private int _position;

    /// <summary>Maximum bytes returned by one read, independent of the caller's requested buffer.</summary>
    internal int MaximumReadBytes { get; init; } = int.MaxValue;
    /// <summary>Optional held work entered before each read, including EOF.</summary>
    internal Func<CancellationToken, Task>? BeforeRead { get; set; }
    /// <summary>Optional external decoder completion that must succeed before byte EOF can be reported.</summary>
    internal Task? EofValidation { get; init; }
    /// <summary>An exact decoder error reported at the byte endpoint instead of successful EOF.</summary>
    internal Exception? EofFailure { get; init; }
    /// <summary>Signals that all available bytes have been consumed and decoder completion is being verified.</summary>
    internal TaskCompletionSource EofReached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Total requested reads, including held or failed reads.</summary>
    internal int ReadCalls { get; private set; }
    /// <summary>The largest borrowed read buffer requested by production.</summary>
    internal int MaximumRequest { get; private set; }
    /// <summary>The number of source bytes consumed without exposing a seekable stream position.</summary>
    internal int BytesRead => _position;
    /// <summary>Whether the stream's actual owner has released it.</summary>
    internal bool WasDisposed { get; private set; }

    /// <inheritdoc />
    public override bool CanRead => !WasDisposed;
    /// <inheritdoc />
    public override bool CanSeek => false;
    /// <inheritdoc />
    public override bool CanWrite => false;
    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();
    /// <inheritdoc />
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>Returns available bytes while leaving partial-frame assembly and success publication to production.</summary>
    /// <param name="buffer">The borrowed destination.</param>
    /// <param name="cancellationToken">Cancels the actual pending operation.</param>
    /// <returns>Fragment bytes or verified successful EOF.</returns>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(WasDisposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        ReadCalls++;
        MaximumRequest = Math.Max(MaximumRequest, buffer.Length);
        if (BeforeRead is { } operation)
        {
            await operation(cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
        var count = Math.Min(Math.Min(buffer.Length, MaximumReadBytes), bytes.Length - _position);
        if (count == 0)
        {
            EofReached.TrySetResult();
            if (EofValidation is { } validation)
            {
                await validation.WaitAsync(cancellationToken);
            }
            if (EofFailure is { } failure)
            {
                throw failure;
            }
            return 0;
        }
        bytes.AsMemory(_position, count).CopyTo(buffer);
        _position += count;
        return count;
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        WasDisposed = true;
        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override void Flush() => throw new NotSupportedException();
    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
