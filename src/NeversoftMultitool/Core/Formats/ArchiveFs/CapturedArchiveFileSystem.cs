// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Nds;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>Reads captured archives, wrapped PAKs and original JAMDAT chunk coordinates without container arrays.</summary>
/// <remarks>The caller retains its source lease and drains reads before filesystem disposal. Member preparation
/// is serialized; admitted member cursors own separate snapshots and survive this filesystem's retirement.
/// Original grammars and the requested-entry array API remain. JAMDAT admission validates all numeric chunk
/// extents and its member table without reading opaque member payloads.</remarks>
internal sealed class CapturedArchiveFileSystem : ArchiveFileSystemBase
{
    private static readonly IReadOnlyList<IReadOnlyList<string>> ParentRetirementStages =
    [
        [StreamingMediaProcess.RetirementDataKey],
        ["PreEntrySnapshot.EncodedInputRetirement"],
        ["PreEntrySnapshot.DecodedInputRetirement"],
        ["SeekableInputSnapshot.InputRetirement"]
    ];
    private readonly Lock _gate = new();
    private readonly Stream _primary;
    private readonly Stream? _companion;
    private readonly MediaInputOwner _inputOwner;
    private bool _disposed;

    /// <summary>Adopts a completely captured archive after the original member cursor has retired.</summary>
    /// <param name="parent">The borrowed original archive, never owned by this child.</param>
    /// <param name="entry">The exact selected occurrence, used only for original display identity.</param>
    /// <param name="type">The original PKR, PRE, SDAT, mobile or PAK interpretation.</param>
    /// <param name="entries">The unchanged ordered catalog.</param>
    /// <param name="primary">The stable raw or decoded coordinates retained by the input owner.</param>
    /// <param name="inputOwner">The existing owner retaining every private cursor through retryable retirement.</param>
    /// <param name="companion">The exact selected PAK companion coordinates, or null when none was admitted.</param>
    internal CapturedArchiveFileSystem(IArchiveFileSystem parent, ArchiveEntry entry, ArchiveAssetType type, List<ArchiveEntry> entries,
        Stream primary, MediaInputOwner inputOwner, Stream? companion = null)
        : base($"{parent.DisplayPath}::{entry.FullName}", parent.ContainerPath, type,
            parent.NestingDepth + 1, entries, parent)
    {
        _primary = primary;
        _companion = companion;
        _inputOwner = inputOwner;
    }

    /// <summary>Adopts prepared coordinates with their original physical archive identity.</summary>
    /// <param name="path">The original display and container path, never reopened for member reads.</param>
    /// <param name="entries">The complete ordered catalog parsed from these same coordinates.</param>
    /// <param name="primary">The stable primary coordinate stream retained by the owner.</param>
    /// <param name="companion">The selected stable companion coordinate stream, or null.</param>
    /// <param name="inputOwner">The retryable owner transferred after successful construction.</param>
    /// <param name="type">The already validated physical PAK or JAMDAT interpretation.</param>
    private CapturedArchiveFileSystem(string path, List<ArchiveEntry> entries, Stream primary,
        Stream? companion, MediaInputOwner inputOwner, ArchiveAssetType type)
        : base(Path.GetFileName(path), path, type, 0, entries, null)
    {
        _primary = primary;
        _companion = companion;
        _inputOwner = inputOwner;
    }

