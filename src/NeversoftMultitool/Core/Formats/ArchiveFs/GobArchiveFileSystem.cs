using Microsoft.Win32.SafeHandles;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gob;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>
///     Archive filesystem over the Vicarious Visions DS GOB container. Unlike every
///     other container here, one entry is not one byte range: a logical file is a
///     CHAIN of chunks scattered through the <c>.gob</c>, each independently stored
///     or deflated, so neither <see cref="FileArchiveFileSystem" />'s single-range
///     read nor <see cref="ArchiveEntryDecoder" />'s single-codec decode applies.
///     <see cref="ArchiveEntry.Offset" /> indexes the index's file table instead.
///     The data lives either on disk (a <c>.gob</c> beside its <c>.gfc</c>, read
///     through <see cref="RandomAccess" />), in an independently owned bounded
///     capture for nested admission, or in caller-provided compatibility arrays.
///     Parsed GFC tables remain in memory; streamed entry reads and content sniffing
///     use bounded chunk snapshots rather than encoded or decoded chunk arrays.
/// </summary>
/// <remarks>Concurrent entry reads are supported. The caller retains the source lease and drains those reads
/// before disposing the filesystem; concurrent reads and disposal are not a supported lifetime boundary.</remarks>
public sealed class GobArchiveFileSystem : ArchiveFileSystemBase
{
    private readonly SafeFileHandle? _handle;
    private readonly GobIndex _index;
    private readonly GobDataReader _read;
    private readonly MediaInputOwner? _inputOwner;

    private GobArchiveFileSystem(
        string displayPath,
        string containerPath,
        int nestingDepth,
        IArchiveFileSystem? parent,
        GobIndex index,
        GobDataReader read,
        SafeFileHandle? handle,
        MediaInputOwner? inputOwner = null)
        : base(displayPath, containerPath, ArchiveAssetType.Gob,
            nestingDepth, GobArchive.BuildFileList(index, read), parent)
    {
        _index = index;
        _read = read;
        _handle = handle;
        _inputOwner = inputOwner;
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
            using var indexStream = File.OpenRead(GobArchive.GetIndexPath(gobPath));
            var index = GobArchive.ReadIndex(indexStream, length);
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

    /// <summary>Captures the complete nested GOB before resolving its original same-directory GFC companion.</summary>
    /// <param name="parent">The borrowed parent, retained by the caller until admission has drained.</param>
    /// <param name="entry">The exact original GOB occurrence whose complete bytes are captured.</param>
    /// <param name="cancellationToken">Cancels admission only, without governing the published child's reads.</param>
    /// <returns>A child owning its independent data capture, but never its parent filesystem.</returns>
    /// <exception cref="InvalidDataException">The companion, index, declared size or chunk metadata is invalid.</exception>
    /// <exception cref="IOException">Capture, companion reading or original-cursor retirement fails.</exception>
    /// <exception cref="OperationCanceledException">Input capture or final admission was canceled.</exception>
    /// <remarks>The original primary-before-companion order, int-sized input gate, GFC validation, name lookup and
    /// chunk decoder are preserved. Shared bounds capture buffers and owns O(GOB + GFC bytes) temporary storage
    /// during admission. The companion original cursor retires before parsing, and its capture retires before child
    /// publication. Only parsed tables and existing per-chunk codec arrays remain after admission.</remarks>
    internal static GobArchiveFileSystem OpenNested(IArchiveFileSystem parent, ArchiveEntry entry,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (parent is FileArchiveFileSystem or BufferArchiveFileSystem && entry.Size > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{parent.DisplayPath}::{entry.FullName}: entry size {entry.Size} exceeds the 2 GB per-entry limit.");
        }

        var source = parent.OpenRead(entry, cancellationToken);
        var preparation = TakeNestedInput(source);
        var owner = new MediaInputOwner(preparation);
        try
        {
            InitializeNestedInput(preparation, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var companionName = Path.GetFileName(GobArchive.GetIndexPath(entry.Name));
            var companion = parent.FindByPath(string.IsNullOrEmpty(entry.Directory)
                ? companionName : $"{entry.Directory}/{companionName}");
            if (companion is not { Size: > 32 })
            {
                throw new InvalidDataException("A nested GOB requires its same-directory GFC index.");
            }

            var captured = preparation.Stream;
            var indexSource = parent.OpenRead(companion, cancellationToken);
            var indexPreparation = TakeNestedInput(indexSource, "GFC");
            var index = ReadNestedIndex(indexPreparation, captured.Length, cancellationToken);
            var child = new GobArchiveFileSystem($"{parent.DisplayPath}::{entry.FullName}",
                parent.ContainerPath, parent.NestingDepth + 1, parent, index,
                CreateCapturedReader(captured), null, owner);
            cancellationToken.ThrowIfCancellationRequested();
            return child;
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [owner], "GobArchiveFileSystem.NestedInput");
            throw;
        }
    }

    /// <summary>Parses the complete independent companion and retires it before the child can be published.</summary>
    /// <param name="preparation">The accepted original companion cursor and its retryable capture owner.</param>
    /// <param name="gobLength">The actual complete primary capture length checked against the index.</param>
    /// <param name="cancellationToken">Cancels capture and bounded index reads with the original request token.</param>
    /// <returns>The independently owned parsed tables, after the companion cursor and capture close.</returns>
    /// <exception cref="InvalidDataException">The complete index or its declared primary length is invalid.</exception>
    /// <exception cref="IOException">Original reading or retirement fails; failed owners remain marked for retry.</exception>
    /// <exception cref="OperationCanceledException">Companion admission is canceled.</exception>
    /// <remarks>The synchronous filesystem API must not wait for yielded retirement on a captured caller context.
    /// Only that case moves the same owned operation to the default scheduler; cancellation never abandons its owner.</remarks>
    private static GobIndex ReadNestedIndex(ArchiveSnapshotPreparation preparation, long gobLength,
        CancellationToken cancellationToken)
    {
        if (SynchronizationContext.Current is not null || TaskScheduler.Current != TaskScheduler.Default)
        {
            return Task.Run(() => ReadNestedIndex(preparation, gobLength, cancellationToken),
                CancellationToken.None).GetAwaiter().GetResult();
        }
        return ArchiveSnapshotPreparation.RunOwned(preparation, () =>
        {
            InitializeNestedInput(preparation, cancellationToken);
            return GobArchive.ReadIndex(preparation.Stream, gobLength, cancellationToken);
        }, "GobArchiveFileSystem.CompanionRetirement");
    }

    /// <summary>Transfers the original cursor only after preparation construction accepts its capabilities.</summary>
    /// <param name="source">The just-opened cursor, owned here even when construction fails.</param>
    /// <param name="formatName">The primary or companion format used in preparation diagnostics.</param>
    /// <returns>The existing snapshot holder owning the accepted cursor.</returns>
    private static ArchiveSnapshotPreparation TakeNestedInput(Stream source, string formatName = "GOB")
    {
        try
        {
            return new ArchiveSnapshotPreparation(source, formatName);
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure,
                [new ExploreArchiveOwner(source)], "GobArchiveFileSystem.NestedInput");
            throw;
        }
    }

