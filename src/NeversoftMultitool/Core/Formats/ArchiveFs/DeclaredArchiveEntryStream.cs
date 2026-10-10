namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>Admits exactly the declared decoded bytes and eagerly rejects a short or longer codec output.</summary>
/// <param name="decoded">The borrowed codec cursor; its lifetime belongs to the snapshot factory.</param>
/// <param name="declaredLength">The nonnegative exact decoded extent.</param>
/// <param name="formatName">The original diagnostic label, PKR or ZIP; DTRZ uses the existing ZIP label.</param>
internal sealed class DeclaredArchiveEntryStream(Stream decoded, long declaredLength, string formatName) : Stream
{
    private readonly long _declaredLength = declaredLength;
    private long _remaining = declaredLength;
    private bool _disposed;

    /// <summary>Gets whether this borrowed validation cursor remains open.</summary>
    public override bool CanRead => !_disposed;

    /// <summary>Gets false because validation consumes one forward codec pass.</summary>
    public override bool CanSeek => false;

    /// <summary>Gets false because this adapter never writes.</summary>
    public override bool CanWrite => false;

    /// <summary>Rejects decoded length queries; the factory already knows the declared extent.</summary>
    public override long Length => throw new NotSupportedException();

    /// <summary>Rejects cursor access because the codec has no seeking contract.</summary>
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>Reads a validated array segment through the bounded span implementation.</summary>
    /// <param name="buffer">The caller's destination.</param>
    /// <param name="offset">The first destination index.</param>
    /// <param name="count">The maximum requested bytes.</param>
    /// <returns>The next declared bytes, or zero after the verified decoded end.</returns>
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <summary>Rejects premature EOF and probes exactly one extra decoded byte at the declared boundary.</summary>
    /// <param name="buffer">The bounded destination supplied by snapshot copying.</param>
    /// <returns>Decoded bytes within the declaration, or zero only after the extra-byte probe succeeds.</returns>
    /// <exception cref="InvalidDataException">The decoded extent is shorter or longer than declared.</exception>
    /// <remarks>Codec/input exceptions propagate unchanged. Disposing this adapter never disposes the codec.</remarks>
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
        {
            return 0;
        }

        if (_remaining == 0)
        {
            if (decoded.ReadByte() != -1)
            {
                throw new InvalidDataException(
                    $"Decompressed {formatName} entry exceeds its declared size of {_declaredLength} bytes.");
            }

            return 0;
        }

        var read = decoded.Read(buffer[..(int)Math.Min(buffer.Length, _remaining)]);
        if (read == 0)
        {
            throw new InvalidDataException(
                $"Decompressed {formatName} entry is shorter than its declared size of {_declaredLength} bytes.",
                new EndOfStreamException());
        }

        _remaining -= read;
        return read;
    }

    /// <summary>Does not flush because this cursor has no output.</summary>
    public override void Flush() => ObjectDisposedException.ThrowIf(_disposed, this);

    /// <summary>Rejects seek operations on the forward codec.</summary>
    /// <param name="offset">The unsupported displacement.</param>
    /// <param name="origin">The unsupported origin.</param>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <summary>Rejects changing the decoded extent.</summary>
    /// <param name="value">The unsupported length.</param>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Rejects writing to this read-only validator.</summary>
    /// <param name="buffer">The unsupported data.</param>
    /// <param name="offset">The unsupported index.</param>
    /// <param name="count">The unsupported count.</param>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Closes only this adapter; the snapshot factory separately retires its codec.</summary>
    /// <param name="disposing">Whether explicit disposal was requested.</param>
    protected override void Dispose(bool disposing)
    {
        _disposed = true;
        base.Dispose(disposing);
    }
}
