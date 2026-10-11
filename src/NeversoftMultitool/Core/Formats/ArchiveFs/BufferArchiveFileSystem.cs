using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>
///     In-memory archive filesystem for nested archives (a PRE inside a WAD).
///     The stored (still-compressed) container bytes are held through a weak
///     reference so long-lived tab lists don't pin hundreds of megabytes: under
///     memory pressure the buffer is collected and transparently re-read from
///     the parent on the next entry access.
/// </summary>
public sealed class BufferArchiveFileSystem : ArchiveFileSystemBase
{
    private readonly Lock _bufferLock = new();

    // The reload closures capture the parent filesystem, which both revives a
    // collected buffer and keeps the root's file handle reachable.
    private readonly Func<byte[]> _reload;
    private readonly Func<byte[]>? _reloadCompanion;
    private WeakReference<byte[]> _buffer;
    private WeakReference<byte[]>? _companion;

    internal BufferArchiveFileSystem(
        byte[] data, string displayPath, string containerPath, ArchiveAssetType type, int nestingDepth,
        IReadOnlyList<ArchiveEntry> entries, IArchiveFileSystem? parent,
        Func<byte[]> reload, byte[]? companionData, Func<byte[]>? reloadCompanion)
        : base(displayPath, containerPath, type, nestingDepth, entries, parent)
    {
        _reload = reload;
        _reloadCompanion = reloadCompanion;
        _buffer = new WeakReference<byte[]>(data);
        _companion = companionData != null ? new WeakReference<byte[]>(companionData) : null;
    }

    /// <summary>Reads one independently owned entry array through the existing type-specific decoder.</summary>
    /// <param name="entry">The original table occurrence, including companion flags and offsets.</param>
    /// <returns>The same decoded or stored bytes as the existing array API.</returns>
    /// <exception cref="InvalidDataException">The entry exceeds the array limit or its source range is unavailable.</exception>
    public override byte[] ReadEntry(ArchiveEntry entry)
    {
        var (source, position, storedSize) = ResolveStoredRange(entry);
        var stored = new byte[storedSize];
        Array.Copy(source, position, stored, 0, storedSize);
        return ArchiveEntryDecoder.Decode(Type, entry, stored);
    }

    /// <summary>Prepares raw and compressed entries as independent bounded snapshots without copying stored-entry arrays.</summary>
    /// <param name="entry">The exact original table occurrence, without another name lookup.</param>
    /// <param name="cancellationToken">Cancels preparation; subsequent reads accept their own token.</param>
    /// <returns>An independent caller-disposed cursor owning only its exact raw or decoded temporary file.</returns>
    /// <exception cref="InvalidDataException">The existing range, codec, or declared decoded-size validation fails.</exception>
    /// <exception cref="OperationCanceledException">Opening is canceled.</exception>
    /// <remarks>The borrowed container array is retained only during snapshot preparation. Required container
    /// and index memory, weak-reference reloads, stored-size/companion interpretation, and byte-array APIs remain.
    /// Raw cursors retain their independently captured bytes after original-container mutation or collection.
    /// The caller still retains the archive/source lease; this method neither acquires nor disposes that owner.</remarks>
    public override Stream OpenRead(ArchiveEntry entry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!entry.IsCompressed || Type is not (ArchiveAssetType.CompressedPre or ArchiveAssetType.Pkr
                or ArchiveAssetType.Zip or ArchiveAssetType.Dtrz))
        {
            var (rawSource, rawPosition, rawSize) = ResolveStoredRange(entry);
            cancellationToken.ThrowIfCancellationRequested();
            using var rawStored = new BorrowedMemoryReadStream(rawSource.AsMemory(rawPosition, rawSize));
            return OpenRawSnapshot(rawStored, rawSize, cancellationToken);
        }

        var (source, position, storedSize) = ResolveStoredRange(entry);
        cancellationToken.ThrowIfCancellationRequested();
        using var stored = new BorrowedMemoryReadStream(source.AsMemory(position, storedSize));
        if (Type == ArchiveAssetType.CompressedPre)
        {
            return PreEntrySnapshot.Open(stored, storedSize, entry.Size, cancellationToken);
        }

        return Type == ArchiveAssetType.Pkr
            ? PkrEntrySnapshot.Open(stored, entry.Size, cancellationToken)
            : DeflateEntrySnapshot.Open(stored, entry.Size, cancellationToken);
    }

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
    private static SnapshotArchiveEntryStream OpenRawSnapshot(Stream stored, int storedSize, CancellationToken cancellationToken)
    {
        SeekableInputSnapshot? snapshot = null;
        try
        {
            snapshot = SeekableInputSnapshot.Create(stored, storedSize, cancellationToken);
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

    /// <summary>Resolves the original integer-sized range without copying its bytes or changing companion precedence.</summary>
    /// <param name="entry">The original table occurrence.</param>
    /// <returns>The retained array, range start and stored byte count.</returns>
    /// <exception cref="InvalidDataException">The existing array limit, companion or range checks reject the entry.</exception>
    /// <exception cref="OverflowException">The original stored-size integer conversion overflows.</exception>
    private (byte[] Source, int Position, int StoredSize) ResolveStoredRange(ArchiveEntry entry)
    {
        if (entry.Size > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{DisplayPath}::{entry.FullName}: entry size {entry.Size} exceeds the 2 GB per-entry limit.");
        }

        var data = GetBuffer();
        var storedSize = checked((int)ArchiveEntryDecoder.GetStoredSize(Type, entry));

        var source = data;
        var position = entry.Offset;
        if (Type == ArchiveAssetType.Pak)
        {
            var companion = GetCompanion();
            if (entry.InCompanion)
            {
                source = companion
                         ?? throw new InvalidDataException(
                             $"{DisplayPath}::{entry.FullName}: companion-resident entry but no data file found.");
            }
            else if (!IsRangeWithin(position, storedSize, data.LongLength) && companion != null)
            {
                source = companion;
                position -= data.Length;
            }
        }

        if (!IsRangeWithin(position, storedSize, source.LongLength))
        {
            throw new InvalidDataException(
                $"{DisplayPath}::{entry.FullName}: data range starting at {position} with length {storedSize} " +
                $"is outside the container (length {source.Length}).");
        }

        return (source, checked((int)position), storedSize);
    }

    private byte[] GetBuffer()
    {
        lock (_bufferLock)
        {
            if (_buffer.TryGetTarget(out var data))
            {
                return data;
            }

            data = _reload();
            _buffer = new WeakReference<byte[]>(data);
            return data;
        }
    }

    private byte[]? GetCompanion()
    {
        if (_companion == null)
        {
            return null;
        }

        lock (_bufferLock)
        {
            if (_companion.TryGetTarget(out var data))
            {
                return data;
            }

            if (_reloadCompanion == null)
            {
                return null;
            }

            data = _reloadCompanion();
            _companion = new WeakReference<byte[]>(data);
            return data;
        }
    }
}
