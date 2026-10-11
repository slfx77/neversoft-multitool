using System.IO.Compression;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>Central-directory JAR backend; serialized entry reads keep ZipArchive thread-safe.</summary>
internal sealed class JarArchiveFileSystem : ArchiveFileSystemBase
{
    private readonly ZipArchive _archive;
    private readonly Lock _gate = new();
    private bool _disposed;

    private JarArchiveFileSystem(ZipArchive archive, string displayPath, string containerPath,
        int depth, IArchiveFileSystem? parent, List<ArchiveEntry> entries)
        : base(displayPath, containerPath, ArchiveAssetType.Jar, depth, entries, parent)
    {
        _archive = archive;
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
    /// temporary disk. Public array reads, extraction and nested package buffering remain explicit.</remarks>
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
                _archive.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
