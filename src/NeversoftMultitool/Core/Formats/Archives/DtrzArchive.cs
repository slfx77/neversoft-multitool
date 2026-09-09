using System.IO.Compression;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     Reads the DTRZ method-8 variant in N-Gage THPS. Each member has a fixed
///     gzip header and raw DEFLATE data, with no gzip CRC/size trailer.
/// </summary>
public static class DtrzArchive
{
    private const int MaxStringBytes = 4096;
    private const long MaxMemberBytes = 256L * 1024 * 1024;
    private const long MaxTotalBytes = 1024L * 1024 * 1024;
    private static ReadOnlySpan<byte> MemberHeader => [0x1f, 0x8b, 8, 0, 0, 0, 0, 0, 0, 0x0b];

    public static bool IsArchive(string path)
    {
        try
        {
            _ = GetFileList(path);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                       or ArgumentException)
        {
            return false;
        }
    }

    public static bool IsArchive(ReadOnlySpan<byte> data)
    {
        if (data.Length < 9 || !data[..4].SequenceEqual("DTRZ"u8))
        {
            return false;
        }

        try
        {
            _ = GetFileList(data.ToArray());
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return false;
        }
    }

    public static List<ArchiveEntry> GetFileList(string path)
    {
        using var stream = File.OpenRead(path);
        return ReadEntries(stream);
    }

    public static List<ArchiveEntry> GetFileList(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var stream = new MemoryStream(data, false);
        return ReadEntries(stream);
    }

