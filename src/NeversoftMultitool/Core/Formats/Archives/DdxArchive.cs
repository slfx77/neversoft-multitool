using System.Text;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     Extracts DDS textures from Neversoft DDX texture archives (original Xbox).
///     DDX files contain a table of contents followed by concatenated standard DDS files.
/// </summary>
public static class DdxArchive
{
    private const int HeaderSize = 16;
    private const int NameFieldSize = 256;
    private const int TocEntrySize = 8 + NameFieldSize;

    /// <summary>Gets the stored member's texture stem with either archive path separator on any host.</summary>
    internal static string GetEntryStem(string name) => Path.GetFileNameWithoutExtension(name.Replace('\\', '/'));

    /// <summary>Reads the original ordered DDX listing from a separately owned file handle.</summary>
    /// <param name="ddxPath">The physical archive to list.</param>
    /// <returns>The original names, absolute payload offsets and declared sizes.</returns>
    public static List<ArchiveEntry> GetFileList(string ddxPath)
    {
        using var stream = File.OpenRead(ddxPath);
        return GetFileList(stream);
    }

    /// <summary>Reads the original DDX listing from a borrowed in-memory archive buffer.</summary>
    /// <param name="data">The complete archive bytes; the buffer is not changed.</param>
    /// <returns>The same ordered entry descriptors as the path overload.</returns>
    public static List<ArchiveEntry> GetFileList(byte[] data)
    {
        using var stream = new MemoryStream(data, false);
        return GetFileList(stream);
    }

    /// <summary>Lists the existing DDX grammar from offset zero without closing the borrowed input.</summary>
    /// <param name="stream">Readable, seekable archive exclusively accessed by the caller until return.</param>
    /// <returns>The original ordered names, absolute payload offsets and declared sizes.</returns>
    /// <remarks>Reserved and header file-size fields retain their existing ignored semantics.</remarks>
    internal static List<ArchiveEntry> GetFileList(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        stream.Position = 0;
        return ReadFileList(stream);
    }

    /// <summary>Validates the bounded catalog and retains the first stored entry for each requested texture stem.</summary>
    internal static List<ArchiveEntry> GetFirstEntries(Stream stream, IReadOnlySet<string> stems, int maximumEntries,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        stream.Position = 0;
        return ReadFileList(stream, new HashSet<string>(stems, StringComparer.OrdinalIgnoreCase), maximumEntries, token);
    }

    private static List<ArchiveEntry> ReadFileList(Stream stream, HashSet<string>? remaining = null,
        int maximumEntries = int.MaxValue, CancellationToken token = default)
    {
        if (stream.Length < HeaderSize)
        {
            throw new InvalidDataException(
                $"DDX header is truncated ({stream.Length} bytes, expected at least {HeaderSize})");
        }

        using var reader = new BinaryReader(stream, Encoding.ASCII, true);

        // Header: 4 reserved + 4 fileSize + 4 dataOffset + 4 entryCount
        reader.ReadUInt32(); // reserved (always 0)
        reader.ReadUInt32(); // file size
        var dataOffset = reader.ReadUInt32();
        var entryCount = reader.ReadUInt32();

        var tableEnd = HeaderSize + (long)entryCount * TocEntrySize;
        if (tableEnd > stream.Length)
        {
            throw new InvalidDataException(
                $"DDX table for {entryCount} entries ends at {tableEnd}, past file length {stream.Length}");
        }

        if (entryCount > int.MaxValue)
        {
            throw new InvalidDataException($"DDX entry count {entryCount} exceeds the supported range");
        }
        if (entryCount > maximumEntries)
            throw new NotSupportedException($"DDX entry count {entryCount} exceeds the inspection limit of {maximumEntries}.");

        if (dataOffset < tableEnd || dataOffset > stream.Length)
        {
            throw new InvalidDataException(
                $"DDX data offset {dataOffset} is outside the bounded data region {tableEnd}..{stream.Length}");
        }

        var entries = new List<ArchiveEntry>(Math.Min((int)entryCount, remaining?.Count ?? int.MaxValue));

        for (var i = 0; i < entryCount; i++)
        {
            token.ThrowIfCancellationRequested();
            var relativeOffset = reader.ReadUInt32();
            var size = reader.ReadUInt32();
            var nameBytes = reader.ReadBytes(NameFieldSize);
            var name = Encoding.ASCII.GetString(nameBytes).TrimEnd('\0');

            var offset = (long)dataOffset + relativeOffset;
            if (offset < dataOffset || offset > stream.Length || size > stream.Length - offset)
            {
                throw new InvalidDataException(
                    $"DDX entry {i} payload [{offset}, {offset + size}) is outside file length {stream.Length}");
            }

            if (remaining is not null && !remaining.Remove(GetEntryStem(name))) continue;

            entries.Add(new ArchiveEntry
            {
                Name = name,
                Size = size,
                Offset = offset
            });
        }

        return entries;
    }

