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
        using var first = File.OpenRead(firstPath);
        var (chunkSize, totalLength) = ReadChunkHeader(first);
        var chunkPaths = GetChunkPaths(firstPath, chunkSize, totalLength, null);
        return JoinChunks(OpenChunks(chunkPaths), chunkSize, totalLength);
    }

    /// <summary>Joins the exact captured numeric chunk order through the unchanged JAMDAT parser.</summary>
    /// <param name="capturedChunks">Readable, seekable original streams beginning with game.0, all retained by the caller.</param>
    /// <returns>The original joined coordinate array after complete size and member-table validation.</returns>
    /// <remarks>Rewinds every borrowed cursor before copying; no stream is closed, discovered or reopened by path.</remarks>
    internal static byte[] ReadData(IReadOnlyList<Stream> capturedChunks)
    {
        ArgumentNullException.ThrowIfNull(capturedChunks);
        if (capturedChunks.Count == 0)
        {
            throw new InvalidDataException("JAMDAT first chunk is truncated.");
        }
        var (chunkSize, totalLength) = ReadChunkHeader(capturedChunks[0]);
        var chunkCount = (totalLength + chunkSize - 1) / chunkSize;
        if (capturedChunks.Count != chunkCount)
        {
            throw new InvalidDataException("JAMDAT captured chunk count does not match the stream header.");
        }
        for (var i = 0; i < chunkCount; i++)
        {
            var stream = capturedChunks[i];
            ValidateChunkStream(stream);
            var expected = Math.Min(chunkSize, totalLength - i * chunkSize);
            if (stream.Length != expected)
            {
                throw new InvalidDataException($"Missing or incorrectly sized JAMDAT companion game.{i}.");
            }
        }
        return JoinChunks(capturedChunks, chunkSize, totalLength);
    }

    /// <summary>Reads the existing stream header from one borrowed original cursor at position zero.</summary>
    /// <param name="first">The captured readable, seekable first chunk, left open after its header is read.</param>
    /// <returns>The existing bounded chunk size and total joined length.</returns>
    private static (int ChunkSize, int TotalLength) ReadChunkHeader(Stream first)
    {
        ValidateChunkStream(first);
        if (first.Length < 9)
        {
            throw new InvalidDataException("JAMDAT first chunk is truncated.");
        }
        first.Position = 0;
        Span<byte> header = stackalloc byte[8];
        first.ReadExactly(header);
        return ReadHeader(header);
    }

    /// <summary>Discovers the original numeric chunk selection using a captured first chunk's header and extent.</summary>
    /// <param name="originalFirst">The readable, seekable original game.0 cursor, borrowed and left open.</param>
    /// <param name="path">The original game.0 naming path used only for directory discovery.</param>
    /// <returns>Every required chunk path in numeric order, retaining the captured primary when its old name is absent.</returns>
    /// <remarks>Rewinds the first cursor before reading its existing header. Directory aliases and unexpected
    /// numeric chunks remain invalid. Companion lengths are checked on captured streams when joining, without
    /// consulting a replacement primary or companion FileInfo.</remarks>
    internal static IReadOnlyList<string> GetChunkPaths(Stream originalFirst, string path)
    {
        if (!IsFirstChunk(path))
        {
            throw new InvalidDataException("A JAMDAT bundle must be opened through game.0.");
        }
        var firstPath = Path.GetFullPath(path);
        var (chunkSize, totalLength) = ReadChunkHeader(originalFirst);
        return GetChunkPaths(firstPath, chunkSize, totalLength, originalFirst);
    }

    /// <summary>Preserves numeric discovery and the public path route's pre-opening size admission.</summary>
    /// <param name="firstPath">The normalized original naming path.</param>
    /// <param name="chunkSize">The already validated original chunk size.</param>
    /// <param name="totalLength">The already validated joined length.</param>
    /// <param name="capturedFirst">The original primary for captured discovery, or null for the public physical route.</param>
    /// <returns>The exact required numeric path order, without opening companions.</returns>
    private static string[] GetChunkPaths(string firstPath, int chunkSize, int totalLength, Stream? capturedFirst)
    {
        var directory = Path.GetDirectoryName(firstPath)!;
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

        if (capturedFirst is not null)
        {
            // The captured game.0 remains authoritative even after its naming entry moves.
            chunkPaths[0] ??= firstPath;
        }
        for (var i = 0; i < chunkCount; i++)
        {
            var expected = Math.Min(chunkSize, totalLength - i * chunkSize);
            if (chunkPaths[i] == null ||
                (capturedFirst is null && new FileInfo(chunkPaths[i]!).Length != expected) ||
                (capturedFirst is not null && i == 0 && capturedFirst.Length != expected))
            {
                throw new InvalidDataException($"Missing or incorrectly sized JAMDAT companion game.{i}.");
            }
        }
        return Array.ConvertAll(chunkPaths, static chunkPath => chunkPath!);
    }

    /// <summary>Opens and closes the public path route's chunks sequentially, preserving its original I/O order.</summary>
    /// <param name="chunkPaths">The complete validated numeric selection.</param>
    /// <returns>One borrowed stream at a time, valid until the iterator advances or closes.</returns>
    private static IEnumerable<Stream> OpenChunks(IReadOnlyList<string> chunkPaths)
    {
        foreach (var path in chunkPaths)
        {
            using var stream = File.OpenRead(path);
            yield return stream;
        }
    }

    /// <summary>Copies one exact numeric stream sequence and validates its original member grammar.</summary>
    /// <param name="chunks">Streams whose ownership remains with their sequence provider.</param>
    /// <param name="chunkSize">The existing validated chunk size.</param>
    /// <param name="totalLength">The existing bounded joined length.</param>
    /// <returns>The original joined coordinates after parsing completes.</returns>
    private static byte[] JoinChunks(IEnumerable<Stream> chunks, int chunkSize, int totalLength)
    {
        var chunkCount = (totalLength + chunkSize - 1) / chunkSize;
        var data = new byte[totalLength];
        var index = 0;
        foreach (var stream in chunks)
        {
            if (index >= chunkCount)
            {
                throw new InvalidDataException("Unexpected JAMDAT captured chunk count.");
            }
            ValidateChunkStream(stream);
            var destination = data.AsSpan(index * chunkSize, Math.Min(chunkSize, totalLength - index * chunkSize));
            if (stream.Length != destination.Length)
            {
                throw new InvalidDataException("JAMDAT companion changed while reading.");
            }
            stream.Position = 0;
            stream.ReadExactly(destination);
            index++;
        }
        if (index != chunkCount)
        {
            throw new InvalidDataException($"Missing or incorrectly sized JAMDAT companion game.{index}.");
        }

        _ = Parse(data);
        return data;
    }

    /// <summary>Checks borrowed chunk capabilities without transferring ownership or reading its extent.</summary>
    /// <param name="stream">The original source required by the header and join operations.</param>
    private static void ValidateChunkStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("JAMDAT chunks must be readable and seekable.", nameof(stream));
        }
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
        ExtractFilesCore(data, outputDir, onFileExtracted, token);
    }

    /// <summary>Extracts the existing joined representation without reopening any physical chunk path.</summary>
    /// <param name="data">The original fully joined and bounded JAMDAT stream, borrowed until return.</param>
    /// <param name="outputDir">The unchanged extraction destination.</param>
    /// <param name="onFileExtracted">The existing callback after each completed member.</param>
    /// <param name="token">Cancels before parsing and at the existing member boundaries.</param>
    internal static void ExtractFiles(byte[] data, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(data);
        ExtractFilesCore(data, outputDir, onFileExtracted, token);
    }

    /// <summary>Preserves the path and captured routes' original parser, names, preflight and member-write loop.</summary>
    private static void ExtractFilesCore(byte[] data, string outputDir,
        Action<int, int>? onFileExtracted, CancellationToken token)
    {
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

    internal static bool IsFirstChunk(string path)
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
