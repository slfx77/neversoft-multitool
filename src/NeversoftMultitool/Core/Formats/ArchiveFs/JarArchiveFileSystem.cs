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
