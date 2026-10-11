namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Observes actual owned input capture and can fail or cancel at bounded read boundaries.</summary>
internal sealed class DdxPlacedCompanionTestStream(byte[] bytes) : Stream
{
    private readonly MemoryStream _input = new(bytes, writable: false);
    /// <summary>Whether the original owned cursor remains readable.</summary>
    public override bool CanRead => _input.CanRead;
    /// <summary>Whether the original owned cursor remains seekable.</summary>
    public override bool CanSeek => _input.CanSeek;
    /// <summary>False because synthetic source bytes cannot be written through this cursor.</summary>
    public override bool CanWrite => false;
    /// <summary>The independently supplied original extent.</summary>
    public override long Length => _input.Length;
    /// <summary>The original cursor used by catalog and TOC-order reads.</summary>
    public override long Position { get => _input.Position; set => _input.Position = value; }
    /// <summary>Gets the exact original bytes observed by source reads.</summary>
    internal long BytesRead { get; private set; }
    /// <summary>Gets the largest requested read, including metadata reads.</summary>
    internal int MaximumRequestedRead { get; private set; }
    /// <summary>Gets each completed original source range, in actual read order.</summary>
    internal List<(long Offset, int Count)> ReadRanges { get; } = [];
    /// <summary>Gets whether ownership retirement was attempted.</summary>
    internal bool WasDisposed { get; private set; }
    /// <summary>Gets or sets a read-boundary observer, used to cancel the original lifetime.</summary>
    internal Action? AfterRead { get; init; }
    /// <summary>Gets or sets a source exception raised once the cursor reaches its failure offset.</summary>
    internal Exception? ReadFailure { get; init; }
    /// <summary>Gets or sets the first unavailable source offset.</summary>
    internal long FailureOffset { get; init; } = long.MaxValue;
    /// <summary>Gets or sets an independent retirement failure raised after the input has actually closed.</summary>
    internal Exception? DisposeFailure { get; init; }

    /// <summary>Reads an array segment through the same observed source boundary.</summary>
    /// <param name="buffer">The caller's destination.</param><param name="offset">Its starting index.</param>
    /// <param name="count">The requested byte count.</param><returns>The actual bytes read.</returns>
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>Reads bounded bytes from the real fixture, preserving injected source exception identity.</summary>
    /// <param name="buffer">The caller's bounded destination.</param><returns>The actual bytes read.</returns>
    public override int Read(Span<byte> buffer)
    {
        MaximumRequestedRead = Math.Max(MaximumRequestedRead, buffer.Length);
        if (ReadFailure is not null && Position >= FailureOffset)
        {
            throw ReadFailure;
        }
        var requested = (int)Math.Min(buffer.Length, Math.Max(0, FailureOffset - Position));
        var offset = Position;
        var read = _input.Read(buffer[..requested]);
        BytesRead += read;
        if (read > 0)
        {
            ReadRanges.Add((offset, read));
        }
        AfterRead?.Invoke();
        return read;
    }

    /// <summary>Seeks the real original cursor without manufacturing additional data.</summary>
    /// <param name="offset">The original displacement.</param><param name="origin">Its reference point.</param>
    /// <returns>The resulting original cursor position.</returns>
    public override long Seek(long offset, SeekOrigin origin) => _input.Seek(offset, origin);

    /// <summary>Forwards the harmless original-memory flush.</summary>
    public override void Flush() => _input.Flush();

    /// <summary>Rejects writes to the original read-only fixture.</summary>
    /// <param name="buffer">An unsupported source write.</param><param name="offset">Its unused offset.</param>
    /// <param name="count">Its unused count.</param><exception cref="NotSupportedException">The fixture is read-only.</exception>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Rejects changing the original fixture extent.</summary>
    /// <param name="value">An unsupported new extent.</param><exception cref="NotSupportedException">The fixture is read-only.</exception>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Actually closes the owned input before raising an optional independent cleanup failure.</summary>
    /// <param name="disposing">Whether managed resources are being released.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            WasDisposed = true;
            _input.Dispose();
        }
        base.Dispose(disposing);
        if (disposing && DisposeFailure is not null)
        {
            throw DisposeFailure;
        }
    }
}
