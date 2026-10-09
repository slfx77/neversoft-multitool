namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Observes bounded short reads and exact borrowed-input retirement without changing archive metadata.</summary>
internal sealed class QZipExtractionReadProbe : MemoryStream
{
    private readonly byte[] _readBuffer = new byte[4093];

    /// <summary>Borrows the independently authored fixture bytes through a read-only cursor.</summary>
    /// <param name="bytes">The complete synthetic local-header archive.</param>
    internal QZipExtractionReadProbe(byte[] bytes) : base(bytes, writable: false) { }

    /// <summary>Gets the largest encoded read requested by the parser or extraction path.</summary>
    internal int MaximumRead { get; private set; }

    /// <summary>Gets whether production closed this caller-owned stream.</summary>
    internal bool WasDisposed { get; private set; }

    /// <summary>Gets or sets the optional absolute source position at which an exact I/O failure is injected.</summary>
    internal long? FailureOffset { get; init; }

    /// <summary>Gets or sets one encoded range whose reads must never include an adjacent local header.</summary>
    internal (long Start, long End)? ProtectedRange { get; init; }

    /// <summary>Gets or sets an observer invoked after a read with its original source position and actual count.</summary>
    internal Action<long, int>? AfterRead { get; init; }

    /// <summary>Gets the exception whose identity must survive range restoration and staged cleanup.</summary>
    internal IOException Failure { get; } = new("original encoded read failure");

    /// <summary>Returns deliberately short reads and rejects any whole-payload request above the fixed bound.</summary>
    /// <param name="buffer">The destination requested by production.</param>
    /// <returns>At most 4093 encoded bytes.</returns>
    public override int Read(Span<byte> buffer)
    {
        MaximumRead = Math.Max(MaximumRead, buffer.Length);
        if (buffer.Length > 64 * 1024)
        {
            throw new InvalidOperationException("The extraction requested an unbounded payload read.");
        }
        if (FailureOffset is { } failureOffset && Position >= failureOffset)
        {
            throw Failure;
        }
        var position = Position;
        if (ProtectedRange is { } range && position >= range.Start && position < range.End &&
            buffer.Length > range.End - position)
        {
            throw new InvalidOperationException("The decoder read escaped the encoded entry.");
        }
        var read = base.Read(_readBuffer, 0, Math.Min(buffer.Length, _readBuffer.Length));
        _readBuffer.AsSpan(0, read).CopyTo(buffer);
        AfterRead?.Invoke(position, read);
        return read;
    }

    /// <summary>Routes array reads through the same bounded observation.</summary>
    /// <param name="buffer">The caller's array.</param>
    /// <param name="offset">The first destination byte.</param>
    /// <param name="count">The requested maximum bytes.</param>
    /// <returns>The observed short-read count.</returns>
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>Routes asynchronous decoder reads through the same synchronous fixture without background work.</summary>
    /// <param name="buffer">The borrowed destination.</param>
    /// <param name="cancellationToken">The operation's current read token.</param>
    /// <returns>The immediately observed read count.</returns>
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(buffer.Span));
    }

    /// <summary>Records final closure while preserving ordinary in-memory stream disposal.</summary>
    /// <param name="disposing">Whether managed disposal was requested.</param>
    protected override void Dispose(bool disposing)
    {
        WasDisposed = true;
        base.Dispose(disposing);
    }
}
