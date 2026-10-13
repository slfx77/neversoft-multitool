using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>
///     In-memory archive filesystem for nested archives (a PRE inside a WAD)
///     or prepared physical wrappers retaining their original input owner.
///     The stored (still-compressed) container bytes are held through a weak
///     reference so long-lived tab lists don't pin hundreds of megabytes: under
///     memory pressure the buffer is collected and transparently re-read from
///     the same retained source on the next entry access.
/// </summary>
public sealed class BufferArchiveFileSystem : ArchiveFileSystemBase
{
    private static readonly IReadOnlyList<IReadOnlyList<string>> ReloadRetirementStages =
        [[StreamingMediaProcess.RetirementDataKey]];
    private readonly Lock _bufferLock = new();
    private readonly MediaInputOwner? _inputOwner;
    private readonly List<Exception> _reloadFailures = [];

    // The reload closures capture the parent filesystem, which both revives a
    // collected buffer and keeps the root's file handle reachable. Physical
    // wrappers instead borrow the same captured source retained by _inputOwner.
    private readonly Func<byte[]> _reload;
    private readonly Func<byte[]>? _reloadCompanion;
    private WeakReference<byte[]> _buffer;
    private WeakReference<byte[]>? _companion;
    private bool _inputRetirementStarted;
    private MediaInputOwner? _retirementOwner;

    /// <summary>Retains weak prepared buffers and an optionally transferred original physical source owner.</summary>
    /// <param name="data">The already-prepared primary bytes; this filesystem does not retain them strongly.</param>
    /// <param name="displayPath">The original display path.</param>
    /// <param name="containerPath">The original physical container naming path.</param>
    /// <param name="type">The existing entry decoding interpretation.</param>
    /// <param name="nestingDepth">The existing nesting depth, including zero for a physical wrapper.</param>
    /// <param name="entries">The exact original table occurrences.</param>
    /// <param name="parent">The borrowed parent, or null for a physical root.</param>
    /// <param name="reload">Reloads primary bytes through the same retained source.</param>
    /// <param name="companionData">Optional already-prepared companion bytes, also retained only weakly.</param>
    /// <param name="reloadCompanion">Optional same-source companion reload.</param>
    /// <param name="inputOwner">Optional transferred physical source owner; omitted owners retain existing borrowed-parent behavior.</param>
    internal BufferArchiveFileSystem(
        byte[] data, string displayPath, string containerPath, ArchiveAssetType type, int nestingDepth,
        IReadOnlyList<ArchiveEntry> entries, IArchiveFileSystem? parent,
        Func<byte[]> reload, byte[]? companionData, Func<byte[]>? reloadCompanion,
        MediaInputOwner? inputOwner = null)
        : base(displayPath, containerPath, type, nestingDepth, entries, parent)
    {
        _inputOwner = inputOwner;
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
            return SnapshotArchiveEntryStream.CaptureRaw(rawStored, rawSize, cancellationToken);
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

    /// <summary>Admits primary buffer access or reload before an owned physical source begins retirement.</summary>
    /// <returns>The original cached or same-source reloaded array, held strongly by the caller.</returns>
    /// <exception cref="ObjectDisposedException">The transferred physical input has begun retirement.</exception>
    /// <exception cref="Exception">The primary reload fails; its original failure and recognized retirement markers are retained unchanged.</exception>
    /// <remarks>Weak-cache admission and reload are serialized with owner retirement. Borrowed buffers keep their existing parent lifetime.</remarks>
    private byte[] GetBuffer()
    {
        lock (_bufferLock)
        {
            ObjectDisposedException.ThrowIf(_inputRetirementStarted, this);
            if (_buffer.TryGetTarget(out var data))
            {
                return data;
            }

            data = ReloadBuffer(_reload);
            _buffer = new WeakReference<byte[]>(data);
            return data;
        }
    }

    /// <summary>Admits available companion buffer access or reload before an owned physical source begins retirement.</summary>
    /// <returns>The original cached or same-source reloaded companion array, or null when none exists or a collected companion has no reload.</returns>
    /// <exception cref="ObjectDisposedException">An available companion is requested after its transferred physical input begins retirement.</exception>
    /// <exception cref="Exception">The companion reload fails; its original failure and recognized retirement markers are retained unchanged.</exception>
    /// <remarks>An absent companion keeps the existing null result. Available companion access shares primary admission and retirement serialization.</remarks>
    private byte[]? GetCompanion()
    {
        if (_companion == null)
        {
            return null;
        }

        lock (_bufferLock)
        {
            ObjectDisposedException.ThrowIf(_inputRetirementStarted, this);
            if (_companion.TryGetTarget(out var data))
            {
                return data;
            }

            if (_reloadCompanion == null)
            {
                return null;
            }

            data = ReloadBuffer(_reloadCompanion);
            _companion = new WeakReference<byte[]>(data);
            return data;
        }
    }

    /// <summary>Retains recognized completed reload failures before the original captured source can retire.</summary>
    /// <param name="reload">The same-source reload, called under the existing buffer serialization lock.</param>
    /// <returns>The prepared array, still retained only weakly by the caller.</returns>
    /// <exception cref="Exception">The unchanged original reload failure.</exception>
    /// <remarks>Borrowed callers keep their existing lifetime behavior. Lookup only retains markers; cleanup is deferred.</remarks>
    private byte[] ReloadBuffer(Func<byte[]> reload)
    {
        try
        {
            return reload();
        }
        catch (Exception failure)
        {
            if (_inputOwner is not null && AssetInputRetirement.GetRetirement(failure,
                    "BufferArchiveFileSystem.ReloadRetirement", ReloadRetirementStages, []) is not null
                && !_reloadFailures.Any(previous => ReferenceEquals(previous, failure)))
            {
                _reloadFailures.Add(failure);
            }

            throw;
        }
    }

    /// <summary>Drains marked reload prerequisites before the transferred original source, with existing retry semantics.</summary>
    /// <param name="disposing">True for explicit serialized disposal.</param>
    /// <exception cref="Exception">A retained prerequisite or original input fails retirement; a later Dispose retries it.</exception>
    /// <remarks>Reloads finish before admission closes. The owner is frozen once and cleanup runs outside the buffer lock,
    /// so asynchronous retirement callbacks can observe closed admission without waiting on that lock.</remarks>
    protected override void Dispose(bool disposing)
    {
        if (disposing && _inputOwner is not null)
        {
            MediaInputOwner retirement;
            lock (_bufferLock)
            {
                if (_retirementOwner is null)
                {
                    var pending = _reloadFailures.Count == 0
                        ? null
                        : AssetInputRetirement.GetRetirement(new AggregateException(_reloadFailures),
                            "BufferArchiveFileSystem.ReloadFailuresRetirement", ReloadRetirementStages, []);
                    _retirementOwner = pending is null ? _inputOwner : new MediaInputOwner(pending, _inputOwner);
                }

                retirement = _retirementOwner;
                _inputRetirementStarted = true;
            }

            retirement.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        base.Dispose(disposing);
    }
}
