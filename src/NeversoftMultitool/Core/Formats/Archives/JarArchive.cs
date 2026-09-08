using System.IO.Compression;
using System.IO.Hashing;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     Java/J2ME packages read through their ZIP central directory, including data descriptors.
///     QTex's deliberately tolerant local-header reader remains separate. Entry offsets here
///     are central-directory ordinals, not byte ranges; reads must use this reader.
/// </summary>
public static class JarArchive
{
    private const int MaximumEntryBytes = 64 * 1024 * 1024;
    private const long MaximumExpandedBytes = 512L * 1024 * 1024;
    private const int MaximumEntries = 100_000;

    public static bool IsJar(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            return GetFileList(archive).Count > 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
                                       or NotSupportedException)
        {
            return false;
        }
    }

    public static bool IsJar(byte[] data)
    {
        try
        {
            using var stream = new MemoryStream(data, false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            return GetFileList(archive).Count > 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
                                       or NotSupportedException)
        {
            return false;
        }
    }

    public static List<ArchiveEntry> GetFileList(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        return GetFileList(archive);
    }

    internal static List<ArchiveEntry> GetFileList(ZipArchive archive)
    {
        if (archive.Entries.Count > MaximumEntries)
        {
            throw new InvalidDataException("JAR exceeds the 100,000 entry limit.");
        }

        var paths = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        List<ArchiveEntry> result = [];
        long expanded = 0;
        for (var index = 0; index < archive.Entries.Count; index++)
        {
            var entry = archive.Entries[index];
            if (entry.Length > MaximumEntryBytes || entry.Length > MaximumExpandedBytes - expanded)
            {
                throw new InvalidDataException("JAR exceeds the 64 MiB member or 512 MiB expansion limit.");
            }

            expanded += entry.Length;
            var path = entry.FullName.Replace('\\', '/');
            var directory = path.EndsWith('/');
            if (directory)
            {
                path = path[..^1];
            }

            ValidateName(path);
            var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixType is not (0 or 0x8000 or 0x4000) ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException($"JAR contains a special filesystem entry: {path}");
            }

            if (directory && entry.Length != 0)
            {
                throw new InvalidDataException($"JAR directory contains data: {path}");
            }

            if (!paths.TryAdd(path, directory))
            {
                throw new InvalidDataException($"Duplicate JAR destination: {path}");
            }

            if (directory)
            {
                continue;
            }

            var slash = path.LastIndexOf('/');
            result.Add(new ArchiveEntry
            {
                Name = path[(slash + 1)..],
                Directory = slash < 0 ? "" : path[..slash],
                Offset = index,
                Size = entry.Length,
                CompressedSize = entry.CompressedLength,
                Crc = entry.Crc32
            });
        }

        foreach (var path in paths.Keys)
        {
            for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
            {
                if (paths.TryGetValue(path[..slash], out var isDirectory) && !isDirectory)
                {
                    throw new InvalidDataException($"JAR file is also used as a directory: {path[..slash]}");
                }
            }
        }

        if (!paths.TryGetValue("META-INF/MANIFEST.MF", out var manifestDirectory) || manifestDirectory)
        {
            throw new InvalidDataException("JAR has no META-INF/MANIFEST.MF file.");
        }

        return result;
    }

    internal static byte[] ReadEntry(ZipArchive archive, ArchiveEntry entry, CancellationToken token = default)
    {
        if (entry.Offset < 0 || entry.Offset >= archive.Entries.Count)
        {
            throw new InvalidDataException("JAR member ordinal is outside the central directory.");
        }

        var member = archive.Entries[(int)entry.Offset];
        if (member.FullName.Replace('\\', '/') != entry.FullName || member.Length != entry.Size ||
            member.Crc32 != entry.Crc || member.Length > MaximumEntryBytes)
        {
            throw new InvalidDataException("JAR member does not match its central-directory entry.");
        }

        var bytes = new byte[(int)member.Length];
        using var input = member.Open();
        var offset = 0;
        while (offset < bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            var count = input.Read(bytes, offset, Math.Min(81920, bytes.Length - offset));
            if (count == 0)
            {
                throw new InvalidDataException($"Truncated JAR member: {entry.FullName}");
            }

            offset += count;
        }

        token.ThrowIfCancellationRequested();
        if (input.ReadByte() != -1 || Crc32.HashToUInt32(bytes) != member.Crc32)
        {
            throw new InvalidDataException($"JAR member failed length/CRC validation: {entry.FullName}");
        }

        return bytes;
    }

    public static void ExtractFiles(string path, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var archive = ZipFile.OpenRead(path);
        var entries = GetFileList(archive);
        var root = ArchiveExtractionPath.GetContainedPath(outputDir, ArchiveNaming.GetExtractionStem(path), "JAR");
        var destinations = entries.Select(entry =>
            ArchiveExtractionPath.GetContainedPath(root, entry.FullName, "JAR member")).ToArray();
        // Prove every member readable before creating a tree that the recursive unpacker
        // could mistake for a completed extraction on a later run.
        for (var index = 0; index < entries.Count; index++)
        {
            RejectReparseTraversal(destinations[index]);
            _ = ReadEntry(archive, entries[index], token);
        }

        for (var index = 0; index < entries.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            RejectReparseTraversal(destinations[index]);
            var bytes = ReadEntry(archive, entries[index], token);
            Directory.CreateDirectory(Path.GetDirectoryName(destinations[index])!);
            File.WriteAllBytes(destinations[index], bytes);
            onFileExtracted?.Invoke(index + 1, entries.Count);
        }
    }

    private static void ValidateName(string path)
    {
        foreach (var segment in path.Split('/'))
        {
            if (segment.Length is 0 or > 255 || segment is "." or ".." ||
                segment.EndsWith(' ') || segment.EndsWith('.') ||
                segment.Any(character => char.IsControl(character) || "<>:\"|?*".Contains(character)))
            {
                throw new InvalidDataException($"Unsafe JAR member path: {path}");
            }
        }

        _ = ArchiveExtractionPath.GetContainedPath(Path.GetTempPath(), path, "JAR member");
    }

    private static void RejectReparseTraversal(string path)
    {
        for (var current = new FileInfo(path) as FileSystemInfo;
             current != null;
             current = current is DirectoryInfo directory ? directory.Parent : new FileInfo(current.FullName).Directory)
        {
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    $"Refusing JAR extraction through a filesystem link: {current.FullName}");
            }
        }
    }
}
