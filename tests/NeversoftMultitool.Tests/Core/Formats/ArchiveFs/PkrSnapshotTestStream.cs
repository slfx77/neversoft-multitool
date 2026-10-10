namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Exposes only fragmented forward reads over bounded independent fixture bytes.</summary>
internal sealed class PkrSnapshotTestStream : Stream
{
    private readonly byte[] _bytes;
    private readonly int _fragment;
    private int _position;
    private bool _disposed;

    /// <summary>Creates a readable cursor without exposing length or seek metadata.</summary>
    /// <param name="bytes">The borrowed fixture bytes, never modified.</param>
    /// <param name="fragment">The maximum number of bytes supplied by one read.</param>
    internal PkrSnapshotTestStream(byte[] bytes, int fragment)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fragment);
        _bytes = bytes;
        _fragment = fragment;
    }

    /// <summary>Gets the actual source bytes consumed.</summary>
    internal int BytesRead => _position;

    /// <summary>Gets the number of nonempty read requests, including EOF probes.</summary>
    internal int ReadCalls { get; private set; }

    /// <summary>Gets the largest requested destination extent.</summary>
    internal int MaximumRequested { get; private set; }

    /// <summary>Gets the number of actual EOF observations.</summary>
    internal int EofReads { get; private set; }

    /// <summary>Gets the number of cursor retirements.</summary>
    internal int DisposeCalls { get; private set; }

    /// <summary>Gets an optional original failure thrown once the given source offset is reached.</summary>
    internal IOException? Failure { get; init; }

    /// <summary>Gets the first read-start offset that should throw the supplied failure.</summary>
    internal int FailureOffset { get; init; }

    /// <summary>Gets a same-stack observer invoked after each read, including actual EOF.</summary>
    internal Action<int>? AfterRead { get; init; }

    /// <inheritdoc />
    public override bool CanRead => !_disposed;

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

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
        {
            return 0;
        }
        ReadCalls++;
        MaximumRequested = Math.Max(MaximumRequested, buffer.Length);
        if (Failure is not null && _position >= FailureOffset)
        {
            throw Failure;
        }
        var count = Math.Min(Math.Min(buffer.Length, _fragment), _bytes.Length - _position);
        _bytes.AsSpan(_position, count).CopyTo(buffer);
        _position += count;
        if (count == 0)
        {
            EofReads++;
        }
        AfterRead?.Invoke(count);
        return count;
    }

    /// <inheritdoc />
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(buffer.Span));
    }

    /// <inheritdoc />
    public override void Flush() => ObjectDisposedException.ThrowIf(_disposed, this);

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            DisposeCalls++;
            _disposed = true;
        }
        base.Dispose(disposing);
    }
}
