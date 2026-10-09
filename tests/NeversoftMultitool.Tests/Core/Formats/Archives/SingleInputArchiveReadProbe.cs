namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Observes bounded reads and simulates a payload becoming short after its metadata has been listed.</summary>
/// <param name="bytes">The independent, complete synthetic archive held by this cursor.</param>
internal sealed class SingleInputArchiveReadProbe(byte[] bytes) : MemoryStream(bytes, writable: false)
{
    private readonly byte[] _buffer = new byte[4093];

    /// <summary>Gets the largest read request without conflating it with the returned short-read count.</summary>
    internal int MaximumRead { get; private set; }

    /// <summary>Gets whether production closed this borrowed cursor.</summary>
    internal bool WasDisposed { get; private set; }

    /// <summary>Gets or sets a payload interval whose tail reads return EOF without changing advertised metadata.</summary>
    internal (long Start, long End, long ReadableEnd)? TruncatedRange { get; set; }

    /// <summary>Returns short reads, requiring bounded requests and honoring the optional payload-only EOF.</summary>
    /// <param name="buffer">The requested destination whose full length determines the allocation admission check.</param>
    /// <returns>At most 4093 bytes, or zero at the truncated payload's readable end.</returns>
    public override int Read(Span<byte> buffer)
    {
        MaximumRead = Math.Max(MaximumRead, buffer.Length);
        if (buffer.Length > 64 * 1024)
        {
            throw new InvalidOperationException("Archive extraction requested a whole payload read.");
        }
        var count = Math.Min(buffer.Length, _buffer.Length);
        if (TruncatedRange is { } range && Position >= range.Start && Position < range.End)
        {
            count = (int)Math.Min(count, Math.Max(0, range.ReadableEnd - Position));
        }
        var read = base.Read(_buffer, 0, count);
        _buffer.AsSpan(0, read).CopyTo(buffer);
        return read;
    }

    /// <summary>Routes array reads through the same short-read and allocation checks.</summary>
    /// <param name="buffer">The borrowed destination array.</param>
    /// <param name="offset">Its first writable position.</param>
    /// <param name="count">The requested maximum length.</param>
    /// <returns>The observed short-read count.</returns>
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>Routes asynchronous copies through the same observed cursor without creating background work.</summary>
    /// <param name="buffer">The borrowed destination memory.</param>
    /// <param name="cancellationToken">The current entry's read token.</param>
    /// <returns>The immediate observed result, or cancellation before accessing the cursor.</returns>
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(buffer.Span));
    }

    /// <summary>Records the caller's final closure while preserving the usual stream behavior.</summary>
    /// <param name="disposing">Whether owned managed resources are being released.</param>
    protected override void Dispose(bool disposing)
    {
        WasDisposed = true;
        base.Dispose(disposing);
    }
}