    /// <summary>
    ///     Reads all entries from a DDX archive into memory.
    ///     Returns a dictionary keyed by filename stem (no extension, case-insensitive).
    /// </summary>
    public static Dictionary<string, byte[]> ReadAllEntries(string ddxPath)
    {
        using var stream = File.OpenRead(ddxPath);
        return ReadAllEntriesFromStream(stream);
    }

    /// <summary>
    ///     In-memory variant of <see cref="ReadAllEntries(string)" />.
    /// </summary>
    public static Dictionary<string, byte[]> ReadAllEntries(byte[] data)
    {
        using var stream = new MemoryStream(data, false);
        return ReadAllEntriesFromStream(stream);
    }

    private static Dictionary<string, byte[]> ReadAllEntriesFromStream(Stream stream)
    {
        var entries = ReadFileList(stream);
        var result = new Dictionary<string, byte[]>(entries.Count, StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            stream.Seek(entry.Offset, SeekOrigin.Begin);
            var data = new byte[entry.Size];
            stream.ReadExactly(data);
            var name = GetEntryStem(entry.Name);
            result.TryAdd(name, data);
        }

        return result;
    }

    /// <summary>Lists and extracts all DDX payloads through one original file handle.</summary>
    /// <param name="ddxPath">The physical archive and original output naming path.</param>
    /// <param name="outputDir">The output root beneath which the archive's existing stem is preserved.</param>
    /// <param name="onFileExtracted">Receives the ordered count after each complete entry is published.</param>
    /// <param name="token">Cancels admission, destination preflight and the boundary before each entry.</param>
    public static void ExtractFiles(string ddxPath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(ddxPath);
        ExtractFiles(stream, ddxPath, outputDir, onFileExtracted, token);
    }

    /// <summary>Copies exact DDX entry bytes from a borrowed input using bounded, staged output.</summary>
    /// <param name="source">Readable, seekable archive retained and exclusively accessed by the caller until return.</param>
    /// <param name="originalPath">The original naming path; this overload never opens it.</param>
    /// <param name="outputDir">The destination root; every entry path is validated before writing any payload.</param>
    /// <param name="onFileExtracted">Receives the original ordered count after publication, including repeated names.</param>
    /// <param name="token">Cancels before listing, during path preflight and before each complete entry copy.</param>
    /// <remarks>
    ///     The source remains open. An admitted entry finishes before cancellation is observed again, including its
    ///     callback. Payload bytes are copied without DDS validation or reconstruction; zero-length entries and
    ///     duplicate-name overwrites retain their existing behavior. A failed copy leaves an old destination intact.
    /// </remarks>
    internal static void ExtractFiles(Stream source, string originalPath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var entries = GetFileList(source);
        var archiveName = Path.GetFileNameWithoutExtension(originalPath);
        var outputRoot = Path.GetFullPath(outputDir);
        var extractionRoot = ArchiveExtractionPath.GetContainedPath(
            outputRoot, archiveName, "DDX extraction directory");
        var exportPaths = new string[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            exportPaths[i] = ArchiveExtractionPath.GetContainedPath(
                extractionRoot, entries[i].Name, "DDX entry");
        }

        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();

            var entry = entries[i];
            source.Seek(entry.Offset, SeekOrigin.Begin);

            var exportPath = exportPaths[i];
            var exportDir = Path.GetDirectoryName(exportPath);
            if (!string.IsNullOrEmpty(exportDir))
            {
                Directory.CreateDirectory(exportDir);
            }

            using var payload = new BorrowedReadOnlyRangeStream(source, entry.Offset, entry.Size);
            // Preserve the original entry-boundary cancellation policy through publication and its callback.
            StagedStreamExport.WriteAsync(payload, exportPath, expectedLength: entry.Size, overwrite: true,
                cancellationToken: CancellationToken.None).GetAwaiter().GetResult();

            onFileExtracted?.Invoke(i + 1, entries.Count);
        }
    }
}