    /// <summary>Completes capture without blocking a continuation on the synchronous caller's context.</summary>
    /// <param name="preparation">The retained holder for the original cursor and private snapshot.</param>
    /// <param name="cancellationToken">The admission token, checked by each bounded snapshot copy.</param>
    private static void InitializeNestedInput(ArchiveSnapshotPreparation preparation, CancellationToken cancellationToken)
    {
        if (SynchronizationContext.Current is null && TaskScheduler.Current == TaskScheduler.Default)
        {
            preparation.Initialize(cancellationToken);
        }
        else
        {
            // Always enter the owned admission boundary; its own token checks preserve cancellation and cleanup.
            Task.Run(() => preparation.Initialize(cancellationToken), CancellationToken.None).GetAwaiter().GetResult();
        }
    }

    /// <summary>Reads exact chunks from the immutable captured file while serializing its borrowed cursor.</summary>
    /// <param name="source">The complete captured stream, retained until every child read has drained.</param>
    /// <returns>The unchanged chunk-reader contract without a complete GOB byte array.</returns>
    private static GobDataReader CreateCapturedReader(Stream source)
    {
        var length = source.Length;
        var gate = new Lock();
        return (offset, destination) =>
        {
            if (offset < 0 || destination.Length > length - offset)
            {
                throw new InvalidDataException(
                    $"GOB chunk range [{offset}, {offset + destination.Length}) is outside the {length}-byte data file.");
            }
            lock (gate)
            {
                using var range = new BorrowedReadOnlyRangeStream(source, offset, destination.Length);
                range.ReadExactly(destination);
            }
        };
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
    /// <remarks>Chunk capture and decoding use fixed working buffers; the parsed index remains application-owned.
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
            if (_inputOwner is not null)
            {
                AssetInputRetirement.RetireOwner(_inputOwner);
            }
        }

        base.Dispose(disposing);
    }
}
