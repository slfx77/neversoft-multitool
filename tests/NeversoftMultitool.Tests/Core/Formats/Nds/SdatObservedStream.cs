namespace NeversoftMultitool.Tests.Core.Formats.Nds;

/// <summary>Observes one real or sparse SDAT source and injects deterministic original read failures.</summary>
/// <param name="source">The owned test source whose reads and lifetime are observed.</param>
internal sealed class SdatObservedStream(Stream source) : Stream
{
    /// <summary>The largest requested read, before any deliberate short completion.</summary>
    internal int MaximumRequestedBytes { get; private set; }
    /// <summary>The total source bytes read, including repeated metadata reads.</summary>
    internal long BytesRead { get; private set; }
    /// <summary>The farthest source byte reached by a positive read.</summary>
    internal long FurthestRead { get; private set; }
    /// <summary>The exact original read failure injected at its selected coordinate.</summary>
    internal IOException? ReadFailure { get; init; }
    /// <summary>The original source coordinate where reads fail.</summary>
    internal long FailureOffset { get; init; } = long.MaxValue;
    /// <summary>Runs after a successful source read, including the final admission read.</summary>
    internal Action? AfterRead { get; init; }
    /// <summary>Whether the owner has closed this source.</summary>
    internal bool Closed { get; private set; }
    /// <summary>The number of explicit managed close attempts.</summary>
    internal int DisposeAttempts { get; private set; }
    /// <summary>The source remains readable until its owner closes it.</summary>
    public override bool CanRead => !Closed && source.CanRead;
    /// <summary>The source retains its native seek capability.</summary>
    public override bool CanSeek => !Closed && source.CanSeek;
    /// <summary>The probe never exposes writes.</summary>
    public override bool CanWrite => false;
    /// <summary>The original declared extent.</summary>
    public override long Length => source.Length;
    /// <summary>The original coordinate used to check borrowed cursor restoration.</summary>
    public override long Position
    {
        get => source.Position;
        set => source.Position = value;
    }

    /// <summary>Routes array reads through the same observed span path.</summary>
    /// <param name="buffer">The destination array.</param>
    /// <param name="offset">The destination start.</param>
    /// <param name="count">The requested size.</param>
    /// <returns>The actual source read.</returns>
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <summary>Enforces bounded requests and preserves the exact injected failure identity.</summary>
    /// <param name="buffer">The borrowed destination.</param>
    /// <returns>The source's possibly short completion.</returns>
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(Closed, this);
        MaximumRequestedBytes = Math.Max(MaximumRequestedBytes, buffer.Length);
        if (buffer.Length > 64 * 1024)
        {
            throw new InvalidOperationException("SDAT source reads must remain bounded to 64 KiB.");
        }
        if (Position >= FailureOffset && ReadFailure is { } failure)
        {
            throw failure;
        }
        if (ReadFailure is not null && FailureOffset > Position)
        {
            buffer = buffer[..(int)Math.Min(buffer.Length, FailureOffset - Position)];
        }
        var count = source.Read(buffer);
        BytesRead += count;
        if (count > 0)
        {
            FurthestRead = Math.Max(FurthestRead, Position);
            AfterRead?.Invoke();
        }
        return count;
    }

    /// <summary>Uses native source seeking.</summary>
    /// <param name="offset">The requested displacement.</param>
    /// <param name="origin">The source coordinate origin.</param>
    /// <returns>The new coordinate.</returns>
    public override long Seek(long offset, SeekOrigin origin) => source.Seek(offset, origin);
    /// <summary>Performs no work for a read-only source.</summary>
    public override void Flush() { }
    /// <summary>Rejects changing the source extent.</summary>
    /// <param name="value">The forbidden length.</param>
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <summary>Rejects changing original bytes.</summary>
    /// <param name="buffer">The forbidden bytes.</param>
    /// <param name="offset">Their start.</param>
    /// <param name="count">Their size.</param>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Records owner retirement and releases the wrapped test source once.</summary>
    /// <param name="disposing">Whether managed retirement is requested.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !Closed)
        {
            DisposeAttempts++;
            source.Dispose();
            Closed = true;
        }
        base.Dispose(disposing);
    }
}
