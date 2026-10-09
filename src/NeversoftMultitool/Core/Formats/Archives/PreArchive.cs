using System.Text;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     Extracts files from Neversoft PRE archives.
///     PRE is a simple flat archive format with no compression, used in THPS1 (PS1),
///     THPS2 (PS1 and Dreamcast). Contains BMP images, fonts, PSX models, and scripts.
/// </summary>
public static class PreArchive
{
    private const int HeaderSize = sizeof(uint);
    private const int MinimumEntrySize = 8;

    /// <summary>Reads the existing plain-PRE entry grammar from a separately owned listing handle.</summary>
    /// <param name="prePath">The physical archive to list.</param>
    /// <returns>The original ordered names, payload offsets and sizes.</returns>
    public static List<ArchiveEntry> GetFileList(string prePath)
    {
        using var stream = File.OpenRead(prePath);
        return GetFileList(stream);
    }

    /// <summary>
    ///     In-memory variant for PRE archives nested inside another archive.
    /// </summary>
    public static List<ArchiveEntry> GetFileList(byte[] data)
    {
        using var stream = new MemoryStream(data, false);
        return GetFileList(stream);
    }

    /// <summary>Lists the original PRE grammar from offset zero without closing the borrowed input.</summary>
    /// <param name="stream">Readable, seekable archive exclusively accessed by the caller until return.</param>
    /// <returns>The same entry descriptors as the existing path and byte-array wrappers.</returns>
    internal static List<ArchiveEntry> GetFileList(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        stream.Position = 0;
        using var reader = new BinaryReader(stream, Encoding.ASCII, true);

        if (stream.Length < HeaderSize)
        {
            throw new InvalidDataException(
                $"Plain PRE header is truncated: expected {HeaderSize} bytes, found {stream.Length}.");
        }

        var entryCount = reader.ReadUInt32();

        // The plain-v1 layout has NO magic, so it is the fall-through for
        // anything IsCompressedPre declines. A compressed PRE whose version
        // dword is 0xABCD-shaped but UNKNOWN (a future 0xABCD0005) would land
        // here and garbage-parse: its first dword is totalFileSize, not an
        // entry count. Refuse it explicitly instead (guard added 2026-08-04
        // while bringing up the THPS3/THPS4 PS1 corpus).
        if (stream.Length >= 8)
        {
            var maybeVersion = reader.ReadUInt32();
            stream.Position -= 4;
            if ((maybeVersion & 0xFFFF0000u) == 0xABCD0000u)
            {
                throw new InvalidDataException(
                    $"Unsupported compressed-PRE version 0x{maybeVersion:X8} " +
                    "(expected 0xABCD0002 through 0xABCD0004); refusing the plain-PRE fallback.");
            }
        }

        var maximumEntryCount = (stream.Length - HeaderSize) / MinimumEntrySize;
        if (entryCount > int.MaxValue || entryCount > maximumEntryCount)
        {
            throw new InvalidDataException(
                $"Plain PRE entry count {entryCount} cannot fit in {stream.Length} bytes.");
        }

        var entries = new List<ArchiveEntry>((int)entryCount);

        for (var i = 0; i < (int)entryCount; i++)
        {
            AlignTo4(stream, $"entry {i} name");

            var name = ReadNullTerminatedString(reader, i);

            AlignTo4(stream, $"entry {i} size");
            EnsureAvailable(stream, sizeof(uint), $"entry {i} size");

            var dataSize = reader.ReadUInt32();
            var dataOffset = stream.Position;

            EnsureAvailable(stream, dataSize, $"entry {i} payload");

            entries.Add(new ArchiveEntry
            {
                Name = name,
                Size = dataSize,
                Offset = dataOffset
            });

            stream.Position = dataOffset + dataSize;
        }

        return entries;
    }

    /// <summary>Lists and extracts through one owned handle, preserving original order and entry cancellation.</summary>
    /// <param name="prePath">The physical archive and original extraction naming path.</param>
    /// <param name="outputDir">The existing caller-selected output directory.</param>
    /// <param name="onFileExtracted">Receives original completed-entry counts after publication.</param>
    /// <param name="token">Cancels before listing, during path planning and between complete entries.</param>
    public static void ExtractFiles(string prePath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(prePath);
        ExtractFiles(stream, prePath, outputDir, onFileExtracted, token);
    }

    /// <summary>Lists and extracts one borrowed PRE cursor, publishing only complete entry payloads.</summary>
    /// <param name="stream">Readable, seekable archive retained and exclusively accessed through all callbacks.</param>
    /// <param name="prePath">Original naming path; this overload never opens it.</param>
    /// <param name="outputDir">The destination root; every entry path is checked before writing payloads.</param>
    /// <param name="onFileExtracted">Receives historical entry counts after each publication, including duplicate names.</param>
    /// <param name="token">Preserves cancellation between entries; an admitted entry finishes its write.</param>
    /// <remarks>
    ///     The source remains open. Shared copies each bounded range through a 64 KiB buffer and stages publication,
    ///     protecting existing destinations on read or write failure while preserving previously published entries.
    /// </remarks>
    internal static void ExtractFiles(Stream stream, string prePath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        token.ThrowIfCancellationRequested();
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("PRE extraction requires a readable, seekable input.", nameof(stream));
        }
        var entries = GetFileList(stream);
        var archiveName = ArchiveNaming.GetExtractionStem(prePath);
        var outputRoot = Path.GetFullPath(outputDir);
        var extractionRoot = ArchiveExtractionPath.GetContainedPath(
            outputRoot, archiveName, "PRE extraction directory");
        var exportPaths = new string[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            exportPaths[i] = ArchiveExtractionPath.GetContainedPath(
                extractionRoot, entries[i].Name, "PRE entry");
        }

        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();

            var entry = entries[i];
            using var payload = new BorrowedReadOnlyRangeStream(stream, entry.Offset, entry.Size);
            // Preserve the original complete-entry cancellation boundary, including final callback cancellation.
            StagedStreamExport.WriteAsync(payload, exportPaths[i], entry.Size, overwrite: true,
                cancellationToken: CancellationToken.None).GetAwaiter().GetResult();

            onFileExtracted?.Invoke(i + 1, entries.Count);
        }
    }

    private static void AlignTo4(Stream stream, string context)
    {
        var remainder = stream.Position % 4;
        if (remainder != 0)
        {
            var paddingSize = 4 - remainder;
            EnsureAvailable(stream, paddingSize, $"{context} alignment padding");
            stream.Position += paddingSize;
        }
    }

    private static string ReadNullTerminatedString(BinaryReader reader, int entryIndex)
    {
        var bytes = new List<byte>();
        while (reader.BaseStream.Position < reader.BaseStream.Length)
        {
            var b = reader.ReadByte();
            if (b == 0)
            {
                return Encoding.ASCII.GetString(bytes.ToArray());
            }

            bytes.Add(b);
        }

        throw new InvalidDataException($"Plain PRE entry {entryIndex} name is not null-terminated.");
    }

    private static void EnsureAvailable(Stream stream, long byteCount, string context)
    {
        if (stream.Position > stream.Length || byteCount > stream.Length - stream.Position)
        {
            throw new InvalidDataException($"Plain PRE {context} extends past the end of the archive.");
        }
    }
}
