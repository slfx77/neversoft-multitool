using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>
///     Archive filesystem over transformation results rather than byte ranges of the source ROM.
///     N64 assets retain the existing ERZ decompression, 16 KiB stream reassembly and typed carving;
///     GBA assets retain their original carving. The complete asset set is materialized at opening
///     and retained for the filesystem lifetime. <see cref="ArchiveEntry.Offset" /> indexes that set.
/// </summary>
public sealed class CarvedArchiveFileSystem : ArchiveFileSystemBase
{
    private readonly IReadOnlyList<byte[]> _assetData;

    internal ReadOnlyMemory<byte> CartridgeHeader { get; init; }

    /// <summary>Retains the original carved asset arrays and table occurrences without copying them.</summary>
    /// <param name="displayPath">The existing archive display label.</param>
    /// <param name="containerPath">The source ROM path used by existing adapters.</param>
    /// <param name="type">The original N64 or GBA archive kind.</param>
    /// <param name="entries">The original table whose offsets index the asset array list.</param>
    /// <param name="assetData">The materialized transformation results retained for the archive lifetime.</param>
    internal CarvedArchiveFileSystem(
        string displayPath,
        string containerPath,
        ArchiveAssetType type,
        IReadOnlyList<ArchiveEntry> entries,
        IReadOnlyList<byte[]> assetData)
        : base(displayPath, containerPath, type, 0, entries, null)
    {
        _assetData = assetData;
    }

    /// <summary>Returns the original carved payload as an independently mutable array.</summary>
    /// <param name="entry">The original table occurrence whose offset is an asset ordinal.</param>
    /// <returns>A fresh copy of the actual payload, preserving the existing array API.</returns>
    /// <exception cref="InvalidDataException">The original asset ordinal is outside the retained list.</exception>
    public override byte[] ReadEntry(ArchiveEntry entry) => (byte[])GetAssetData(entry).Clone();

    /// <summary>Captures the original carved asset into the existing bounded, independently owned cursor.</summary>
    /// <param name="entry">The original occurrence; declared size and compression flags do not reinterpret carved bytes.</param>
    /// <param name="cancellationToken">Cancels capture and final admission; later reads use their own token.</param>
    /// <returns>A caller-disposed read-only snapshot over the actual payload length with existing logical seek behavior.</returns>
    /// <exception cref="InvalidDataException">The original asset ordinal is outside the retained list.</exception>
    /// <exception cref="OperationCanceledException">Opening is canceled with the caller's token.</exception>
    /// <exception cref="IOException">Private snapshot I/O or retirement fails.</exception>
    /// <remarks>Initial ROM materialization and carving remain. The source array is borrowed only during bounded
    /// capture; the cursor then owns a private delete-on-close snapshot and survives source mutation or retirement.
    /// This method neither acquires nor disposes the caller's archive/source lease. Existing failed-retirement
    /// markers retain a cleanup prerequisite without replacing the original opening exception.</remarks>
    public override Stream OpenRead(ArchiveEntry entry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var data = GetAssetData(entry);
        cancellationToken.ThrowIfCancellationRequested();
        using var stored = new BorrowedMemoryReadStream(data);
        return SnapshotArchiveEntryStream.CaptureRaw(stored, data.Length, cancellationToken);
    }

    /// <summary>Resolves the original carved ordinal with the unchanged out-of-range diagnostic.</summary>
    /// <param name="entry">The original occurrence whose offset indexes the retained transformation result.</param>
    /// <returns>The archive-owned array, borrowed without a copy or declared-size interpretation.</returns>
    /// <exception cref="InvalidDataException">The original asset ordinal is outside the retained list.</exception>
    private byte[] GetAssetData(ArchiveEntry entry)
    {
        if (entry.Offset < 0 || entry.Offset >= _assetData.Count)
        {
            throw new InvalidDataException(
                $"{DisplayPath}::{entry.FullName}: entry index {entry.Offset} is outside the carved asset list.");
        }

        return _assetData[(int)entry.Offset];
    }
}
