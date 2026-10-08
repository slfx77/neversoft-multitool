namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Provides short asynchronous reads and observable failure/cancellation without allowing seeking or synchronous materialization.</summary>
internal sealed class VideoStagingTestStream : Stream
{
    private readonly byte[] _bytes;
    private readonly CancellationToken _expectedToken;
    private readonly int _chunkBytes;
    private readonly Func<Task>? _afterFirstRead;
    private readonly IOException? _failureAfterFirstRead;
    private int _position;

    /// <summary>Retains small independent bytes and optional behavior after the first delivered chunk.</summary>
    /// <param name="bytes">Independent test payload; no copy is needed for this read-only fixture.</param>
    /// <param name="expectedToken">The exact staging token required on every read.</param>
    /// <param name="chunkBytes">Maximum successful short-read length.</param>
    /// <param name="afterFirstRead">Optional asynchronous cancellation or fixture observation.</param>
    /// <param name="failureAfterFirstRead">Exact I/O failure thrown when another read is requested.</param>
    internal VideoStagingTestStream(byte[] bytes, CancellationToken expectedToken, int chunkBytes = 257,
        Func<Task>? afterFirstRead = null, IOException? failureAfterFirstRead = null)
    {
        _bytes = bytes;
        _expectedToken = expectedToken;
        _chunkBytes = chunkBytes;
        _afterFirstRead = afterFirstRead;
        _failureAfterFirstRead = failureAfterFirstRead;
    }

    /// <summary>The largest buffer requested by the staging implementation.</summary>
    internal int MaximumRequestedBytes { get; private set; }

    /// <summary>The number of asynchronous read requests, including EOF or failure.</summary>
    internal int Reads { get; private set; }

    /// <summary>Whether the input owner has disposed this stream.</summary>
    internal bool IsDisposed { get; private set; }

    /// <summary>Read access remains available until this fixture's owner disposes it.</summary>
    public override bool CanRead => !IsDisposed;

    /// <summary>Seeking is deliberately unsupported so staging must consume successive chunks.</summary>
    public override bool CanSeek => false;

    /// <summary>The fixture never accepts writes.</summary>
    public override bool CanWrite => false;

    /// <summary>A streaming source need not expose its total length.</summary>
    public override long Length => throw new NotSupportedException();

    /// <summary>Position access is unavailable on this nonseekable source.</summary>
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>Returns the next short chunk with the original token and optional deterministic post-read behavior.</summary>
    /// <param name="buffer">The caller's bounded destination.</param>
    /// <param name="cancellationToken">The exact token supplied to staging.</param>
    /// <returns>The copied count or zero at EOF.</returns>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        Assert.Equal(_expectedToken, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Reads++;
        MaximumRequestedBytes = Math.Max(MaximumRequestedBytes, buffer.Length);
        if (Reads > 1 && _failureAfterFirstRead is not null)
        {
            throw _failureAfterFirstRead;
        }
        var count = Math.Min(Math.Min(buffer.Length, _chunkBytes), _bytes.Length - _position);
        _bytes.AsMemory(_position, count).CopyTo(buffer);
        _position += count;
        if (Reads == 1 && _afterFirstRead is not null)
        {
            await _afterFirstRead();
        }
        return count;
    }

    /// <summary>Rejects accidental synchronous materialization by the asynchronous staging path.</summary>
    /// <param name="buffer">Unused destination.</param>
    /// <param name="offset">Unused offset.</param>
    /// <param name="count">Unused count.</param>
    /// <returns>This fixture always throws.</returns>
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Rejects repositioning on the deliberately nonseekable fixture.</summary>
    /// <param name="offset">Unused offset.</param>
    /// <param name="origin">Unused origin.</param>
    /// <returns>This fixture always throws.</returns>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <summary>Rejects writes to the read-only fixture.</summary>
    /// <param name="buffer">Unused payload.</param>
    /// <param name="offset">Unused offset.</param>
    /// <param name="count">Unused count.</param>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Rejects resizing of the read-only fixture.</summary>
    /// <param name="value">Unused length.</param>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Rejects flushing because this fixture has no writable state.</summary>
    public override void Flush() => throw new NotSupportedException();

    /// <summary>Records input-owner disposal independently from production staging ownership.</summary>
    /// <param name="disposing">Whether the owner explicitly disposes the stream.</param>
    protected override void Dispose(bool disposing)
    {
        IsDisposed = true;
        base.Dispose(disposing);
    }
}
