using System.IO.Compression;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>Central-directory JAR backend; serialized entry reads keep ZipArchive thread-safe.</summary>
internal sealed class JarArchiveFileSystem : ArchiveFileSystemBase
{
    private readonly ZipArchive _archive;
    private readonly MediaInputOwner? _inputOwner;
    private readonly Lock _gate = new();
    private bool _disposed;

    private JarArchiveFileSystem(ZipArchive archive, string displayPath, string containerPath,
        int depth, IArchiveFileSystem? parent, List<ArchiveEntry> entries, MediaInputOwner? inputOwner = null)
        : base(displayPath, containerPath, ArchiveAssetType.Jar, depth, entries, parent)
    {
        _archive = archive;
        _inputOwner = inputOwner;
    }

    internal static JarArchiveFileSystem Open(string path)
    {
        return Open(File.OpenRead(path), path, path, 0, null);
    }

    internal static JarArchiveFileSystem Open(byte[] data, string displayPath, string containerPath,
        int depth, IArchiveFileSystem? parent)
    {
        return Open(new MemoryStream(data, false), displayPath, containerPath, depth, parent);
    }

    private static JarArchiveFileSystem Open(Stream stream, string displayPath, string containerPath,
        int depth, IArchiveFileSystem? parent)
    {
        ZipArchive? archive = null;
        try
        {
            archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var entries = JarArchive.GetFileList(archive);
            return new JarArchiveFileSystem(archive, displayPath, containerPath, depth, parent, entries);
        }
        catch
        {
            if (archive == null)
            {
                stream.Dispose();
            }
            else
            {
                archive.Dispose();
            }

            throw;
        }
    }

    /// <summary>Captures a nested JAR through its original entry cursor before admitting the central directory.</summary>
    /// <param name="parent">The borrowed parent filesystem, retained by the caller throughout preparation.</param>
    /// <param name="entry">The exact original nested package occurrence, without a name lookup.</param>
    /// <param name="cancellationToken">Cancels capture and admission only; the child keeps independent snapshot ownership.</param>
    /// <returns>A child owning its ZIP reader and independent snapshot, never the parent filesystem.</returns>
    /// <exception cref="IOException">Complete input capture, ZIP admission or original-cursor retirement fails.</exception>
    /// <exception cref="ArgumentException">The cursor cannot provide the existing readable, seekable package.</exception>
    /// <exception cref="OperationCanceledException">Bounded input capture or admission was canceled.</exception>
    /// <remarks>The original synchronous, int-sized full-input admission remains before JAR validation. Shared
    /// bounds the copy buffer and owns temporary storage; successful capture retires the original entry cursor
    /// before publication. Failed cleanup remains reachable through existing ordered retirement markers.</remarks>
    internal static JarArchiveFileSystem OpenNested(IArchiveFileSystem parent, ArchiveEntry entry,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var owner = new MediaInputOwner();
        try
        {
            if (parent is FileArchiveFileSystem or BufferArchiveFileSystem && entry.Size > int.MaxValue)
            {
                throw new InvalidDataException(
                    $"{parent.DisplayPath}::{entry.FullName}: entry size {entry.Size} exceeds the 2 GB per-entry limit.");
            }
            var source = parent.OpenRead(entry, cancellationToken);
#pragma warning disable S1854 // The catch must own source if ArchiveSnapshotPreparation construction throws before the next assignment.
            owner = new MediaInputOwner(new ExploreArchiveOwner(source));
#pragma warning restore S1854
            var preparation = new ArchiveSnapshotPreparation(source, "JAR");
            owner = new MediaInputOwner(preparation);
            RunWithoutCapturedContext(() => preparation.Initialize(cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
            var archive = new ZipArchive(preparation.Stream, ZipArchiveMode.Read, leaveOpen: true);
            owner = new MediaInputOwner(new ExploreArchiveOwner(archive), owner);
            var entries = JarArchive.GetFileList(archive);
            cancellationToken.ThrowIfCancellationRequested();
            return new JarArchiveFileSystem(archive, $"{parent.DisplayPath}::{entry.FullName}",
                parent.ContainerPath, parent.NestingDepth + 1, parent, entries, owner);
        }
        catch (Exception failure)
        {
            RetireFailedNestedInput(failure, owner);
            throw;
        }
    }

    /// <summary>Retires failed admission resources after marked prerequisites without replacing the original error.</summary>
    /// <param name="failure">The original opening, capture or central-directory error.</param>
    /// <param name="owner">The captured cursor, preparation or ZIP reader in dependency order.</param>
    private static void RetireFailedNestedInput(Exception failure, MediaInputOwner owner)
    {
        var pending = AssetInputRetirement.GetRetirement(failure, "JarArchiveFileSystem.NestedInputRetirement",
            [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]], []);
        if (pending is not null)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = new MediaInputOwner(pending, owner);
            return;
        }
        try
        {
            RunWithoutCapturedContext(() => RetireOwnerAsync(owner).GetAwaiter().GetResult());
        }
        catch (Exception cleanup)
        {
            failure.Data["JarArchiveFileSystem.NestedCleanupFailure"] = cleanup;
            failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        }
    }

