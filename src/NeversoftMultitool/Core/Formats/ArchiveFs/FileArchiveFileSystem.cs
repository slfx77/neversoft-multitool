using Microsoft.Win32.SafeHandles;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>
///     Disk-backed archive filesystem. Reads go through
///     <see cref="RandomAccess" /> on a single shared handle — positionless and
///     thread-safe, with no whole-file buffering, so multi-gigabyte WADs open
///     without the 2 GB <c>File.ReadAllBytes</c> cap the old backend had.
/// </summary>
public sealed class FileArchiveFileSystem : ArchiveFileSystemBase
{
    private static readonly IReadOnlyList<IReadOnlyList<string>> ListingRetirementStages =
        [[StreamingMediaProcess.RetirementDataKey]];
    private readonly SafeFileHandle? _companionHandle;
    private readonly long _companionLength;
    private readonly SafeFileHandle _handle;
    private readonly long _length;

    internal FileArchiveFileSystem(
        string path, ArchiveAssetType type, IReadOnlyList<ArchiveEntry> entries, string? companionPath)
        : base(Path.GetFileName(path), path, type, 0, entries, null)
    {
        var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        SafeFileHandle? companionHandle = null;
        try
        {
            var length = RandomAccess.GetLength(handle);
            long companionLength = 0;

            // GC ships 32-byte 0xAB/0xCD stub .mpk.ngc files next to self-contained
            // archives — those don't count as real companion data.
            if (companionPath != null && File.Exists(companionPath) && new FileInfo(companionPath).Length > 32)
            {
                companionHandle = File.OpenHandle(
                    companionPath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
                companionLength = RandomAccess.GetLength(companionHandle);
            }

            _handle = handle;
            _length = length;
            _companionHandle = companionHandle;
            _companionLength = companionLength;
        }
        catch
        {
            companionHandle?.Dispose();
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Adopts the exact original handle and extent used to produce this filesystem's listing.</summary>
    /// <param name="path">The original display and container naming path, never reopened.</param>
    /// <param name="type">The existing entry decoding interpretation.</param>
    /// <param name="entries">The original descriptors read from this same handle.</param>
    /// <param name="handle">The owned primary handle, transferred only after construction succeeds.</param>
    /// <param name="length">The captured original extent used for listing and subsequent range checks.</param>
    private FileArchiveFileSystem(string path, ArchiveAssetType type, IReadOnlyList<ArchiveEntry> entries,
        SafeFileHandle handle, long length)
        : base(Path.GetFileName(path), path, type, 0, entries, null)
    {
        _handle = handle;
        _length = length;
    }

    /// <summary>Reads metadata through one primary handle and transfers that same source into the filesystem.</summary>
    /// <param name="path">Original naming and diagnostic path.</param>
    /// <param name="type">The existing raw-range entry interpretation.</param>
    /// <param name="listing">The bounded listing implementation borrowing the complete original range.</param>
    /// <param name="openPrimary">Optional opener; any returned handle is always consumed by this factory.</param>
    /// <returns>The filesystem owning the exact handle and captured extent used for its descriptors.</returns>
    /// <exception cref="ArgumentNullException">The listing callback or returned handle is null.</exception>
    /// <exception cref="IOException">Opening, metadata or failed-admission retirement raises an I/O failure.</exception>
    /// <remarks>The production handle retains existing read sharing and positionless random access. A failed
    /// listing or base construction closes its handle only after marked prerequisites retire; the original error
    /// and secondary cleanup diagnostics remain reachable through existing Shared retryable ownership.</remarks>
    internal static FileArchiveFileSystem OpenWithListing(string path, ArchiveAssetType type,
        Func<Stream, List<ArchiveEntry>> listing, Func<string, SafeFileHandle>? openPrimary = null)
    {
        ArgumentNullException.ThrowIfNull(listing);
        var handle = openPrimary is null ? OpenPrimary(path) : openPrimary(path);
        ArgumentNullException.ThrowIfNull(handle);
        try
        {
            var length = RandomAccess.GetLength(handle);
            using var input = new ReadOnlyFileRangeStream(handle, 0, length);
            var entries = listing(input);
            return new FileArchiveFileSystem(path, type, entries, handle, length);
        }
        catch (Exception failure)
        {
            var owner = new MediaInputOwner(new ExploreArchiveOwner(handle));
            var pending = AssetInputRetirement.GetRetirement(failure, "FileArchiveFileSystem.ListingRetirement",
                ListingRetirementStages, []);
            if (pending is not null)
            {
                failure.Data[StreamingMediaProcess.RetirementDataKey] = new MediaInputOwner(pending, owner);
            }
            else
            {
                try
                {
                    handle.Dispose();
                }
                catch (Exception cleanup)
                {
                    failure.Data["FileArchiveFileSystem.PrimaryCleanupFailure"] = cleanup;
                    failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
                }
            }
            throw;
        }
    }

    /// <summary>Lists one captured WAD with its complete ordered HED selection before retiring the indexes.</summary>
    /// <param name="path">The original carrier naming path used only for companion selection and diagnostics.</param>
    /// <param name="openPrimary">Optional primary opener; its returned handle is consumed by the existing listing factory.</param>
    /// <param name="openIndex">Optional index opener; every returned stream is captured before validation or parsing.</param>
    /// <returns>The filesystem retaining the exact WAD handle and extent used for metadata validation.</returns>
    /// <remarks>Companion discovery runs once after primary capture. All HED holders are owned before the first
    /// index opens, and successful listing retires them before publication. Failed HED retirement remains ahead
    /// of primary retirement through the existing listing failure marker.</remarks>
    internal static FileArchiveFileSystem OpenWadWithListing(string path,
        Func<string, SafeFileHandle>? openPrimary = null, Func<string, Stream>? openIndex = null)
    {
        return OpenWithListing(path, ArchiveAssetType.Wad, primary =>
        {
            var companions = WadArchive.GetHedPaths(path)
                .Select(static indexPath => new RetainedArchiveCompanion(indexPath)).ToArray();
            var owner = new MediaInputOwner(companions);
            return ArchiveSnapshotPreparation.RunOwned(owner, () =>
            {
                var indexes = new List<(string Path, Stream Source)>(companions.Length);
                foreach (var companion in companions)
                {
                    indexes.Add((companion.Path, companion.Open(openIndex, CancellationToken.None)));
                }
                return WadArchive.GetFileList(primary, path, indexes, CancellationToken.None);
            }, "FileArchiveFileSystem.WadIndexCleanupFailure");
        }, openPrimary);
    }

    /// <summary>Opens the original production primary with unchanged read sharing and random access.</summary>
    /// <param name="path">The existing physical archive path.</param>
    /// <returns>The owned original primary handle.</returns>
    private static SafeFileHandle OpenPrimary(string path) =>
        File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);

    /// <summary>Reads and decodes one entry with the existing integer-sized byte-array limit.</summary>
    /// <param name="entry">The exact table occurrence to read.</param>
    /// <returns>The original decoded or uncompressed entry bytes.</returns>
    /// <exception cref="InvalidDataException">The entry exceeds the byte-array limit, references unavailable data or lies outside its container.</exception>
    /// <exception cref="EndOfStreamException">The underlying container ends before the validated range.</exception>
    public override byte[] ReadEntry(ArchiveEntry entry)
    {
        if (entry.Size > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{DisplayPath}::{entry.FullName}: entry size {entry.Size} exceeds the 2 GB per-entry limit.");
        }

        ValidateStoredEntry(entry);
        var storedSize = checked((int)ArchiveEntryDecoder.GetStoredSize(Type, entry));
        var (handle, position) = ResolveStoredRange(entry, storedSize);
        var stored = new byte[storedSize];
        var read = 0;
        while (read < storedSize)
        {
            var n = RandomAccess.Read(handle, stored.AsSpan(read), position + read);
            if (n == 0)
            {
                throw new EndOfStreamException($"{DisplayPath}::{entry.FullName}: unexpected end of container.");
            }

            read += n;
        }

        return ArchiveEntryDecoder.Decode(Type, entry, stored);
    }

    /// <summary>Opens raw entries as retained ranges and compressed PRE, PKR, ZIP or DTRZ entries as eagerly validated bounded snapshots.</summary>
    /// <param name="entry">The original table occurrence, including companion flags and offsets.</param>
    /// <param name="cancellationToken">Cancels opening; subsequent asynchronous reads accept their own token.</param>
    /// <returns>A caller-disposed independent cursor. Snapshot disposal retires its private decoded temporary file.</returns>
    /// <remarks>The caller retains its filesystem/source lease. Raw cursors borrow its handle; completed decoded snapshots own only their temporary files. No archive handle is reopened or transferred.</remarks>
    /// <exception cref="InvalidDataException">The entry references unavailable data or lies outside its container.</exception>
    /// <exception cref="OperationCanceledException">Opening was canceled.</exception>
    public override Stream OpenRead(ArchiveEntry entry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (entry.IsCompressed && Type is ArchiveAssetType.CompressedPre or ArchiveAssetType.Pkr
                or ArchiveAssetType.Zip or ArchiveAssetType.Dtrz)
        {
            return OpenCompressedEntry(entry, cancellationToken);
        }

        if (ArchiveEntryDecoder.RequiresDecoding(Type, entry))
        {
            return base.OpenRead(entry, cancellationToken);
        }

        ValidateStoredEntry(entry);
        var storedSize = ArchiveEntryDecoder.GetStoredSize(Type, entry);
        var (handle, position) = ResolveStoredRange(entry, storedSize);
        cancellationToken.ThrowIfCancellationRequested();
        return new ReadOnlyFileRangeStream(handle, position, storedSize);
    }

    /// <summary>Preserves original compressed-entry limits and ranges before exact-size snapshot preparation.</summary>
    /// <param name="entry">The exact compressed table occurrence, without name lookup.</param>
    /// <param name="cancellationToken">Cancels decoding, padding reads, and admission of the completed cursor.</param>
    /// <returns>An owning decoded snapshot at position zero, after exact-size validation completes.</returns>
    /// <exception cref="InvalidDataException">The declared decoded size exceeds the existing limit, the stored range is invalid, or decoded size differs.</exception>
    /// <exception cref="OverflowException">The existing integer-sized stored-payload limit is exceeded.</exception>
    /// <remarks>FileShare.Read excludes ordinary concurrent modification. For an externally truncated, malformed codec stream,
    /// PKR/ZIP/DTRZ decode and container-extent failure ordering can differ from the former whole-stored-array
    /// path. PRE captures the complete stored range first, preserving its input-I/O-before-decoding boundary.</remarks>
    private Stream OpenCompressedEntry(ArchiveEntry entry, CancellationToken cancellationToken)
    {
        if (entry.Size > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{DisplayPath}::{entry.FullName}: entry size {entry.Size} exceeds the 2 GB per-entry limit.");
        }

        ValidateStoredEntry(entry);
        var storedSize = checked((int)ArchiveEntryDecoder.GetStoredSize(Type, entry));
        var (handle, position) = ResolveStoredRange(entry, storedSize);
        cancellationToken.ThrowIfCancellationRequested();
        ReadOnlyFileRangeStream stored;
        try
        {
            stored = new ReadOnlyFileRangeStream(handle, position, storedSize);
        }
        catch (ArgumentOutOfRangeException exception) when (exception.ParamName is "offset" or "length")
        {
            // The cached range was valid: a new shortage is the old eager container-read EOF boundary.
            throw new EndOfStreamException(
                $"{DisplayPath}::{entry.FullName}: unexpected end of container.", exception);
        }

        using (stored)
        {
            try
            {
                if (Type == ArchiveAssetType.CompressedPre)
                {
                    return PreEntrySnapshot.Open(stored, storedSize, entry.Size, cancellationToken);
                }

                return Type == ArchiveAssetType.Pkr
                    ? PkrEntrySnapshot.Open(stored, entry.Size, cancellationToken)
                    : DeflateEntrySnapshot.Open(stored, entry.Size, cancellationToken);
            }
            catch (EndOfStreamException exception)
            {
                throw new EndOfStreamException(
                    $"{DisplayPath}::{entry.FullName}: unexpected end of container.", exception);
            }
        }
    }

    /// <summary>Rejects THUG-era WAD references to loose files before reading the stored range.</summary>
    /// <param name="entry">The original entry with its type-specific flag and directory.</param>
    /// <exception cref="InvalidDataException">The entry's data is outside the WAD.</exception>
    private void ValidateStoredEntry(ArchiveEntry entry)
    {
        if (Type == ArchiveAssetType.Wad && entry.IsCompressed && !string.IsNullOrEmpty(entry.Directory))
        {
            throw new InvalidDataException(
                $"{DisplayPath}::{entry.FullName}: NO_WAD entry (data ships as a loose file, not in the WAD).");
        }
    }

    /// <summary>Resolves one complete main or companion range using the archive's existing offset rules.</summary>
    /// <param name="entry">The original entry, without resolving a possibly duplicated name.</param>
    /// <param name="storedSize">The type-specific on-disk byte count.</param>
    /// <returns>The borrowed handle and absolute offset; a range never spans two files.</returns>
    /// <exception cref="InvalidDataException">A required companion is missing or the whole range is invalid.</exception>
    private (SafeFileHandle Handle, long Position) ResolveStoredRange(ArchiveEntry entry, long storedSize)
    {

        // PAK: companion-resident entries carry raw .pab/.mpk offsets; LE entries
        // whose resolved position runs past the pak continue into the .pab at
        // (resolved − pak length) — the same rules PakArchive.ExtractFiles applies.
        var handle = _handle;
        var position = entry.Offset;
        var sourceLength = _length;
        if (Type == ArchiveAssetType.Pak)
        {
            if (entry.InCompanion)
            {
                handle = _companionHandle
                         ?? throw new InvalidDataException(
                             $"{DisplayPath}::{entry.FullName}: companion-resident entry but no data file found.");
                sourceLength = _companionLength;
            }
            else if (!IsRangeWithin(position, storedSize, _length) && _companionHandle != null)
            {
                handle = _companionHandle;
                position -= _length;
                sourceLength = _companionLength;
            }
        }

        if (!IsRangeWithin(position, storedSize, sourceLength))
        {
            throw new InvalidDataException(
                $"{DisplayPath}::{entry.FullName}: data range starting at {position} with length {storedSize} " +
                $"is outside the container (length {sourceLength}).");
        }

        return (handle, position);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _handle.Dispose();
            _companionHandle?.Dispose();
        }

        base.Dispose(disposing);
    }
}
