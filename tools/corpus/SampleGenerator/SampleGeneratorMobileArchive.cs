using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace SampleGenerator;

/// <summary>
/// Inspects mobile packages without executing their contents and extracts validated archives.
/// </summary>
internal static class SampleGeneratorMobileArchive
{
    private const long MaximumExpandedBytes = 512L * 1024 * 1024;
    private const int MaximumEntries = 100_000;
    private const int MaximumManifestBytes = 1024 * 1024;
    private static readonly uint[] CrcTable = CreateCrcTable();

    internal static SortedDictionary<string, string> ReadManifest(ZipArchive archive)
    {
        var result = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var manifests = archive.Entries.Where(entry =>
            entry.FullName.Replace('\\', '/').Equals("META-INF/MANIFEST.MF", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (manifests.Length == 0)
            return result;
        if (manifests.Length != 1)
            throw new InvalidDataException("The archive contains multiple main manifests.");

        var manifest = manifests[0];
        if (manifest.Length > MaximumManifestBytes)
            throw new InvalidDataException("The main manifest exceeds the 1 MiB limit.");

        using var bytes = new MemoryStream();
        long expanded = 0;
        ReadVerifiedEntry(manifest, new byte[81920], ref expanded, output: bytes,
            maximumExpandedBytes: MaximumManifestBytes);
        bytes.Position = 0;
        using var reader = new StreamReader(bytes, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var pending = new StringBuilder();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0)
                break; // Named entry sections are not MIDlet application metadata.
            if (line.StartsWith(' '))
            {
                if (pending.Length != 0)
                    pending.Append(line.AsSpan(1));
                continue;
            }

            StoreManifestAttribute(result, pending.ToString());
            pending.Clear().Append(line);
        }

        StoreManifestAttribute(result, pending.ToString());
        return result;
    }

    internal static void Extract(string archivePath, string outputDir)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var plan = ValidateEntries(archive);
        var outputRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDir));
        SampleGeneratorPathSafety.RejectReparseTraversal(outputRoot, outputRoot);
        if (File.Exists(outputRoot))
            throw new InvalidDataException($"The extraction directory is an existing file: {outputRoot}");

        // Resolve every path and reject collisions before creating even the output directory.
        var destinations = new List<(EntryPlan Entry, string Destination)>(plan.Count);
        foreach (var entry in plan)
        {
            var destination = SampleGeneratorPathSafety.ResolveDestinationPath(outputRoot, entry.RelativePath);
            if (File.Exists(destination) || (!entry.IsDirectory && Directory.Exists(destination)))
                throw new InvalidDataException($"An archive destination already exists: {entry.RelativePath}");
            var parent = Path.GetDirectoryName(destination);
            while (parent != null && SampleGeneratorPathSafety.IsStrictDescendant(parent, outputRoot))
            {
                if (File.Exists(parent))
                    throw new InvalidDataException($"An archive parent directory is an existing file: {entry.RelativePath}");
                parent = Path.GetDirectoryName(parent);
            }

            destinations.Add((entry, destination));
        }

        var buffer = new byte[81920];
        long expanded = 0;
        foreach (var entry in plan)
            ReadVerifiedEntry(entry.Entry, buffer, ref expanded);

        // All members, including excluded metadata, have passed decompression and CRC validation.
        Directory.CreateDirectory(outputRoot);
        expanded = 0;
        foreach (var (entry, destination) in destinations)
        {
            SampleGeneratorPathSafety.ResolveDestinationPath(outputRoot, entry.RelativePath);
            if (entry.IsDirectory)
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            ReadVerifiedEntry(entry.Entry, buffer, ref expanded, output: output);
        }
    }

    /// <summary>
    /// Hashes exact member names and decompressed game bytes. ZIP ordering, compression,
    /// explicit directories, and META-INF metadata do not affect this comparison hash.
    /// Every archive entry still receives bounds and CRC validation.
    /// </summary>
    internal static string PayloadHash(ZipArchive archive)
    {
        var plan = ValidateEntries(archive);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("SampleGenerator mobile payload v1\0"u8);
        var buffer = new byte[81920];
        Span<byte> length = stackalloc byte[8];
        long expanded = 0;
        foreach (var entry in plan.OrderBy(entry => entry.Entry.FullName, StringComparer.Ordinal))
        {
            var include = !entry.IsDirectory &&
                          !entry.RelativePath.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase) &&
                          !entry.RelativePath.Equals("META-INF", StringComparison.OrdinalIgnoreCase);
            if (include)
            {
                var name = Encoding.UTF8.GetBytes(entry.Entry.FullName);
                BinaryPrimitives.WriteInt64LittleEndian(length, name.Length);
                hash.AppendData(length);
                hash.AppendData(name);
                BinaryPrimitives.WriteInt64LittleEndian(length, entry.Entry.Length);
                hash.AppendData(length);
            }

            ReadVerifiedEntry(entry.Entry, buffer, ref expanded, hash: include ? hash : null);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static List<EntryPlan> ValidateEntries(ZipArchive archive)
    {
        if (archive.Entries.Count > MaximumEntries)
            throw new InvalidDataException($"The archive exceeds the {MaximumEntries:N0} entry limit.");

        var entries = new List<EntryPlan>(archive.Entries.Count);
        var paths = new Dictionary<string, EntryPlan>(StringComparer.OrdinalIgnoreCase);
        long expanded = 0;
        foreach (var entry in archive.Entries)
        {
            if (entry.Length < 0 || entry.Length > MaximumExpandedBytes - expanded)
                throw new InvalidDataException("The archive exceeds the 512 MiB expansion limit.");
            expanded += entry.Length;

            var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if ((unixType != 0 && unixType != 0x8000 && unixType != 0x4000) ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Special archive entries are unsupported: {entry.FullName}");

            var relativePath = entry.FullName.Replace('\\', '/');
            var isDirectory = relativePath.EndsWith('/') || unixType == 0x4000 ||
                              (entry.ExternalAttributes & (int)FileAttributes.Directory) != 0;
            if (relativePath.EndsWith('/'))
                relativePath = relativePath[..^1];
            foreach (var segment in relativePath.Split('/'))
                ValidateSegment(segment, entry.FullName);
            if (isDirectory && entry.Length != 0)
                throw new InvalidDataException($"An archive directory contains data: {entry.FullName}");

            var planned = new EntryPlan(entry, relativePath, isDirectory);
            if (!paths.TryAdd(relativePath, planned))
                throw new InvalidDataException($"Duplicate archive destination: {entry.FullName}");
            entries.Add(planned);
        }

        foreach (var entry in entries)
        {
            var slash = entry.RelativePath.IndexOf('/');
            while (slash >= 0)
            {
                var parent = entry.RelativePath[..slash];
                if (paths.TryGetValue(parent, out var ancestor) && !ancestor.IsDirectory)
                    throw new InvalidDataException($"An archive file is also used as a directory: {parent}");
                slash = entry.RelativePath.IndexOf('/', slash + 1);
            }
        }

        return entries;
    }

    private static void ValidateSegment(string segment, string archivePath)
    {
        if (segment.Length is 0 or > 255 || segment is "." or ".." || segment.EndsWith(' ') || segment.EndsWith('.') ||
            segment.Any(c => char.IsControl(c) || "<>:\"|?*".Contains(c)))
            throw new InvalidDataException($"Invalid archive path: {archivePath}");

        var stem = segment.Split('.')[0].TrimEnd(' ');
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase) ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                                  stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
             "123456789¹²³".Contains(stem[3])))
            throw new InvalidDataException($"Reserved Windows name in archive path: {archivePath}");
    }

    private static void StoreManifestAttribute(IDictionary<string, string> result, string? attribute)
    {
        if (attribute == null)
            return;
        var colon = attribute.IndexOf(':');
        if (colon <= 0)
            return;
        var value = attribute[(colon + 1)..];
        if (value.StartsWith(' '))
            value = value[1..];
        result[attribute[..colon]] = value;
    }

    private static void ReadVerifiedEntry(ZipArchiveEntry entry, byte[] buffer, ref long expanded,
        Stream? output = null, IncrementalHash? hash = null, long maximumExpandedBytes = MaximumExpandedBytes)
    {
        using var input = entry.Open();
        long readTotal = 0;
        var crc = uint.MaxValue;
        int read;
        while ((read = input.Read(buffer)) != 0)
        {
            if (read > entry.Length - readTotal || read > maximumExpandedBytes - expanded)
                throw new InvalidDataException($"Archive expansion limit or declared size exceeded: {entry.FullName}");
            readTotal += read;
            expanded += read;
            for (var index = 0; index < read; index++)
                crc = CrcTable[(crc ^ buffer[index]) & 0xFF] ^ (crc >> 8);
            output?.Write(buffer, 0, read);
            hash?.AppendData(buffer, 0, read);
        }

        if (readTotal != entry.Length)
            throw new InvalidDataException($"Archive entry has an incorrect decompressed size: {entry.FullName}");
        if (~crc != entry.Crc32)
            throw new InvalidDataException($"Archive entry failed CRC32 validation: {entry.FullName}");
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            var value = index;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xEDB88320U ^ (value >> 1) : value >> 1;
            table[index] = value;
        }

        return table;
    }

    private sealed record EntryPlan(ZipArchiveEntry Entry, string RelativePath, bool IsDirectory);
}