    /// <summary>Adopts a physical wrapped PAK's prepared coordinates and original source lifetime without copying.</summary>
    /// <param name="path">The original primary display and container path, never reopened.</param>
    /// <param name="entries">The unchanged descriptors parsed from the same decoded primary.</param>
    /// <param name="primary">The prepared primary snapshot stream.</param>
    /// <param name="companion">The prepared selected PAB snapshot stream, or null.</param>
    /// <param name="inputOwner">The owner retiring preparation, borrowed cursors and original handles in order.</param>
    /// <returns>The filesystem owning these inputs after successful construction.</returns>
    /// <exception cref="ArgumentNullException">A required coordinate, catalog or owner is null.</exception>
    internal static CapturedArchiveFileSystem CreatePhysicalPak(string path, List<ArchiveEntry> entries,
        Stream primary, Stream? companion, MediaInputOwner inputOwner)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(inputOwner);
        return new CapturedArchiveFileSystem(path, entries, primary, companion, inputOwner, ArchiveAssetType.Pak);
    }

    /// <summary>Adopts validated original JAMDAT chunk coordinates without joining their payloads in memory.</summary>
    /// <param name="path">The original game.0 identity, never reopened by this filesystem.</param>
    /// <param name="entries">The ordered catalog parsed from these same captured coordinates.</param>
    /// <param name="primary">The borrowed logical cursor over the exact original numeric chunk sequence.</param>
    /// <param name="inputOwner">The owner retiring this cursor before the captured chunks and original handle.</param>
    /// <returns>The filesystem owning the admitted coordinate cursor and its existing input owner.</returns>
    /// <exception cref="ArgumentNullException">The catalog, coordinates or owner is null.</exception>
    internal static CapturedArchiveFileSystem CreatePhysicalJamdat(string path, List<ArchiveEntry> entries,
        Stream primary, MediaInputOwner inputOwner)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(inputOwner);
        return new CapturedArchiveFileSystem(path, entries, primary, null, inputOwner, ArchiveAssetType.Jamdat);
    }

    /// <summary>Captures a raw, Deflate or LZSS nested PAK and its exact optional sibling without container arrays.</summary>
    /// <param name="parent">The borrowed original filesystem, retained through admission by its caller.</param>
    /// <param name="entry">The exact primary occurrence; its name retains original platform interpretation.</param>
    /// <param name="cancellationToken">Cancels complete captures and admission, not subsequent child reads.</param>
    /// <returns>The independently captured child, or null if no raw or wrapped table is recognized.</returns>
    /// <remarks>Original bytes are captured and their cursor retired before probing. Wrapped coordinates use
    /// bounded private files; encoded captures retire once those decoded coordinates are admitted. No wrapped
    /// input is published unless the unchanged PAK table probe succeeds. The descriptor-size companion gate,
    /// first path occurrence and unreadable-companion policy remain.</remarks>
    /// <exception cref="InvalidDataException">A raw table has no entries or a captured range violates its old limit.</exception>
    /// <exception cref="IOException">Capture or original-cursor retirement fails.</exception>
    /// <exception cref="OperationCanceledException">Capture or admission was canceled.</exception>
    internal static CapturedArchiveFileSystem? TryOpenNestedPak(IArchiveFileSystem parent, ArchiveEntry entry,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (parent is FileArchiveFileSystem or BufferArchiveFileSystem && entry.Size > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{parent.DisplayPath}::{entry.FullName}: entry size {entry.Size} exceeds the 2 GB per-entry limit.");
        }

        const string retirementPrefix = "CapturedArchiveFileSystem.NestedPakInput";
        var source = OpenOriginal(parent, entry, cancellationToken);
        var preparation = TakeNestedInput(source, "PAK", retirementPrefix);
        var encodedOwner = new MediaInputOwner(preparation);
        var owner = encodedOwner;
        try
        {
            InitializeNestedInput(preparation, cancellationToken);
            var primary = preparation.Stream;
            bool isRaw;
            using (var probe = new PakArchiveData(primary))
            {
                isRaw = PakArchive.IsPakTable(probe, entry.Name);
            }
            cancellationToken.ThrowIfCancellationRequested();
            var wrapped = !isRaw;
            var codec = PakArchive.PakWrapperCodec.None;
            if (wrapped)
            {
                var decoded = TryPreparePakWrapper(primary, entry.Name, cancellationToken);
                if (decoded.Snapshot is null)
                {
                    RetirePakInput(owner);
                    return null;
                }
                owner = new MediaInputOwner(new ExploreArchiveOwner(decoded.Snapshot), owner);
                primary = decoded.Snapshot.Stream;
                codec = decoded.Codec;
                RetirePakInput(encodedOwner);
            }
            var companion = TryCapturePakCompanion(parent, entry, cancellationToken);
            Stream? companionCoordinates = companion?.Stream;
            if (companion is not null)
            {
                var companionOwner = new MediaInputOwner(companion);
                owner = new MediaInputOwner(companionOwner, owner);
                if (wrapped)
                {
                    var decoded = codec == PakArchive.PakWrapperCodec.Deflate
                        ? PakDeflateSnapshot.TryCreate(companionCoordinates!, cancellationToken)
                        : PakLzssSnapshot.Create(companionCoordinates!, cancellationToken);
                    if (decoded is null)
                    {
                        throw new InvalidDataException(
                            "PAK companion .pab did not inflate with the archive's deflate wrapper.");
                    }
                    owner = new MediaInputOwner(new ExploreArchiveOwner(decoded), owner);
                    companionCoordinates = decoded.Stream;
                    RetirePakInput(companionOwner);
                }
            }
            using var prepared = new PakArchivePreparation(primary, entry.Name);
            prepared.Initialize(cancellationToken);
            var entries = PakArchive.GetFileList(prepared, companion is not null);
            if (entries.Count == 0)
            {
                throw new InvalidDataException("The nested PAK contains no entries.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new CapturedArchiveFileSystem(parent, entry, ArchiveAssetType.Pak, entries,
                primary, owner, companionCoordinates);
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [owner], retirementPrefix);
            throw;
        }
    }

    /// <summary>Applies the original Deflate-before-LZSS table admission without container-sized arrays.</summary>
    /// <param name="encoded">The separately retained seekable encoded primary.</param>
    /// <param name="originalName">The exact primary member name supplying platform-specific entry flags.</param>
    /// <param name="cancellationToken">Cancels decoding, table validation and final admission.</param>
    /// <returns>The accepted owning snapshot and codec, or no snapshot when neither decoded table is recognized.</returns>
    /// <exception cref="IOException">Encoded input, private storage or rejected-stage retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The original admission token is canceled.</exception>
    private static (SeekableInputSnapshot? Snapshot, PakArchive.PakWrapperCodec Codec) TryPreparePakWrapper(
        Stream encoded, string originalName, CancellationToken cancellationToken)
    {
        encoded.Position = 0;
        var decoded = PakDeflateSnapshot.TryCreate(encoded, cancellationToken);
        if (decoded is not null)
        {
            decoded = ValidatePakSnapshot(decoded, originalName, cancellationToken);
            if (decoded is not null)
            {
                return (decoded, PakArchive.PakWrapperCodec.Deflate);
            }
        }
        encoded.Position = 0;
        decoded = ValidatePakSnapshot(PakLzssSnapshot.Create(encoded, cancellationToken), originalName, cancellationToken);
        return (decoded, decoded is null ? PakArchive.PakWrapperCodec.None : PakArchive.PakWrapperCodec.Lzss);
    }

    /// <summary>Transfers a decoded snapshot only after its unchanged PAK table probe succeeds.</summary>
    /// <param name="snapshot">The snapshot whose ownership transfers to this validation boundary.</param>
    /// <param name="originalName">The exact primary member name supplying platform-specific entry flags.</param>
    /// <param name="cancellationToken">Cancels final validation before ownership can leave this boundary.</param>
    /// <returns>The same owning snapshot, or null after complete rejected-stage retirement.</returns>
    /// <exception cref="Exception">Validation or retirement fails, preserving retryable owner markers.</exception>
    private static SeekableInputSnapshot? ValidatePakSnapshot(SeekableInputSnapshot snapshot,
        string originalName, CancellationToken cancellationToken)
    {
        var owner = new MediaInputOwner(new ExploreArchiveOwner(snapshot));
        try
        {
            bool recognized;
            using (var probe = new PakArchiveData(snapshot.Stream))
            {
                recognized = PakArchive.IsPakTable(probe, originalName);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (recognized)
            {
                return snapshot;
            }
            RetirePakInput(owner);
            return null;
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [owner],
                "CapturedArchiveFileSystem.PakWrapperValidation");
            throw;
        }
    }

    /// <summary>Retires a completed preparation without immediately retrying a failed cleanup during admission.</summary>
    /// <param name="owner">The exact source or snapshot owner to retire.</param>
    /// <exception cref="Exception">Cleanup fails; the same retryable owner remains on the original exception.</exception>
    private static void RetirePakInput(MediaInputOwner owner)
    {
        try
        {
            AssetInputRetirement.RetireOwner(owner);
        }
        catch (Exception failure)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
            throw;
        }
    }

    /// <summary>Captures only the first original same-directory PAB or MPK selected by the existing path index.</summary>
    /// <param name="parent">The borrowed filesystem supplying original path occurrence precedence.</param>
    /// <param name="primary">The original primary name and directory, without another primary lookup.</param>
    /// <param name="cancellationToken">Cancels optional capture; cancellation and marked cleanup remain terminal.</param>
    /// <returns>The completely captured companion, or null for a stub, missing or ordinarily unreadable sibling.</returns>
    private static ArchiveSnapshotPreparation? TryCapturePakCompanion(IArchiveFileSystem parent, ArchiveEntry primary,
        CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(PakArchive.GetPabPath(primary.Name));
        var entry = parent.FindByPath(string.IsNullOrEmpty(primary.Directory) ? name : $"{primary.Directory}/{name}");
        if (entry is not { Size: > 32 })
        {
            return null;
        }

        const string retirementPrefix = "CapturedArchiveFileSystem.NestedPakCompanion";
        MediaInputOwner? owner = null;
        try
        {
            var source = OpenOriginal(parent, entry, cancellationToken);
            var preparation = TakeNestedInput(source, "PAB", retirementPrefix);
            owner = new MediaInputOwner(preparation);
            InitializeNestedInput(preparation, cancellationToken);
            return preparation;
        }
        catch (Exception failure)
        {
            if (owner is not null)
            {
                AssetInputRetirement.RetireFailedAdmission(failure, [owner], retirementPrefix);
            }
            if (failure is InvalidDataException or IOException or ArgumentException or OverflowException
                && AssetInputRetirement.GetRetirement(failure, retirementPrefix + ".OptionalRetirement",
                    [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]], []) is null)
            {
                return null;
            }
            throw;
        }
    }

    /// <summary>Captures the exact nested occurrence before applying its existing metadata grammar and naming gate.</summary>
    /// <param name="parent">The original filesystem, retained by the caller through admission.</param>
    /// <param name="entry">The exact original occurrence, without a basename or path lookup.</param>
    /// <param name="cancellationToken">Cancels bounded capture and final admission, not later child reads.</param>
    /// <returns>A child owning only its private complete snapshot.</returns>
    /// <exception cref="InvalidDataException">The original size, grammar, PRX content or nonempty catalog gate fails.</exception>
    /// <exception cref="IOException">Input capture, private storage or original-cursor retirement fails.</exception>
    /// <exception cref="OperationCanceledException">Capture or final admission was canceled.</exception>
    /// <remarks>All encoded bytes are admitted before parsing. Successful preparation closes the original
    /// cursor before the child is published. Failed cleanup remains a marked prerequisite of source retirement.
    /// Copy memory is bounded; the complete capture still requires O(container bytes) temporary disk.</remarks>
    internal static CapturedArchiveFileSystem OpenNested(IArchiveFileSystem parent, ArchiveEntry entry,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (parent is FileArchiveFileSystem or BufferArchiveFileSystem && entry.Size > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{parent.DisplayPath}::{entry.FullName}: entry size {entry.Size} exceeds the 2 GB per-entry limit.");
        }

        var extension = ArchiveTypeDetector.GetArchiveExtension(entry.Name);
        var retirementPrefix = extension switch
        {
            ".pkr" => "PkrArchiveFileSystem.NestedInput",
            ".sdat" => "CapturedArchiveFileSystem.NestedSdatInput",
            ".raw" or ".dat" or ".dz" => "CapturedArchiveFileSystem.NestedMobileInput",
            _ => "CapturedArchiveFileSystem.NestedPreInput"
        };
        var source = OpenOriginal(parent, entry, cancellationToken);
        var formatName = extension switch
        {
            ".pkr" => "PKR",
            ".sdat" => "SDAT",
            ".raw" => "J2ME resource",
            ".dat" => "Zodiac DAT",
            ".dz" => "DTRZ",
            _ => "PRE"
        };
        var preparation = TakeNestedInput(source, formatName, retirementPrefix);
        var owner = new MediaInputOwner(preparation);
        try
        {
            InitializeNestedInput(preparation, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (extension == ".raw" && !J2MeResourceArchive.IsResourceFileName(entry.Name))
            {
                throw new InvalidDataException("The nested RAW name is not a supported J2ME resource bundle.");
            }
            var input = preparation.Stream;
            var type = DetectCapturedType(input, extension);
            var entries = type switch
            {
                ArchiveAssetType.Pkr => PkrArchive.GetFileList(input),
                ArchiveAssetType.CompressedPre => CompressedPreArchive.GetFileList(input),
                ArchiveAssetType.Sdat => SdatArchive.GetFileList(preparation),
                ArchiveAssetType.J2meResource => J2MeResourceArchive.GetFileList(input),
                ArchiveAssetType.Zodiac => ZodiacArchive.GetFileList(input),
                ArchiveAssetType.Dtrz => DtrzArchive.GetFileList(input),
                _ => PreArchive.GetFileList(input)
            };
            if (entries.Count == 0)
            {
                throw new InvalidDataException($"The nested {formatName} contains no entries.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new CapturedArchiveFileSystem(parent, entry, type, entries, preparation.Stream, owner);
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [owner], retirementPrefix);
            throw;
        }
    }

    /// <summary>Selects existing stream grammars while preserving compressed PRE revision and PRX admission.</summary>
    /// <param name="input">The complete privately captured archive, borrowed and reset by each existing reader.</param>
    /// <param name="extension">The already admitted PKR, PRE-family, SDAT or mobile extension.</param>
    /// <returns>The unchanged entry interpretation for the existing metadata and member decoders.</returns>
    /// <exception cref="InvalidDataException">A PRX is not a recognized compressed PRE revision.</exception>
    private static ArchiveAssetType DetectCapturedType(Stream input, string extension)
    {
        if (extension == ".pkr")
        {
            return ArchiveAssetType.Pkr;
        }
        if (extension == ".sdat")
        {
            // The existing SDAT grammar below validates its complete captured extent and header.
            return ArchiveAssetType.Sdat;
        }
        if (extension == ".raw")
        {
            return ArchiveAssetType.J2meResource;
        }
        if (extension == ".dat")
        {
            return ArchiveAssetType.Zodiac;
        }
        if (extension == ".dz")
        {
            return ArchiveAssetType.Dtrz;
        }
        if (CompressedPreArchive.IsCompressedPre(input))
        {
            return ArchiveAssetType.CompressedPre;
        }
        if (extension == ".prx")
        {
            throw new InvalidDataException("The nested PRX is not a supported compressed PRE archive.");
        }
        return ArchiveAssetType.Pre;
    }

    /// <summary>Opens the exact parent occurrence without losing a failed encoded or decoded member-snapshot prerequisite.</summary>
    /// <param name="parent">The borrowed original parent retained by the caller.</param>
    /// <param name="entry">The exact original member whose cursor is requested.</param>
    /// <param name="cancellationToken">Cancels parent decoding and original-cursor admission.</param>
    /// <returns>The original owning member cursor, transferred to capture preparation by its caller.</returns>
    /// <remarks>No cleanup runs here. Failed parent preparation remains marked before the caller can normalize an error.</remarks>
    private static Stream OpenOriginal(IArchiveFileSystem parent, ArchiveEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            return parent.OpenRead(entry, cancellationToken);
        }
        catch (Exception failure)
        {
            var pending = AssetInputRetirement.GetRetirement(failure, "CapturedArchiveFileSystem.ParentInputRetirement",
                ParentRetirementStages, []);
            if (pending is not null)
            {
                failure.Data[StreamingMediaProcess.RetirementDataKey] = pending;
            }
            throw;
        }
    }

    /// <summary>Transfers the opened cursor only after the existing preparation holder accepts it.</summary>
    /// <param name="source">The just-opened cursor, owned here even if holder construction fails.</param>
    /// <param name="formatName">The selected existing archive grammar's preparation label.</param>
    /// <param name="retirementPrefix">PKR's preserved marker prefix, or the PRE-family or SDAT marker prefix.</param>
    /// <returns>The holder that will close the original cursor after complete capture.</returns>
    private static ArchiveSnapshotPreparation TakeNestedInput(Stream source, string formatName, string retirementPrefix)
    {
        try
        {
            return new ArchiveSnapshotPreparation(source, formatName);
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure,
                [new ExploreArchiveOwner(source)], retirementPrefix);
            throw;
        }
    }

    /// <summary>Completes synchronous admission without blocking retirement continuations on a caller context.</summary>
    /// <param name="preparation">The existing holder owning the original cursor and private capture.</param>
    /// <param name="cancellationToken">The admission token checked by each bounded copy.</param>
    private static void InitializeNestedInput(ArchiveSnapshotPreparation preparation, CancellationToken cancellationToken)
    {
        if (SynchronizationContext.Current is null && TaskScheduler.Current == TaskScheduler.Default)
        {
            preparation.Initialize(cancellationToken);
        }
        else
        {
            // Enter preparation even after cancellation so its existing owner remains responsible for cleanup.
            Task.Run(() => preparation.Initialize(cancellationToken), CancellationToken.None).GetAwaiter().GetResult();
        }
    }

    /// <summary>Reads the requested stored array through the existing type-specific entry decoder.</summary>
    /// <param name="entry">The original range descriptor, including its compression flag and stored size.</param>
    /// <returns>The same independently owned raw or decoded bytes as the former buffer backend.</returns>
    /// <exception cref="InvalidDataException">The original array limit, range or decoded-size validation fails.</exception>
    /// <exception cref="ObjectDisposedException">Filesystem retirement has begun.</exception>
    public override byte[] ReadEntry(ArchiveEntry entry)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var (source, position, storedSize) = ResolveStoredRange(entry);
            using var stored = new BorrowedReadOnlyRangeStream(source, position, storedSize);
            var bytes = new byte[storedSize];
            stored.ReadExactly(bytes);
            return ArchiveEntryDecoder.Decode(Type, entry, bytes);
        }
    }

    /// <summary>Prepares a requested raw, zlib, LZSS or DEFLATE member without entry-sized staging arrays.</summary>
    /// <param name="entry">The original range descriptor, without another name lookup.</param>
    /// <param name="cancellationToken">Cancels capture, exact decoded-length validation and final admission.</param>
    /// <returns>An independent read-only cursor whose disposal retires its own private member snapshot.</returns>
    /// <exception cref="InvalidDataException">The original size, range or compressed decoded-length check fails.</exception>
    /// <exception cref="OperationCanceledException">Opening is canceled with the original token.</exception>
    /// <exception cref="ObjectDisposedException">Filesystem retirement has begun.</exception>
    /// <remarks>The complete member is captured before return. Later reads use their own tokens and remain
    /// valid after this child retires. Temporary disk is O(member bytes); codec and copy working memory is bounded.</remarks>
    public override Stream OpenRead(ArchiveEntry entry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            var (source, position, storedSize) = ResolveStoredRange(entry);
            using var stored = new BorrowedReadOnlyRangeStream(source, position, storedSize);
            if (entry.IsCompressed && Type == ArchiveAssetType.CompressedPre)
            {
                return PreEntrySnapshot.Open(stored, storedSize, entry.Size, cancellationToken);
            }
            if (entry.IsCompressed && Type == ArchiveAssetType.Dtrz)
            {
                return DeflateEntrySnapshot.Open(stored, entry.Size, cancellationToken);
            }
            return entry.IsCompressed && Type == ArchiveAssetType.Pkr
                ? PkrEntrySnapshot.Open(stored, entry.Size, cancellationToken)
                : SnapshotArchiveEntryStream.CaptureRaw(stored, storedSize, cancellationToken);
        }
    }

    /// <summary>Preserves the former buffer backend's integer and complete stored-range admission.</summary>
    /// <param name="entry">The requested descriptor using the existing format's stored-size interpretation.</param>
    /// <returns>The exact borrowed primary or companion, resolved position and checked stored extent.</returns>
    /// <exception cref="InvalidDataException">The decoded size exceeds the array limit or the stored range is invalid.</exception>
    /// <exception cref="OverflowException">The existing stored-size integer conversion overflows.</exception>
    private (Stream Source, long Position, int StoredSize) ResolveStoredRange(ArchiveEntry entry)
    {
        if (entry.Size > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{DisplayPath}::{entry.FullName}: entry size {entry.Size} exceeds the 2 GB per-entry limit.");
        }
        var storedSize = checked((int)ArchiveEntryDecoder.GetStoredSize(Type, entry));
        var source = _primary;
        var position = entry.Offset;
        if (Type == ArchiveAssetType.Pak)
        {
            if (entry.InCompanion)
            {
                if (_companion is null)
                {
                    throw new InvalidDataException(
                        $"{DisplayPath}::{entry.FullName}: companion-resident entry but no data file found.");
                }
                source = _companion;
            }
            else if (!IsRangeWithin(position, storedSize, source.Length) && _companion is not null)
            {
                position -= source.Length;
                source = _companion;
            }
        }
        var sourceLength = source.Length;
        if (!IsRangeWithin(position, storedSize, sourceLength))
        {
            throw new InvalidDataException(
                $"{DisplayPath}::{entry.FullName}: data range starting at {position} with length {storedSize} " +
                $"is outside the container (length {sourceLength}).");
        }
        return (source, position, storedSize);
    }

    /// <summary>Closes read admission and retries the same captured-input owner after earlier cleanup failure.</summary>
    /// <param name="disposing">True when the existing public disposal gate requests managed resource cleanup.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_gate)
            {
                _disposed = true;
                AssetInputRetirement.RetireOwner(_inputOwner);
            }
        }
        base.Dispose(disposing);
    }
}
