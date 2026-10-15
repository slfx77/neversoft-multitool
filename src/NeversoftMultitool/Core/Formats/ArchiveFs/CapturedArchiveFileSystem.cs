// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Nds;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>Reads nested PKR, PRE-family and SDAT archives from independent bounded captures instead of retained container arrays.</summary>
/// <remarks>The caller retains its source lease and drains reads before filesystem disposal. Member preparation
/// is serialized; admitted member cursors own separate snapshots and survive this filesystem's retirement.
/// The original grammars, eager complete-input admission and requested-entry array API remain unchanged.</remarks>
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
    private readonly ArchiveSnapshotPreparation _preparation;
    private readonly MediaInputOwner _inputOwner;
    private bool _disposed;

    /// <summary>Adopts a completely captured archive after the original member cursor has retired.</summary>
    /// <param name="parent">The borrowed original archive, never owned by this child.</param>
    /// <param name="entry">The exact selected occurrence, used only for original display identity.</param>
    /// <param name="type">The original PKR, plain/compressed PRE or SDAT entry interpretation.</param>
    /// <param name="entries">The unchanged ordered catalog.</param>
    /// <param name="preparation">The initialized holder of the private captured input.</param>
    /// <param name="inputOwner">The existing owner retaining that holder through retryable retirement.</param>
    private CapturedArchiveFileSystem(IArchiveFileSystem parent, ArchiveEntry entry, ArchiveAssetType type, List<ArchiveEntry> entries,
        ArchiveSnapshotPreparation preparation, MediaInputOwner inputOwner)
        : base($"{parent.DisplayPath}::{entry.FullName}", parent.ContainerPath, type,
            parent.NestingDepth + 1, entries, parent)
    {
        _preparation = preparation;
        _inputOwner = inputOwner;
    }

    /// <summary>Captures the exact nested PKR, PRE-family or SDAT occurrence before applying its existing detector and metadata parser.</summary>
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
            _ => "CapturedArchiveFileSystem.NestedPreInput"
        };
        var source = OpenOriginal(parent, entry, cancellationToken);
        var formatName = extension switch
        {
            ".pkr" => "PKR",
            ".sdat" => "SDAT",
            _ => "PRE"
        };
        var preparation = TakeNestedInput(source, formatName, retirementPrefix);
        var owner = new MediaInputOwner(preparation);
        try
        {
            InitializeNestedInput(preparation, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var input = preparation.Stream;
            var type = DetectCapturedType(input, extension);
            var entries = type switch
            {
                ArchiveAssetType.Pkr => PkrArchive.GetFileList(input),
                ArchiveAssetType.CompressedPre => CompressedPreArchive.GetFileList(input),
                ArchiveAssetType.Sdat => SdatArchive.GetFileList(preparation),
                _ => PreArchive.GetFileList(input)
            };
            if (entries.Count == 0)
            {
                throw new InvalidDataException($"The nested {formatName} contains no entries.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new CapturedArchiveFileSystem(parent, entry, type, entries, preparation, owner);
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [owner], retirementPrefix);
            throw;
        }
    }

    /// <summary>Preserves the SDAT dispatch, compressed PRE revision probe and rejection of non-PRE PRX content.</summary>
    /// <param name="input">The complete privately captured archive, borrowed and reset by each existing reader.</param>
    /// <param name="extension">The already admitted PKR, PRE-family or SDAT extension.</param>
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
    /// <param name="formatName">The existing PKR, PRE or SDAT preparation label.</param>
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
            var storedSize = ValidateStoredRange(entry);
            using var stored = new BorrowedReadOnlyRangeStream(_preparation.Stream, entry.Offset, storedSize);
            var bytes = new byte[storedSize];
            stored.ReadExactly(bytes);
            return ArchiveEntryDecoder.Decode(Type, entry, bytes);
        }
    }

    /// <summary>Prepares a requested raw, zlib or LZSS member without entry-sized staging arrays.</summary>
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
            var storedSize = ValidateStoredRange(entry);
            using var stored = new BorrowedReadOnlyRangeStream(_preparation.Stream, entry.Offset, storedSize);
            if (entry.IsCompressed && Type == ArchiveAssetType.CompressedPre)
            {
                return PreEntrySnapshot.Open(stored, storedSize, entry.Size, cancellationToken);
            }
            return entry.IsCompressed && Type == ArchiveAssetType.Pkr
                ? PkrEntrySnapshot.Open(stored, entry.Size, cancellationToken)
                : SnapshotArchiveEntryStream.CaptureRaw(stored, storedSize, cancellationToken);
        }
    }

    /// <summary>Preserves the former buffer backend's integer and complete stored-range admission.</summary>
    /// <param name="entry">The requested descriptor using the existing format's stored-size interpretation.</param>
    /// <returns>The checked integer-sized stored payload extent.</returns>
    /// <exception cref="InvalidDataException">The decoded size exceeds the array limit or the stored range is invalid.</exception>
    /// <exception cref="OverflowException">The existing stored-size integer conversion overflows.</exception>
    private int ValidateStoredRange(ArchiveEntry entry)
    {
        if (entry.Size > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{DisplayPath}::{entry.FullName}: entry size {entry.Size} exceeds the 2 GB per-entry limit.");
        }
        var storedSize = checked((int)ArchiveEntryDecoder.GetStoredSize(Type, entry));
        var sourceLength = _preparation.Stream.Length;
        if (!IsRangeWithin(entry.Offset, storedSize, sourceLength))
        {
            throw new InvalidDataException(
                $"{DisplayPath}::{entry.FullName}: data range starting at {entry.Offset} with length {storedSize} " +
                $"is outside the container (length {sourceLength}).");
        }
        return storedSize;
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