    public static void ExtractFiles(string path, string outputDir,
        Action<int, int>? callback = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(path);
        var entries = ReadEntries(stream);
        var extractionRoot = ArchiveExtractionPath.GetContainedPath(
            Path.GetFullPath(outputDir), ArchiveNaming.GetExtractionStem(path), "DTRZ extraction directory");
        var exportPaths = new string[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            exportPaths[i] = ArchiveExtractionPath.GetContainedPath(extractionRoot, entries[i].FullName, "DTRZ entry");
        }

        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = entries[i];
            stream.Position = entry.Offset;
            var compressed = new byte[checked((int)entry.CompressedSize)];
            stream.ReadExactly(compressed);
            using var input = new MemoryStream(compressed, false);
            using var decoder = new DeflateStream(input, CompressionMode.Decompress);
            // Validate the entire member before creating its output file.
            var data = new byte[checked((int)entry.Size)];
            var position = 0;
            while (position < data.Length)
            {
                token.ThrowIfCancellationRequested();
                var read = decoder.Read(data, position, Math.Min(81920, data.Length - position));
                if (read == 0)
                {
                    throw Invalid($"entry '{entry.Name}' decoded shorter than declared");
                }

                position += read;
            }

            if (decoder.ReadByte() != -1)
            {
                throw Invalid($"entry '{entry.Name}' decoded longer than declared");
            }

            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(exportPaths[i])!);
            File.WriteAllBytes(exportPaths[i], data);
            callback?.Invoke(i + 1, entries.Count);
        }
    }

    private static List<ArchiveEntry> ReadEntries(Stream stream)
    {
        try
        {
            using var reader = new BinaryReader(stream, Encoding.ASCII, true);
            if (stream.Length < 9 || reader.ReadUInt32() != 0x5a525444)
            {
                throw Invalid("missing DTRZ header");
            }

            var fileCount = reader.ReadUInt16();
            var folderCount = reader.ReadUInt16();
            if (fileCount == 0 || folderCount == 0 || reader.ReadByte() != 0 ||
                13L + fileCount * 23L + (folderCount - 1) > stream.Length)
            {
                throw Invalid("invalid counts or root folder marker");
            }

            var names = new string[fileCount];
            for (var i = 0; i < fileCount; i++)
            {
                names[i] = ReadPath(reader);
            }

            var folders = new string[folderCount];
            folders[0] = "";
            for (var i = 1; i < folderCount; i++)
            {
                folders[i] = ReadPath(reader);
            }

            if (stream.Position > 16 * 1024 * 1024 ||
                stream.Length - stream.Position < fileCount * 22L + 4)
            {
                throw Invalid("directory strings or tables exceed bounds");
            }

            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < fileCount; i++)
            {
                var folder = reader.ReadUInt16();
                var index = reader.ReadUInt16();
                var flags = reader.ReadUInt16();
                if (folder >= folderCount || index != i || flags != ushort.MaxValue)
                {
                    throw Invalid($"unsupported attributes at entry {i}");
                }

                names[i] = folder == 0 ? names[i] : folders[folder] + "/" + names[i];
                if (!seenNames.Add(names[i]))
                {
                    throw Invalid($"entry {i} repeats a filename");
                }
            }

            if (reader.ReadUInt16() != 1 || reader.ReadUInt16() != fileCount)
            {
                throw Invalid("unsupported location table header");
            }

            var dataStart = stream.Position + fileCount * 16L;
            var offsets = new long[fileCount + 1];
            offsets[^1] = stream.Length;
            var sizes = new uint[fileCount];
            long totalSize = 0;
            for (var i = 0; i < fileCount; i++)
            {
                offsets[i] = reader.ReadUInt32();
                sizes[i] = reader.ReadUInt32();
                var secondSize = reader.ReadUInt32();
                var method = reader.ReadUInt32();
                if (sizes[i] != secondSize || method != 8 || sizes[i] > MaxMemberBytes ||
                    (totalSize += sizes[i]) > MaxTotalBytes)
                {
                    throw Invalid($"unsupported size or compression at entry {i}");
                }
            }

            if (offsets[0] != dataStart)
            {
                throw Invalid("first payload does not follow the directory");
            }

            var entries = new List<ArchiveEntry>(fileCount);
            Span<byte> header = stackalloc byte[10];
            for (var i = 0; i < fileCount; i++)
            {
                var encodedSize = offsets[i + 1] - offsets[i];
                if (offsets[i] < dataStart || offsets[i + 1] > stream.Length ||
                    encodedSize <= MemberHeader.Length || encodedSize > MaxMemberBytes)
                {
                    throw Invalid($"entry {i} has an invalid payload range");
                }

                stream.Position = offsets[i];
                stream.ReadExactly(header);
                if (!header.SequenceEqual(MemberHeader))
                {
                    throw Invalid($"entry {i} has an unsupported member header");
                }

                var separator = names[i].LastIndexOf('/');
                entries.Add(new ArchiveEntry
                {
                    Name = names[i][(separator + 1)..],
                    Directory = separator >= 0 ? names[i][..separator] : "",
                    Offset = offsets[i] + MemberHeader.Length,
                    Size = sizes[i],
                    CompressedSize = encodedSize - MemberHeader.Length,
                    IsCompressed = true
                });
            }

            return entries;
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("Invalid DTRZ archive: truncated directory or member header", ex);
        }
    }

    private static string ReadPath(BinaryReader reader)
    {
        var bytes = new List<byte>();
        while (bytes.Count < MaxStringBytes)
        {
            if (reader.BaseStream.Position >= 16 * 1024 * 1024)
            {
                throw Invalid("directory strings exceed metadata bounds");
            }

            var value = reader.ReadByte();
            if (value == 0)
            {
                var path = Encoding.ASCII.GetString(bytes.ToArray()).Replace('\\', '/');
                if (path.Length == 0 || path.Split('/').Any(component => component is "" or "." or ".." ||
                                                                         component.IndexOfAny([
                                                                             ':', '*', '?', '"', '<', '>', '|'
                                                                         ]) >= 0))
                {
                    throw Invalid("unsafe directory path");
                }

                return path;
            }

            if (value is < 32 or > 126)
            {
                throw Invalid("non-ASCII directory path");
            }

            bytes.Add(value);
        }

        throw Invalid("unterminated or excessive directory path");
    }

    private static InvalidDataException Invalid(string reason)
    {
        return new InvalidDataException($"Invalid DTRZ archive: {reason}");
    }
}
