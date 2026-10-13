using System.Buffers.Binary;
using System.Text;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     Reads the uncompressed outer THSL.dat container shipped with Zodiac THPS4.
///     Payload formats, including LVC compression and KVAG audio, are left intact.
/// </summary>
public static class ZodiacArchive
{
    private const int EntrySize = 76;
    private const int MaxEntries = 4096;
    private const string InstallationPrefix = "\\PALM\\PROGRAMS\\TonyHawk-THSL\\";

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
        try
        {
            _ = ReadEntries(data, data.Length);
            return true;
        }
        catch (InvalidDataException)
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
        return ReadEntries(data, data.Length);
    }

    /// <summary>Lists the complete existing Zodiac container through an independent cursor without owning its input.</summary>
    /// <param name="stream">Readable, seekable source retained and exclusively accessed by the caller until return.</param>
    /// <returns>The original ordered relative paths, absolute payload offsets and declared sizes.</returns>
    /// <remarks>Reads begin at source offset zero and preserve the caller's position and lifetime, including on failure.
    /// Payloads remain opaque and the original long-sized source range validation is retained.</remarks>
    internal static List<ArchiveEntry> GetFileList(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var input = new BorrowedReadOnlyRangeStream(stream, 0, stream.Length);
        return ReadEntries(input);
    }

    public static void ExtractFiles(string path, string outputDir,
        Action<int, int>? callback = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(path);
        var entries = ReadEntries(stream);
        var extractionRoot = ArchiveExtractionPath.GetContainedPath(
            Path.GetFullPath(outputDir), ArchiveNaming.GetExtractionStem(path), "Zodiac extraction directory");
        var exportPaths = new string[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            exportPaths[i] =
                ArchiveExtractionPath.GetContainedPath(extractionRoot, entries[i].FullName, "Zodiac entry");
        }

        var buffer = new byte[81920];
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = entries[i];
            stream.Position = entry.Offset;
            Directory.CreateDirectory(Path.GetDirectoryName(exportPaths[i])!);
            using (var output = File.Create(exportPaths[i]))
            {
                var remaining = entry.Size;
                while (remaining > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var length = (int)Math.Min(buffer.Length, remaining);
                    stream.ReadExactly(buffer.AsSpan(0, length));
                    output.Write(buffer, 0, length);
                    remaining -= length;
                }
            }

            callback?.Invoke(i + 1, entries.Count);
        }
    }

    private static List<ArchiveEntry> ReadEntries(Stream stream)
    {
        if (stream.Length < 4)
        {
            throw Invalid("truncated count");
        }

        Span<byte> header = stackalloc byte[4];
        stream.ReadExactly(header);
        var count = ReadCount(header, stream.Length);
        var table = new byte[4 + count * EntrySize];
        header.CopyTo(table);
        stream.ReadExactly(table.AsSpan(4));
        return ReadEntries(table, stream.Length);
    }

    private static List<ArchiveEntry> ReadEntries(ReadOnlySpan<byte> data, long fileLength)
    {
        var count = ReadCount(data, fileLength);
        var tableLength = 4 + count * EntrySize;
        if (data.Length < tableLength)
        {
            throw Invalid("truncated directory");
        }

        var entries = new List<ArchiveEntry>(count);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long nextOffset = tableLength;
        for (var i = 0; i < count; i++)
        {
            var row = data.Slice(4 + i * EntrySize, EntrySize);
            var pathBytes = row[..64];
            var terminator = pathBytes.IndexOf((byte)0);
            if (terminator < 0)
            {
                throw Invalid($"entry {i} has no path terminator");
            }

            for (var j = 0; j < pathBytes.Length; j++)
            {
                if (j < terminator ? pathBytes[j] is < 32 or > 126 : pathBytes[j] != 0)
                {
                    throw Invalid($"entry {i} has invalid path bytes or padding");
                }
            }

            var path = Encoding.ASCII.GetString(pathBytes[..terminator]);
            if (!path.StartsWith(InstallationPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw Invalid($"entry {i} has an unknown installation prefix");
            }

            var name = path[InstallationPrefix.Length..].Replace('\\', '/');
            if (name.Length == 0 || name.Split('/').Any(component =>
                    component is "" or "." or ".." || component.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0))
            {
                throw Invalid($"entry {i} has an unsafe relative path");
            }

            if (!names.Add(name))
            {
                throw Invalid($"entry {i} repeats a filename");
            }

            // The word at +64 is a path-associated value, not a payload CRC.
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(row[68..]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(row[72..]);
            if (offset != nextOffset || size > fileLength - nextOffset)
            {
                throw Invalid($"entry {i} has an invalid or noncontiguous payload range");
            }

            var separator = name.LastIndexOf('/');
            entries.Add(new ArchiveEntry
            {
                Name = name[(separator + 1)..],
                Directory = separator >= 0 ? name[..separator] : "",
                Offset = offset,
                Size = size
            });
            nextOffset += size;
        }

        if (nextOffset != fileLength)
        {
            throw Invalid("payload ranges do not end at EOF");
        }

        return entries;
    }

    private static int ReadCount(ReadOnlySpan<byte> data, long fileLength)
    {
        if (data.Length < 4)
        {
            throw Invalid("truncated count");
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (count is 0 or > MaxEntries || 4L + count * EntrySize > fileLength)
        {
            throw Invalid("invalid directory count or truncated directory");
        }

        return (int)count;
    }

    private static InvalidDataException Invalid(string reason)
    {
        return new InvalidDataException($"Invalid Zodiac archive: {reason}");
    }
}
