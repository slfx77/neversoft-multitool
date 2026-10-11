using Microsoft.Win32.SafeHandles;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gob;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>
///     Archive filesystem over the Vicarious Visions DS GOB container. Unlike every
///     other container here, one entry is not one byte range: a logical file is a
///     CHAIN of chunks scattered through the <c>.gob</c>, each independently stored
///     or deflated, so neither <see cref="FileArchiveFileSystem" />'s single-range
///     read nor <see cref="ArchiveEntryDecoder" />'s single-codec decode applies.
///     <see cref="ArchiveEntry.Offset" /> indexes the index's file table instead.
///     The data lives either on disk (a <c>.gob</c> beside its <c>.gfc</c>, read
///     through <see cref="RandomAccess" /> with nothing buffered) or in memory (the
///     pair opened in place inside a <c>.nds</c>, where the parent hands over the
///     already-read bytes — 21-60 MB depending on the cart).
/// </summary>
public sealed class GobArchiveFileSystem : ArchiveFileSystemBase
{
    private readonly SafeFileHandle? _handle;
    private readonly GobIndex _index;
    private readonly GobDataReader _read;

    private GobArchiveFileSystem(
        string displayPath,
        string containerPath,
        int nestingDepth,
        IArchiveFileSystem? parent,
        GobIndex index,
        GobDataReader read,
        SafeFileHandle? handle)
        : base(displayPath, containerPath, ArchiveAssetType.Gob,
            nestingDepth, GobArchive.BuildFileList(index, read), parent)
    {
        _index = index;
        _read = read;
        _handle = handle;
    }

    /// <summary>Opens a <c>.gob</c> on disk together with its companion <c>.gfc</c>.</summary>
    internal static GobArchiveFileSystem Open(string gobPath)
    {
        var handle = File.OpenHandle(
            gobPath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        try
        {
            // Validate the index against the length of the handle we actually
            // opened rather than re-stating the path.
            var length = RandomAccess.GetLength(handle);
            var index = GobArchive.ReadIndex(File.ReadAllBytes(GobArchive.GetIndexPath(gobPath)), length);
            return new GobArchiveFileSystem(
                Path.GetFileName(gobPath), gobPath, 0, null, index,
                GobArchive.CreateReader(handle, length), handle);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Opens a pair already read out of a parent archive (a <c>.nds</c> cart).</summary>
    internal static GobArchiveFileSystem Open(
        byte[] gobData, byte[] indexData, string displayPath, string containerPath,
        int nestingDepth, IArchiveFileSystem? parent)
    {
        var index = GobArchive.ReadIndex(indexData, gobData.LongLength);
        return new GobArchiveFileSystem(
            displayPath, containerPath, nestingDepth, parent, index,
            GobArchive.CreateReader(gobData), null);
    }

    /// <summary>Reconstructs the indexed logical file through the compatibility byte-array API.</summary>
    /// <param name="entry">The original table occurrence; its offset identifies the file, not a byte range.</param>
    /// <returns>The independently owned bytes after chunk and complete-file validation.</returns>
    /// <exception cref="InvalidDataException">The index, chunk data or declared decoded size is invalid.</exception>
    public override byte[] ReadEntry(ArchiveEntry entry)
        => GobArchive.ReadFile(_index, GetFileIndex(entry), _read);

    /// <summary>Reconstructs an entry into Shared's independent seekable snapshot without concatenating a file array.</summary>
    /// <param name="entry">The exact original occurrence, including its file-table index.</param>
    /// <param name="cancellationToken">Cancels preparation before reads, decoding, writes and cursor admission.</param>
    /// <returns>A read-only cursor owning only its completed private snapshot, independent of the archive handle.</returns>
    /// <exception cref="InvalidDataException">The entry index, chunk integrity or declared decoded size is invalid.</exception>
    /// <exception cref="OperationCanceledException">Preparation is canceled with the caller's token.</exception>
    /// <remarks>Existing codec arrays remain per chunk; index and nested-container memory remain application-owned.
    /// The caller retains the source lease during preparation. Failed snapshot retirement propagates Shared's
    /// existing ownership markers; this method acquires no archive owner.</remarks>
    public override Stream OpenRead(ArchiveEntry entry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fileIndex = GetFileIndex(entry);
        var length = GobArchive.GetFileLength(_index, fileIndex);
        return SnapshotArchiveEntryStream.Capture(
            () => SeekableInputSnapshot.CreateGenerated(
                (destination, token) => GobArchive.CopyFile(_index, fileIndex, _read, destination, token),
                length, cancellationToken), cancellationToken);
    }

    /// <summary>Validates the unchanged file-table identity used by both array and stream reads.</summary>
    /// <param name="entry">The requested occurrence whose offset carries the file index.</param>
    /// <returns>The admitted integer file index, without re-resolving its name or trusting its size.</returns>
    /// <exception cref="InvalidDataException">The occurrence is outside this archive's file table.</exception>
    private int GetFileIndex(ArchiveEntry entry)
    {
        if (entry.Offset < 0 || entry.Offset >= _index.Files.Count)
        {
            throw new InvalidDataException(
                $"{DisplayPath}::{entry.FullName}: entry index {entry.Offset} is outside the GOB file table.");
        }

        return (int)entry.Offset;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _handle?.Dispose();
        }

        base.Dispose(disposing);
    }
}
