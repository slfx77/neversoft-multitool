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
    private readonly MediaInputOwner? _inputOwner;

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

    /// <summary>Adopts captured PAK and optional companion ranges through their existing ordered input owner.</summary>
    /// <param name="path">The original naming path, never reopened by this filesystem.</param>
    /// <param name="entries">The descriptors parsed from these same primary coordinates.</param>
    /// <param name="handle">The captured primary handle, retained by the transferred owner.</param>
    /// <param name="length">The primary extent captured before metadata admission.</param>
    /// <param name="companionHandle">The selected real PAB or MPK handle, or null for absent and short-stub data.</param>
    /// <param name="companionLength">The captured selected companion extent.</param>
    /// <param name="inputOwner">The existing PAB-before-primary retirement owner, transferred after successful construction.</param>
    private FileArchiveFileSystem(string path, IReadOnlyList<ArchiveEntry> entries, SafeFileHandle handle,
        long length, SafeFileHandle? companionHandle, long companionLength, MediaInputOwner inputOwner)
        : base(Path.GetFileName(path), path, ArchiveAssetType.Pak, 0, entries, null)
    {
        _handle = handle;
        _length = length;
        _companionHandle = companionHandle;
        _companionLength = companionLength;
        _inputOwner = inputOwner;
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
            RetireFailedInput(failure, owner, "FileArchiveFileSystem.ListingRetirement",
                "FileArchiveFileSystem.PrimaryCleanupFailure");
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

    /// <summary>Captures one PAK and its selected PAB or MPK for metadata and subsequent member reads.</summary>
    /// <param name="path">The original primary path supplying platform semantics and companion selection.</param>
    /// <param name="openPrimary">Optional primary opener; every returned handle is consumed before further I/O.</param>
    /// <param name="openCompanion">Optional selected-companion opener, with the same ownership transfer.</param>
    /// <returns>A raw file, bounded Deflate snapshot or LZSS weak-buffer filesystem; empty wrapped tables retain their null result.</returns>
    /// <remarks>Raw admission reads the complete original before metadata. Deflate retains decoded private files
    /// and their preparation until filesystem retirement; LZSS retains its existing weak arrays and reloads.
    /// Marked failures keep original prerequisites ahead of captured companion and primary handles.
    /// Neither snapshot reads nor weak-buffer reloads reopen a naming path.</remarks>
    internal static IArchiveFileSystem? OpenPakWithListing(string path,
        Func<string, SafeFileHandle>? openPrimary = null, Func<string, SafeFileHandle>? openCompanion = null)
    {
        var handle = openPrimary is null ? OpenPrimary(path) : openPrimary(path);
        ArgumentNullException.ThrowIfNull(handle);
        var sourceOwner = new MediaInputOwner(new ExploreArchiveOwner(handle));
        var cursorOwner = new MediaInputOwner();
        MediaInputOwner? preparationOwner = null;
        try
        {
            var length = RandomAccess.GetLength(handle);
            var primary = new ReadOnlyFileRangeStream(handle, 0, length);
            cursorOwner = new MediaInputOwner(new ExploreArchiveOwner(primary));
            var prepared = new PakArchivePreparation(primary, path);
            preparationOwner = new MediaInputOwner(prepared);
            prepared.Initialize();
            var codec = prepared.WrapperCodec;
            if (codec == PakArchive.PakWrapperCodec.None)
            {
                primary.Position = 0;
                primary.CopyTo(Stream.Null, 64 * 1024);
            }

            var companionPath = PakArchive.GetPabPath(path);
            var candidate = File.Exists(companionPath) && new FileInfo(companionPath).Length > 32;
            // The original raw route parses metadata before its optional companion opens.
            var entries = codec == PakArchive.PakWrapperCodec.None
                ? PakArchive.GetFileList(prepared, candidate) : null;
            SafeFileHandle? companionHandle = null;
            long companionLength = 0;
            if (candidate)
            {
                var captured = openCompanion is null ? OpenPrimary(companionPath) : openCompanion(companionPath);
                ArgumentNullException.ThrowIfNull(captured);
                var companionOwner = new MediaInputOwner(new ExploreArchiveOwner(captured));
                sourceOwner = new MediaInputOwner(companionOwner, sourceOwner);
                companionLength = RandomAccess.GetLength(captured);
                if (companionLength > 32)
                {
                    companionHandle = captured;
                }
                else
                {
                    // A candidate replaced by a short stub remains absent; retire its captured handle now.
                    ArchiveSnapshotPreparation.RunOwned(companionOwner, static () => true,
                        "FileArchiveFileSystem.PakStubCleanupFailure");
                    companionLength = 0;
                }
            }

            byte[]? companionData = null;
            Stream? companionCoordinates = null;
            if (codec != PakArchive.PakWrapperCodec.None && companionHandle is not null)
            {
                var companion = new ReadOnlyFileRangeStream(companionHandle, 0, companionLength);
                cursorOwner = new MediaInputOwner(new ExploreArchiveOwner(companion), cursorOwner);
                var companionPayload = prepared.GetCompanion(companion);
                if (codec == PakArchive.PakWrapperCodec.Deflate)
                {
                    companionCoordinates = companionPayload?.GetPayloadStream();
                }
                else
                {
                    companionData = companionPayload?.ReadAllBytes();
                }
            }
            if (entries is null)
            {
                entries = PakArchive.GetFileList(prepared, companionHandle is not null);
            }
            else if (candidate && companionHandle is null)
            {
                foreach (var entry in entries)
                {
                    entry.IsCompressed = false;
                }
            }

            IArchiveFileSystem? filesystem;
            if (codec == PakArchive.PakWrapperCodec.None)
            {
                filesystem = new FileArchiveFileSystem(path, entries, handle, length,
                    companionHandle, companionLength, sourceOwner);
            }
            else if (entries.Count == 0)
            {
                filesystem = null;
            }
            else if (codec == PakArchive.PakWrapperCodec.Deflate)
            {
                var retainedOwner = new MediaInputOwner(preparationOwner, cursorOwner, sourceOwner);
                return CapturedArchiveFileSystem.CreatePhysicalPak(path, entries,
                    prepared.Data.GetPayloadStream(), companionCoordinates, retainedOwner);
            }
            else
            {
                filesystem = new BufferArchiveFileSystem(prepared.Data.ReadAllBytes(), Path.GetFileName(path),
                    path, ArchiveAssetType.Pak, 0, entries, null, CreatePakReload(handle, length, path, codec),
                    companionData, companionHandle is null ? null : CreatePakCompanionReload(
                        companionHandle, companionLength, codec), sourceOwner);
            }

            var transientOwner = new MediaInputOwner(preparationOwner, cursorOwner);
            var result = ArchiveSnapshotPreparation.RunOwned(transientOwner, () => filesystem,
                "FileArchiveFileSystem.PakPreparationCleanupFailure");
            return result is not null ? result : ArchiveSnapshotPreparation.RunOwned(sourceOwner,
                static () => (IArchiveFileSystem?)null, "FileArchiveFileSystem.PakEmptyCleanupFailure");
        }
        catch (Exception failure)
        {
            var owner = preparationOwner is null ? new MediaInputOwner(cursorOwner, sourceOwner)
                : new MediaInputOwner(preparationOwner, cursorOwner, sourceOwner);
            RetireFailedInput(failure, owner, "FileArchiveFileSystem.PakAdmissionRetirement",
                "FileArchiveFileSystem.PakInputCleanupFailure");
            throw;
        }
    }

    /// <summary>Captures a JAMDAT primary and its exact numeric companions for listing and weak-buffer reloads.</summary>
    /// <param name="path">The original game.0 naming path supplying the companion discovery directory.</param>
    /// <param name="openPrimary">Optional primary opener; its returned handle is owned before extent or header I/O.</param>
    /// <param name="openChunk">Optional numeric-companion opener; each returned stream is captured by its existing holder.</param>
    /// <returns>An owned buffer filesystem whose listing and members share the same original joined coordinates.</returns>
    /// <remarks>Discovers the numeric selection once through the captured primary. Every companion holder is
    /// owned before the first opens. Joined arrays remain weak; reloads retain only the exact original stream
    /// sequence. Marked failed work retires before companions, the primary cursor and its original handle.</remarks>
    /// <exception cref="ArgumentNullException">An opener returns no source.</exception>
    /// <exception cref="ArgumentException">A captured companion cannot read or seek.</exception>
    /// <exception cref="InvalidDataException">The original header, numeric selection, extents or member grammar are invalid.</exception>
    /// <exception cref="IOException">Opening, reading or failed-admission retirement raises an I/O failure.</exception>
    internal static BufferArchiveFileSystem OpenJamdatWithListing(string path,
        Func<string, SafeFileHandle>? openPrimary = null, Func<string, Stream>? openChunk = null)
    {
        var handle = openPrimary is null ? OpenPrimary(path) : openPrimary(path);
        ArgumentNullException.ThrowIfNull(handle);
        var inputOwner = new MediaInputOwner(new ExploreArchiveOwner(handle));
        try
        {
            var length = RandomAccess.GetLength(handle);
            var primary = new ReadOnlyFileRangeStream(handle, 0, length);
            inputOwner = new MediaInputOwner(new ExploreArchiveOwner(primary), inputOwner);
            var chunkPaths = JamdatArchive.GetChunkPaths(primary, path);
            var companions = chunkPaths.Skip(1)
                .Select(static chunkPath => new RetainedArchiveCompanion(chunkPath)).ToArray();
            inputOwner = new MediaInputOwner(new MediaInputOwner(companions), inputOwner);
            var chunks = new Stream[chunkPaths.Count];
            chunks[0] = primary;
            for (var index = 0; index < companions.Length; index++)
            {
                chunks[index + 1] = companions[index].Open(openChunk, CancellationToken.None);
            }
            var data = JamdatArchive.ReadData(chunks);
            var entries = JamdatArchive.GetFileList(data);
            return new BufferArchiveFileSystem(data, Path.GetFileName(path), path, ArchiveAssetType.Jamdat,
                0, entries, null, CreateJamdatReload(chunks), null, null, inputOwner);
        }
        catch (Exception failure)
        {
            RetireFailedInput(failure, inputOwner, "FileArchiveFileSystem.JamdatAdmissionRetirement",
                "FileArchiveFileSystem.JamdatInputCleanupFailure");
            throw;
        }
    }

    /// <summary>Creates a weak-buffer reload whose closure retains only the exact original chunk streams.</summary>
    /// <param name="chunks">The separately owned primary cursor and original numeric companions in discovery order.</param>
    /// <returns>The unchanged joined-data reader without path discovery, source opening or retained initial arrays.</returns>
    private static Func<byte[]> CreateJamdatReload(Stream[] chunks) => () => JamdatArchive.ReadData(chunks);

    /// <summary>Creates a weak-buffer reload whose closure retains only original primary coordinates and naming.</summary>
    /// <param name="handle">The separately owned original primary handle.</param>
    /// <param name="length">Its captured encoded extent.</param>
    /// <param name="path">The original platform naming path.</param>
    /// <param name="codec">The original wrapper interpretation required by the retained descriptors.</param>
    /// <returns>A decoder borrowing the same captured source on every reload.</returns>
    private static Func<byte[]> CreatePakReload(SafeFileHandle handle, long length, string path,
        PakArchive.PakWrapperCodec codec) => () => ReloadPak(handle, length, path, codec);

    /// <summary>Decodes the original primary while preserving preparation and cursor retirement prerequisites.</summary>
    /// <param name="handle">The captured original handle, never reopened.</param>
    /// <param name="length">The original encoded extent.</param>
    /// <param name="path">The original platform naming path.</param>
    /// <param name="codec">The wrapper interpretation required by the captured entry table.</param>
    /// <returns>The decoder's original coordinate array without copying it.</returns>
    private static byte[] ReloadPak(SafeFileHandle handle, long length, string path,
        PakArchive.PakWrapperCodec codec)
    {
        var input = new ReadOnlyFileRangeStream(handle, 0, length);
        var cursorOwner = new MediaInputOwner(new ExploreArchiveOwner(input));
        MediaInputOwner? preparationOwner = null;
        try
        {
            var prepared = new PakArchivePreparation(input, path);
            preparationOwner = new MediaInputOwner(prepared);
            return RunOwnedReload(new MediaInputOwner(preparationOwner, cursorOwner), () =>
            {
                prepared.Initialize();
                if (prepared.WrapperCodec != codec)
                {
                    throw new InvalidDataException("PAK reload no longer matches its captured wrapper interpretation.");
                }
                return prepared.Data.ReadAllBytes();
            }, "FileArchiveFileSystem.PakReloadRetirement", "FileArchiveFileSystem.PakReloadCleanupFailure");
        }
        catch (Exception failure) when (preparationOwner is null)
        {
            RetireFailedInput(failure, cursorOwner, "FileArchiveFileSystem.PakReloadRetirement",
                "FileArchiveFileSystem.PakReloadCleanupFailure");
            throw;
        }
    }

    /// <summary>Creates a companion reload retaining only its captured encoded coordinates and primary codec.</summary>
    /// <param name="handle">The separately owned original companion handle.</param>
    /// <param name="length">Its captured encoded extent.</param>
    /// <param name="codec">The original primary wrapper interpretation.</param>
    /// <returns>A companion decoder that does not materialize another primary array.</returns>
    private static Func<byte[]> CreatePakCompanionReload(SafeFileHandle handle, long length,
        PakArchive.PakWrapperCodec codec) => () => ReloadPakCompanion(handle, length, codec);

    /// <summary>Reuses companion decoding while retaining its view and cursor behind any marked failed work.</summary>
    /// <param name="handle">The captured original companion handle.</param>
    /// <param name="length">The captured encoded companion extent.</param>
    /// <param name="codec">The original primary wrapper interpretation.</param>
    /// <returns>The original decoded companion coordinates.</returns>
    private static byte[] ReloadPakCompanion(SafeFileHandle handle, long length, PakArchive.PakWrapperCodec codec)
    {
        var input = new ReadOnlyFileRangeStream(handle, 0, length);
        var cursorOwner = new MediaInputOwner(new ExploreArchiveOwner(input));
        MediaInputOwner? dataOwner = null;
        try
        {
            var data = new PakArchiveData(input);
            dataOwner = new MediaInputOwner(new ExploreArchiveOwner(data));
            return RunOwnedReload(new MediaInputOwner(dataOwner, cursorOwner),
                () => PakArchivePreparation.DecodeCompanion(data, codec),
                "FileArchiveFileSystem.PakCompanionReloadRetirement",
                "FileArchiveFileSystem.PakCompanionReloadCleanupFailure");
        }
        catch (Exception failure) when (dataOwner is null)
        {
            RetireFailedInput(failure, cursorOwner, "FileArchiveFileSystem.PakCompanionReloadRetirement",
                "FileArchiveFileSystem.PakCompanionReloadCleanupFailure");
            throw;
        }
    }

    /// <summary>Projects nested reload prerequisites before the existing helper can retire borrowed views or cursors.</summary>
    /// <typeparam name="TResult">The original decoded-coordinate result.</typeparam>
    /// <param name="owner">The existing preparation and cursor owner, separate from original handles.</param>
    /// <param name="operation">The unchanged synchronous decoder borrowing those resources.</param>
    /// <param name="retirementKey">The existing collector's cached projection key.</param>
    /// <param name="cleanupFailureKey">The diagnostic key for secondary transient retirement failure.</param>
    /// <returns>The original result after transient retirement completes.</returns>
    private static TResult RunOwnedReload<TResult>(MediaInputOwner owner, Func<TResult> operation,
        string retirementKey, string cleanupFailureKey)
    {
        return ArchiveSnapshotPreparation.RunOwned(owner, () =>
        {
            try
            {
                return operation();
            }
            catch (Exception failure)
            {
                var pending = AssetInputRetirement.GetRetirement(failure, retirementKey, ListingRetirementStages, []);
                if (pending is not null)
                {
                    failure.Data[StreamingMediaProcess.RetirementDataKey] = pending;
                }
                throw;
            }
        }, cleanupFailureKey);
    }

    /// <summary>Retires one failed admission's existing owner after marked prerequisites, preserving the primary error.</summary>
    /// <param name="failure">The original completed opener, listing, or preparation error.</param>
    /// <param name="owner">All captured resources in their existing dependency order.</param>
    /// <param name="retirementKey">The existing collector's cached projection key for this boundary.</param>
    /// <param name="cleanupFailureKey">The diagnostic key for a secondary cleanup failure.</param>
    private static void RetireFailedInput(Exception failure, MediaInputOwner owner, string retirementKey,
        string cleanupFailureKey)
    {
        var pending = AssetInputRetirement.GetRetirement(failure, retirementKey, ListingRetirementStages, []);
        if (pending is not null)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = new MediaInputOwner(pending, owner);
            return;
        }
        try
        {
            owner.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception cleanup)
        {
            failure.Data[cleanupFailureKey] = cleanup;
            failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        }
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
            if (_inputOwner is not null)
            {
                _inputOwner.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            else
            {
                _handle.Dispose();
                _companionHandle?.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