    /// <summary>Consumes exactly one asynchronous retirement attempt for the synchronous archive API.</summary>
    /// <param name="owner">The existing ordered input owner.</param>
    /// <returns>Completion of the attempt, including any retryable failure.</returns>
    private static async Task RetireOwnerAsync(MediaInputOwner owner)
        => await owner.DisposeAsync().ConfigureAwait(false);

    /// <summary>Keeps synchronous ownership waits from capturing a caller's nonpumping context or custom scheduler.</summary>
    /// <param name="operation">The existing initialization or retirement boundary, awaited before returning.</param>
    /// <remarks>Ordinary worker calls stay on their original thread. Context-bound callers use the default
    /// scheduler so Shared's asynchronous retirement can finish while this synchronous API is blocked.</remarks>
    private static void RunWithoutCapturedContext(Action operation)
    {
        if (SynchronizationContext.Current is null && TaskScheduler.Current == TaskScheduler.Default)
        {
            operation();
            return;
        }
        Task.Run(operation).GetAwaiter().GetResult();
    }

    internal IArchiveFileSystem OpenJamdat(ArchiveEntry entry, CancellationToken token)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return NestedJamdatArchive.Open(this, _archive, entry, token);
        }
    }

    public override byte[] ReadEntry(ArchiveEntry entry)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!Entries.Contains(entry))
            {
                throw new InvalidDataException("JAR entry belongs to a different archive.");
            }

            return JarArchive.ReadEntry(_archive, entry);
        }
    }

    /// <summary>Validates and captures a selected member through the existing serialized archive owner.</summary>
    /// <param name="entry">The original member occurrence belonging to this filesystem.</param>
    /// <param name="cancellationToken">Cancels bounded member delivery and final snapshot admission.</param>
    /// <returns>An independent read-only cursor whose disposal deletes only its private captured file.</returns>
    /// <exception cref="ObjectDisposedException">The archive has been disposed.</exception>
    /// <exception cref="InvalidDataException">Membership, central-directory identity, extent or CRC validation fails.</exception>
    /// <exception cref="OperationCanceledException">The caller's token is canceled.</exception>
    /// <exception cref="IOException">Archive reads or private snapshot I/O fails.</exception>
    /// <remarks>ZipArchive access remains under the original gate. The source owner and lease stay caller-owned;
    /// after admission, the captured cursor survives archive retirement and uses separate tokens for later reads.
    /// Opening still reads and validates the complete member, with bounded managed staging and O(member bytes)
    /// temporary disk. Public array reads and nested non-JAR package buffering remain explicit.</remarks>
    public override Stream OpenRead(ArchiveEntry entry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!Entries.Contains(entry))
            {
                throw new InvalidDataException("JAR entry belongs to a different archive.");
            }

            return SnapshotArchiveEntryStream.Capture(
                () => JarArchive.CaptureEntry(_archive, entry, cancellationToken), cancellationToken);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_gate)
            {
                _disposed = true;
                if (_inputOwner is null)
                {
                    _archive.Dispose();
                }
                else
                {
                    RunWithoutCapturedContext(() => RetireOwnerAsync(_inputOwner).GetAwaiter().GetResult());
                }
            }
        }

        base.Dispose(disposing);
    }
}
