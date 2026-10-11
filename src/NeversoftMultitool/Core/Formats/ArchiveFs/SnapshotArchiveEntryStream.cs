using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>Transfers snapshot disposal ownership with its read-only archive-entry cursor.</summary>
/// <param name="snapshot">The completed snapshot whose ownership transfers to this stream.</param>
/// <remarks>No archive handle or lease is acquired. Operations on this cursor must not overlap with disposal.</remarks>
internal sealed class SnapshotArchiveEntryStream(SeekableInputSnapshot snapshot) : Stream
{
    /// <summary>Captures one complete raw range into the existing independent snapshot cursor.</summary>
    /// <param name="stored">The borrowed memory range, valid and unchanged until capture completes.</param>
    /// <param name="storedSize">The already admitted integer-sized raw extent.</param>
    /// <param name="cancellationToken">Cancels bounded capture and final cursor admission.</param>
    /// <returns>A cursor over independently owned bytes, retaining the prior logical MemoryStream seek policy.</returns>
    /// <exception cref="OperationCanceledException">Opening was canceled with the original caller token.</exception>
    /// <exception cref="IOException">Private snapshot storage or retirement fails.</exception>
    /// <remarks>
    /// Failed completed-snapshot retirement preserves the original opening exception and uses Shared's known
    /// InputCleanupFailure/InputRetirement markers. The caller retains marked prerequisites before its source lease.
    /// </remarks>
    internal static SnapshotArchiveEntryStream CaptureRaw(Stream stored, int storedSize, CancellationToken cancellationToken)
        => Capture(() => SeekableInputSnapshot.Create(stored, storedSize, cancellationToken), cancellationToken);

    /// <summary>Admits one completed snapshot and preserves failed retirement before transferring its cursor ownership.</summary>
    /// <param name="capture">The bounded producer that transfers its completed snapshot after successful validation.</param>
    /// <param name="cancellationToken">The original caller token, checked before production and final admission.</param>
    /// <returns>The existing independent read-only cursor, owning only the captured snapshot.</returns>
    /// <exception cref="ArgumentNullException">The producer is null.</exception>
    /// <exception cref="OperationCanceledException">Opening is canceled with the caller's token.</exception>
    /// <remarks>Producer failures propagate unchanged, including their existing retirement markers. Failed
    /// completed-snapshot retirement uses Shared's known markers without replacing the original exception.</remarks>
    internal static SnapshotArchiveEntryStream Capture(Func<SeekableInputSnapshot> capture,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(capture);
        cancellationToken.ThrowIfCancellationRequested();
        SeekableInputSnapshot? snapshot = null;
        try
        {
            snapshot = capture();
            cancellationToken.ThrowIfCancellationRequested();
            return new SnapshotArchiveEntryStream(snapshot);
        }
        catch (Exception failure)
        {
            try
            {
                snapshot?.Dispose();
            }
            catch (Exception cleanupFailure)
            {
                failure.Data["SeekableInputSnapshot.InputCleanupFailure"] = cleanupFailure;
                failure.Data["SeekableInputSnapshot.InputRetirement"] = snapshot;
            }
            throw;
        }
    }

    private readonly SeekableInputSnapshot _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
    private long _position;

    /// <summary>Gets the borrowed decoded cursor whose disposal owner is retained by this stream.</summary>
    private Stream Cursor => _snapshot.Stream;

    /// <summary>Gets the snapshot cursor's read availability.</summary>
    public override bool CanRead => Cursor.CanRead;

    /// <summary>Gets the snapshot cursor's seek availability.</summary>
    public override bool CanSeek => Cursor.CanSeek;

    /// <summary>Gets false because the decoded snapshot is read-only.</summary>
    public override bool CanWrite => false;

    /// <summary>Gets the verified decoded extent while the cursor remains open.</summary>
    public override long Length => Cursor.Length;

