using System.Runtime.CompilerServices;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Owns a test cursor and observes fragmented reads, retirement and injected input failures.</summary>
/// <param name="input">The inner cursor retired when this wrapper closes.</param>
/// <param name="maximumRead">The maximum bytes returned by any read.</param>
/// <param name="exposeLength">Whether length and position metadata are available.</param>
internal sealed class WavePassThroughTestStream(Stream input, int maximumRead = 7, bool exposeLength = true)
    : Stream
{
    /// <summary>Overrides the reported complete source length to simulate growth or truncation after capture.</summary>
    internal long? ReportedLength { get; init; }
    /// <summary>Runs after a successful read, allowing cancellation at a deterministic byte boundary.</summary>
    internal Action<long>? AfterRead { get; init; }
    /// <summary>Injects this exact exception once the successful read count reaches the configured byte boundary.</summary>
    internal Exception? ReadFailure { get; init; }
    /// <summary>The successful-byte boundary after which the next read fails.</summary>
    internal long FailAfterBytes { get; init; } = long.MaxValue;
    /// <summary>The cumulative bytes returned to the exporter.</summary>
    internal long BytesRead { get; private set; }
    /// <summary>The largest buffer requested by the consumer, independent of fragmentation.</summary>
    internal int MaximumRequested { get; private set; }
    /// <summary>The number of actual first retirements of the inner cursor.</summary>
    internal int DisposeCount { get; private set; }
    /// <summary>Whether the adapter has closed this owned cursor.</summary>
    internal bool Closed { get; private set; }

    /// <inheritdoc />
    public override bool CanRead => !Closed && input.CanRead;
    /// <inheritdoc />
    public override bool CanSeek => exposeLength && input.CanSeek;
    /// <inheritdoc />
    public override bool CanWrite => false;
    /// <inheritdoc />
    public override long Length => exposeLength ? ReportedLength ?? input.Length : throw new NotSupportedException();
    /// <inheritdoc />
    public override long Position
    {
        get => exposeLength ? input.Position : throw new NotSupportedException();
        set => throw new NotSupportedException("WAV copying must not rewind the opened cursor.");
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        BeforeRead(buffer.Length);
        return AfterSuccessfulRead(input.Read(buffer[..Math.Min(buffer.Length, maximumRead)]));
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BeforeRead(buffer.Length);
        var read = await input.ReadAsync(buffer[..Math.Min(buffer.Length, maximumRead)], cancellationToken)
            .ConfigureAwait(false);
        return AfterSuccessfulRead(read);
    }

    /// <summary>Records the requested bound and exposes only deliberate input-side faults.</summary>
    /// <param name="requested">The consumer's requested byte count.</param>
    /// <remarks>The source-failure tests use this frame to verify that restoring an exception preserves its origin.</remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void BeforeRead(int requested)
    {
        ObjectDisposedException.ThrowIf(Closed, this);
        MaximumRequested = Math.Max(MaximumRequested, requested);
        if (BytesRead >= FailAfterBytes && ReadFailure is { } error)
        {
            throw error;
        }
    }

    /// <summary>Records logical successful bytes before invoking the optional cancellation observer.</summary>
    /// <param name="read">The count returned by the inner cursor.</param>
    /// <returns>The unchanged read count.</returns>
    private int AfterSuccessfulRead(int read)
    {
        BytesRead += read;
        AfterRead?.Invoke(BytesRead);
        return read;
    }

    /// <summary>Closes only this helper's inner cursor, idempotently.</summary>
    /// <param name="disposing">Whether managed resources may be released.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !Closed)
        {
            input.Dispose();
            Closed = true;
            DisposeCount++;
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override void Flush() => throw new NotSupportedException();
    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
