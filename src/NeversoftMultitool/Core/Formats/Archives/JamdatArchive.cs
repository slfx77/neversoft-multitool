using System.Buffers.Binary;
using System.Globalization;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     THAW J2ME's numbered game.0, game.1, ... resource stream. Members are serialized
///     object graphs, retained verbatim with numeric names until their schema is decoded.
///     The table and offsets belong to the concatenated stream, not the first chunk.
///     Loader evidence: docs/formats/mobile-jamdat.md.
/// </summary>
public static class JamdatArchive
{
    // Both retained releases are below 256 KiB. Bound allocations before opening companions.
    private const int MaximumLength = 64 * 1024 * 1024;

    public static bool IsArchive(string path)
    {
        if (!IsFirstChunk(path))
        {
            return false;
        }

        try
        {
            _ = ReadData(path);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or
                                       UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public static bool IsArchive(ReadOnlySpan<byte> data)
    {
        try
        {
            _ = Parse(data);
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    public static List<ArchiveEntry> GetFileList(string path)
    {
        return Parse(ReadData(path));
    }

    public static List<ArchiveEntry> GetFileList(byte[] data)
    {
        return Parse(data);
    }

    /// <summary>Joins and validates every numeric companion before returning any data.</summary>
    public static byte[] ReadData(string path)
    {
        if (!IsFirstChunk(path))
        {
            throw new InvalidDataException("A JAMDAT bundle must be opened through game.0.");
        }

        var firstPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(firstPath)!;
        using var first = File.OpenRead(firstPath);
        if (first.Length < 9)
        {
            throw new InvalidDataException("JAMDAT first chunk is truncated.");
        }

        Span<byte> header = stackalloc byte[8];
        first.ReadExactly(header);
        var (chunkSize, totalLength) = ReadHeader(header);
        var chunkCount = (totalLength + chunkSize - 1) / chunkSize;
        var chunkPaths = new string?[chunkCount];
        // Enumerate rather than guessing paths so ambiguous aliases (game.01, GAME.1)
        // cannot silently replace a missing canonical numeric companion.
        foreach (var candidate in Directory.EnumerateFiles(directory))
        {
            var name = Path.GetFileName(candidate);
            if (!name.StartsWith("game.", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var suffix = name.AsSpan(5);
            if (suffix.IsEmpty || !ContainsOnlyDigits(suffix))
            {
                continue;
            }

            if (!int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                index >= chunkCount ||
                !suffix.SequenceEqual(index.ToString(CultureInfo.InvariantCulture).AsSpan()))
            {
                throw new InvalidDataException($"Unexpected JAMDAT companion '{name}'.");
            }

            if (chunkPaths[index] != null)
            {
                throw new InvalidDataException($"Duplicate JAMDAT companion index {index}.");
            }

            chunkPaths[index] = candidate;
        }

        for (var i = 0; i < chunkCount; i++)
        {
            var expected = Math.Min(chunkSize, totalLength - i * chunkSize);
            if (chunkPaths[i] == null || new FileInfo(chunkPaths[i]!).Length != expected)
            {
                throw new InvalidDataException($"Missing or incorrectly sized JAMDAT companion game.{i}.");
            }
        }

        var data = new byte[totalLength];
        for (var i = 0; i < chunkCount; i++)
        {
            using var stream = File.OpenRead(chunkPaths[i]!);
            var destination = data.AsSpan(i * chunkSize, Math.Min(chunkSize, totalLength - i * chunkSize));
            if (stream.Length != destination.Length)
            {
                throw new InvalidDataException("JAMDAT companion changed while reading.");
            }

            stream.ReadExactly(destination);
        }

        _ = Parse(data);
        return data;
    }

    public static byte[] ReadEntry(string path, ArchiveEntry entry)
    {
        var data = ReadData(path);
        if (!Parse(data).Any(candidate => candidate.Offset == entry.Offset &&
                                          candidate.Size == entry.Size && candidate.FullName == entry.FullName &&
                                          !entry.IsCompressed && entry.CompressedSize == candidate.CompressedSize))
        {
            throw new InvalidDataException("The entry does not belong to this JAMDAT bundle.");
        }

        return data.AsSpan((int)entry.Offset, (int)entry.Size).ToArray();
    }

    public static void ExtractFiles(string path, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var data = ReadData(path);
        var entries = Parse(data);
        var root = ArchiveExtractionPath.GetContainedPath(Path.GetFullPath(outputDir), "game", "JAMDAT bundle");
        var destinations = entries.Select(entry =>
            ArchiveExtractionPath.GetContainedPath(root, entry.FullName, "JAMDAT member")).ToArray();
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(root);
            using (var stream = File.Create(destinations[i]))
            {
                stream.Write(data.AsSpan((int)entries[i].Offset, (int)entries[i].Size));
            }

            onFileExtracted?.Invoke(i + 1, entries.Count);
        }
    }

    private static List<ArchiveEntry> Parse(ReadOnlySpan<byte> data)
    {
        var (_, totalLength) = ReadHeader(data);
        if (totalLength != data.Length)
        {
            throw new InvalidDataException("JAMDAT total length does not match the joined stream.");
        }

        var cursor = 8;
        var count = ReadCount(data, ref cursor);
        if (count <= 0 || count > (data.Length - cursor) / 4)
        {
            throw new InvalidDataException("Invalid JAMDAT member count.");
        }

        var tableEnd = cursor + 4 * count;
        var offsets = new int[count + 1];
        offsets[count] = totalLength;
        for (var i = 0; i < count; i++)
        {
            offsets[i] = BinaryPrimitives.ReadInt32BigEndian(data.Slice(cursor, 4));
            cursor += 4;
            if (offsets[i] < tableEnd || offsets[i] >= totalLength ||
                (i == 0 && offsets[i] != tableEnd) || (i > 0 && offsets[i] <= offsets[i - 1]))
            {
                throw new InvalidDataException("Invalid JAMDAT member offset table.");
            }
        }

        var entries = new List<ArchiveEntry>(count);
        for (var i = 0; i < count; i++)
        {
            entries.Add(new ArchiveEntry
            {
                Name = $"member_{i:D3}.bin",
                Offset = offsets[i],
                Size = offsets[i + 1] - offsets[i],
                CompressedSize = offsets[i + 1] - offsets[i]
            });
        }

        return entries;
    }

    private static (int ChunkSize, int TotalLength) ReadHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8)
        {
            throw new InvalidDataException("JAMDAT stream header is truncated.");
        }

        var chunkSize = BinaryPrimitives.ReadInt32BigEndian(data);
        var totalLength = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
        if (chunkSize is not (4096 or 16384) || totalLength < 14 || totalLength > MaximumLength)
        {
            throw new InvalidDataException("Unsupported JAMDAT chunk size or stream length.");
        }

        return (chunkSize, totalLength);
    }

    private static int ReadCount(ReadOnlySpan<byte> data, ref int cursor)
    {
        // i.a(c): signed short, seven payload bits per byte, continuation in bit 0.
        // It is NOT unsigned LEB128 and NOT a big-endian u16.
        var value = 0;
        for (var group = 0; group < 3; group++)
        {
            if (cursor >= data.Length)
            {
                throw new InvalidDataException("Truncated JAMDAT member count.");
            }

            var part = data[cursor++];
            value |= (part >> 1) << (7 * group);
            if ((part & 1) != 0)
            {
                continue;
            }

            if ((part & 0x80) != 0)
            {
                value |= -1 << (7 * (group + 1));
            }

            if (value <= 0 || value > short.MaxValue ||
                (group > 0 && value < 1 << (7 * group - 1)))
            {
                throw new InvalidDataException("Invalid or noncanonical JAMDAT member count.");
            }

            return value;
        }

        throw new InvalidDataException("JAMDAT member count exceeds its signed-short encoding.");
    }

    private static bool IsFirstChunk(string path)
    {
        return string.Equals(Path.GetFileName(path), "game.0", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsOnlyDigits(ReadOnlySpan<char> text)
    {
        foreach (var character in text)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }
}
