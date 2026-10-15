// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Tests.Core.Formats.Audio.Gba;

/// <summary>Supplies fragmented ROM bytes while rejecting all source-coordinate and length metadata.</summary>
/// <param name="bytes">The immutable fixture payload.</param>
/// <param name="maximumRead">The maximum delivered fragment size.</param>
/// <param name="initialOffset">The caller's already advanced source cursor.</param>
/// <param name="readable">Whether read admission is allowed.</param>
internal sealed class GbaGaxProbeStream(byte[] bytes, int maximumRead = int.MaxValue,
    int initialOffset = 0, bool readable = true) : Stream
{
    private int _cursor = initialOffset;

    /// <summary>Gets bytes actually delivered after construction.</summary>
    internal int BytesRead { get; private set; }
    /// <summary>Gets read attempts, including EOF and deliberate failures.</summary>
    internal int ReadCalls { get; private set; }
    /// <summary>Gets the largest requested destination extent.</summary>
    internal int MaximumRequestedBytes { get; private set; }
    /// <summary>Gets attempts to inspect or alter forbidden source metadata.</summary>
    internal int MetadataAccesses { get; private set; }
    /// <summary>Gets caller-visible cursor closure.</summary>
    internal bool Closed { get; private set; }
    /// <summary>Gets the number of requested managed close operations.</summary>
    internal int DisposeCalls { get; private set; }
    /// <summary>Gets the exact failure supplied after the configured successful reads.</summary>
    internal IOException? ReadFailure { get; init; }
    /// <summary>Gets how many reads may complete before the original failure is raised.</summary>
    internal int SuccessfulReadsBeforeFailure { get; init; }
    /// <summary>Gets a synchronous observer after delivery, including a zero-byte EOF read.</summary>
    internal Action<int>? AfterRead { get; init; }

    /// <inheritdoc />
    public override bool CanRead => readable && !Closed;
    /// <inheritdoc />
    public override bool CanSeek => false;
    /// <inheritdoc />
    public override bool CanWrite => false;
    /// <summary>Rejects source length inspection.</summary>
    public override long Length => throw ForbiddenMetadata();
    /// <summary>Rejects reading or replacing the borrowed current source coordinate.</summary>
    public override long Position
    {
        get => throw ForbiddenMetadata();
        set => throw ForbiddenMetadata();
    }

    /// <summary>Checks the destination range and delegates to the same fragmented read.</summary>
    /// <param name="buffer">The destination array.</param>
    /// <param name="offset">The destination start.</param>
    /// <param name="count">The requested capacity.</param>
    /// <returns>The bytes delivered.</returns>
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <summary>Delivers a bounded fragment or raises the exact configured original I/O failure.</summary>
    /// <param name="buffer">The caller's destination.</param>
    /// <returns>The delivered bytes, or zero at EOF.</returns>
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(Closed, this);
        if (!readable)
        {
            throw new NotSupportedException("The fixture is not readable.");
        }
        ReadCalls++;
        MaximumRequestedBytes = Math.Max(MaximumRequestedBytes, buffer.Length);
        if (ReadFailure is { } failure && ReadCalls > SuccessfulReadsBeforeFailure)
        {
            throw failure;
        }
        var count = Math.Min(Math.Min(buffer.Length, maximumRead), bytes.Length - _cursor);
        bytes.AsSpan(_cursor, count).CopyTo(buffer);
        _cursor += count;
        BytesRead += count;
        AfterRead?.Invoke(count);
        return count;
    }

    /// <summary>Rejects all cursor movement through the stream metadata API.</summary>
    /// <param name="offset">The forbidden coordinate adjustment.</param>
    /// <param name="origin">The forbidden reference origin.</param>
    /// <returns>No coordinate is returned.</returns>
    public override long Seek(long offset, SeekOrigin origin) => throw ForbiddenMetadata();

    /// <summary>Rejects flushing an immutable fixture.</summary>
    public override void Flush() => throw new NotSupportedException();
    /// <summary>Rejects resizing an immutable fixture.</summary>
    /// <param name="value">The forbidden new extent.</param>
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <summary>Rejects writes to an immutable fixture.</summary>
    /// <param name="buffer">The forbidden payload.</param>
    /// <param name="offset">Its start.</param>
    /// <param name="count">Its length.</param>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Records closure so tests detect ownership transfer before their own cleanup.</summary>
    /// <param name="disposing">Whether managed cleanup was requested.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeCalls++;
            Closed = true;
        }
        base.Dispose(disposing);
    }

    /// <summary>Records a forbidden metadata access and supplies its deterministic failure.</summary>
    /// <returns>The unsupported-metadata exception.</returns>
    private NotSupportedException ForbiddenMetadata()
    {
        MetadataAccesses++;
        return new NotSupportedException("Forward-only ROM metadata is unavailable.");
    }
}