    /// <summary>Gets or sets the logical decoded position, retaining read-only MemoryStream's beyond-EOF seek policy.</summary>
    /// <remarks>The position remains between zero and int.MaxValue; a position past EOF reads zero without moving
    /// the underlying bounded file cursor beyond its verified extent.</remarks>
    public override long Position
    {
        get
        {
            ThrowIfDisposed();
            return _position;
        }
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ThrowIfDisposed();
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, int.MaxValue);
            _position = value;
        }
    }

    /// <summary>Reads a caller-owned array segment from the decoded snapshot.</summary>
    /// <param name="buffer">The destination array.</param>
    /// <param name="offset">The first destination index.</param>
    /// <param name="count">The maximum requested bytes.</param>
    /// <returns>The bytes read from the decoded extent.</returns>
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <summary>Reads into a bounded caller-owned destination span.</summary>
    /// <param name="buffer">The destination span.</param>
    /// <returns>The bytes read, or zero at decoded EOF.</returns>
    public override int Read(Span<byte> buffer)
    {
        ThrowIfDisposed();
        if (_position >= Cursor.Length)
        {
            return 0;
        }

        Cursor.Position = _position;
        var read = Cursor.Read(buffer);
        _position += read;
        return read;
    }

    /// <summary>Reads one byte using the snapshot cursor.</summary>
    /// <returns>The next byte, or -1 at decoded EOF.</returns>
    public override int ReadByte()
    {
        Span<byte> one = stackalloc byte[1];
        return Read(one) == 0 ? -1 : one[0];
    }

    /// <summary>Reads an array segment with the read caller's independent cancellation token.</summary>
    /// <param name="buffer">The destination array, retained until completion.</param>
    /// <param name="offset">The destination index.</param>
    /// <param name="count">The maximum requested byte count.</param>
    /// <param name="cancellationToken">Cancellation for this read only.</param>
    /// <returns>The decoded byte count.</returns>
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <summary>Reads decoded bytes through the snapshot's cancellable explicit-offset implementation.</summary>
    /// <param name="buffer">The destination memory, retained until completion.</param>
    /// <param name="cancellationToken">Cancellation for this read only.</param>
    /// <returns>The decoded byte count.</returns>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        if (_position >= Cursor.Length)
        {
            return 0;
        }

        Cursor.Position = _position;
        var read = await Cursor.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        _position += read;
        return read;
    }

    /// <summary>Moves the logical cursor, including beyond EOF, with the former MemoryStream integer position limits.</summary>
    /// <param name="offset">The displacement from the selected origin.</param>
    /// <param name="origin">The beginning, current position, or decoded end.</param>
    /// <returns>The resulting decoded position.</returns>
    public override long Seek(long offset, SeekOrigin origin)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, int.MaxValue);
        var start = origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => _position,
            SeekOrigin.End => Cursor.Length,
            _ => throw new ArgumentException("Invalid seek origin.")
        };
        var next = start + offset;
        if (next > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), "The resulting position exceeds the stream's integer limit.");
        }
        if (next < 0)
        {
            throw new IOException("An attempt was made to move the position before the beginning of the stream.");
        }

        _position = next;
        return _position;
    }

    /// <summary>Delegates the read-only cursor's no-output flush behavior.</summary>
    public override void Flush() => Cursor.Flush();

    /// <summary>Rejects changing the decoded snapshot extent.</summary>
    /// <param name="value">The unsupported requested length.</param>
    public override void SetLength(long value) => throw new NotSupportedException("The snapshot is read-only.");

    /// <summary>Rejects writing to the decoded snapshot.</summary>
    /// <param name="buffer">The unsupported bytes.</param>
    /// <param name="offset">The unsupported source index.</param>
    /// <param name="count">The unsupported source count.</param>
    public override void Write(byte[] buffer, int offset, int count)
        => throw new NotSupportedException("The snapshot is read-only.");

    /// <summary>Retires the snapshot cursor and its private delete-on-close file, never the archive owner.</summary>
    /// <param name="disposing">Whether managed ownership should be retired.</param>
    protected override void Dispose(bool disposing)
    {
        try
        {
            if (disposing)
            {
                _snapshot.Dispose();
            }
        }
        finally
        {
            base.Dispose(disposing);
        }
    }

    /// <summary>Rejects cursor operations after its snapshot owner has retired.</summary>
    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(!Cursor.CanRead, this);
}
