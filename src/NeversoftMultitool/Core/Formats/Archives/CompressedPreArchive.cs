using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     Extracts files from Neversoft PRE v2/v3/v4 archives with LZSS compression.
///     Used in THPS3, THPS4, THUG, THUG2, THAW (PS2, Xbox, GameCube) and THUG2
///     Remix (PSP). Xbox variant uses .prx extension. Format documented in THUG
///     source: Sys/File/PRE.cpp.
///     Header (12 bytes): totalFileSize(i32) + version(i32) + numEntries(i32)
///     V4 (PSP) appends one more header u32 — close to (but not exactly derivable
///     as) the archive's in-memory expanded size; the formula is unproven and the
///     value is not needed for parsing, so it is read and ignored.
///     V2 per entry: dataSize(i32) + compressedDataSize(i32) + nameSize(i16) + reserved(i16)
///     + name(nameSize bytes) + data(pad4(actualSize))
///     V3/V4 per entry: dataSize(i32) + compressedDataSize(i32) + nameSize(i16) + reserved(i16)
///     + checksum(u32) + name(nameSize bytes) + data(pad4(actualSize))
///     The GameCube version of Disney's Extreme Skate Adventure has V2 archives
///     whose numbers have the byte order of that console, named .prg.
///     The V3/V4 checksum is QbKey of the lowercased name with '/' canonicalized
///     to '\' (measured exact over all 15,624 Remix PSP entries).
/// </summary>
public static class CompressedPreArchive
{
    private const uint VersionV2 = 0xABCD0002; // THPS3/THPS4 (no checksum field)
    private const uint VersionV3 = 0xABCD0003; // THUG+ (has checksum field)
    private const uint VersionV4 = 0xABCD0004; // THUG2 Remix PSP (extra header u32)
    private const int HeaderSize = 12;

    /// <summary>
    ///     Returns true if the file is a compressed PRE archive (v2/v3/v4, has 0xABCDxxxx version).
    /// </summary>
    public static bool IsCompressedPre(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return IsCompressedPre(stream);
    }

    /// <summary>Probes the existing version word on a borrowed cursor without closing its input.</summary>
    /// <param name="stream">Readable, seekable input reset to the original header for this probe.</param>
    /// <returns>Whether the original header identifies one of the supported compressed revisions.</returns>
    internal static bool IsCompressedPre(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        stream.Position = 0;
        if (stream.Length < HeaderSize)
        {
            return false;
        }

        using var reader = new BinaryReader(stream, Encoding.ASCII, true);
        reader.ReadInt32(); // totalFileSize
        return IsVersion(reader.ReadUInt32());
    }

    /// <summary>Whether the numbers of an archive have the byte order of the GameCube.</summary>
    /// <param name="filePath">The archive.</param>
    internal static bool IsBigEndian(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        Span<byte> header = stackalloc byte[HeaderSize];
        return stream.ReadAtLeast(header, HeaderSize, false) == HeaderSize && BinaryPrimitives.ReadUInt32BigEndian(header[4..]) == VersionV2;
    }

    /// <summary>
    ///     In-memory variant for entries nested inside another archive.
    /// </summary>
    public static bool IsCompressedPre(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize)
        {
            return false;
        }

        return IsVersion(BinaryPrimitives.ReadUInt32LittleEndian(data[4..]));
    }

    private static bool IsVersion(uint word) =>
        word is VersionV2 or VersionV3 or VersionV4 || BinaryPrimitives.ReverseEndianness(word) == VersionV2;

    /// <summary>Lists the supported PRE grammar using a separately owned physical input.</summary>
    /// <param name="prePath">The original archive path.</param>
    /// <returns>The original ordered descriptors, including stored and decoded lengths.</returns>
    /// <exception cref="InvalidDataException">The header, entry metadata or stored ranges are invalid.</exception>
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

    /// <summary>Lists the existing v2/v3/v4 grammar from offset zero without closing its borrowed input.</summary>
    /// <param name="stream">Readable, seekable archive retained and exclusively accessed by the caller.</param>
    /// <returns>The same ordered descriptors as the path and byte-array overloads.</returns>
    /// <exception cref="InvalidDataException">The header, entry metadata or stored ranges are invalid.</exception>
    internal static List<ArchiveEntry> GetFileList(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        stream.Position = 0;
        using var words = new BinaryReader(stream, Encoding.ASCII, true);

        EnsureAvailable(stream, HeaderSize, "header");
        _ = words.ReadInt32(); // totalFileSize (not needed for parsing)
        var version = words.ReadUInt32();
        var isBigEndian = BinaryPrimitives.ReverseEndianness(version) == VersionV2;
        version = isBigEndian ? VersionV2 : version;
        using var reader = new EndianBinaryReader(words, isBigEndian);
        if (version is not VersionV2 and not VersionV3 and not VersionV4)
        {
            throw new InvalidDataException(
                $"Not a compressed PRE archive: version 0x{version:X8} " +
                "(expected 0xABCD0002, 0xABCD0003, or 0xABCD0004)");
        }

        var numEntries = reader.ReadInt32();
        if (version == VersionV4)
        {
            // The PSP header's fourth dword is unclaimed (see class doc).
            EnsureAvailable(stream, sizeof(uint), "v4 header extension");
            _ = reader.ReadUInt32();
        }

        var hasChecksum = version is VersionV3 or VersionV4;
        var entryHeaderSize = hasChecksum ? 16 : 12;
        if (numEntries < 0 || numEntries > (stream.Length - stream.Position) / entryHeaderSize)
        {
            throw new InvalidDataException(
                $"Compressed PRE entry count {numEntries} cannot fit in {stream.Length} bytes.");
        }

        var entries = new List<ArchiveEntry>(numEntries);

        for (var i = 0; i < numEntries; i++)
        {
            EnsureAvailable(stream, entryHeaderSize, $"entry {i} header");
            var dataSize = reader.ReadInt32();
            var compressedDataSize = reader.ReadInt32();
            var nameSize = reader.ReadInt16();
            _ = reader.ReadInt16(); // reserved: usage count slot, unused on disk
            var checksum = hasChecksum ? reader.ReadUInt32() : 0u;

            if (dataSize < 0)
            {
                throw new InvalidDataException($"Compressed PRE entry {i} has negative data size {dataSize}.");
            }

            if (compressedDataSize < 0)
            {
                throw new InvalidDataException(
                    $"Compressed PRE entry {i} has negative compressed size {compressedDataSize}.");
            }

            if (nameSize < 0)
            {
                throw new InvalidDataException($"Compressed PRE entry {i} has negative name size {nameSize}.");
            }

            EnsureAvailable(stream, nameSize, $"entry {i} name");
            var nameBytes = reader.ReadBytes(nameSize);
            if (nameBytes.Length != nameSize)
            {
                throw new InvalidDataException($"Compressed PRE entry {i} name is truncated.");
            }

            var nullIndex = Array.IndexOf(nameBytes, (byte)0);
            var name = Encoding.ASCII.GetString(nameBytes, 0, nullIndex >= 0 ? nullIndex : nameBytes.Length);

            long actualDataSize = compressedDataSize != 0 ? compressedDataSize : dataSize;
            var paddedDataSize = (actualDataSize + 3L) & ~3L;
            var dataOffset = stream.Position;
            EnsureAvailable(stream, paddedDataSize, $"entry {i} stored payload");

            // Normalize path separators and strip leading slash
            name = name.Replace('\\', '/').TrimStart('/');

            // Split directory and filename
            var directory = "";
            var fileName = name;
            var lastSlash = name.LastIndexOf('/');
            if (lastSlash >= 0)
            {
                directory = name[..lastSlash];
                fileName = name[(lastSlash + 1)..];
            }

            entries.Add(new ArchiveEntry
            {
                Name = fileName,
                Directory = directory,
                Size = dataSize,
                Offset = dataOffset,
                IsCompressed = compressedDataSize != 0,
                CompressedSize = compressedDataSize,
                Crc = checksum
            });

            // Advance to next entry: data + pad to 4-byte alignment
            stream.Position = dataOffset + paddedDataSize;
        }

        return entries;
    }

    /// <summary>Rejects any declared metadata or padded payload range beyond the archive extent.</summary>
    /// <param name="stream">The borrowed cursor whose position starts the checked range.</param>
    /// <param name="byteCount">The declared range length.</param>
    /// <param name="context">The existing format-specific error context.</param>
    /// <exception cref="InvalidDataException">The range is negative or exceeds the remaining input.</exception>
    private static void EnsureAvailable(Stream stream, long byteCount, string context)
    {
        if (stream.Position > stream.Length || byteCount < 0 || byteCount > stream.Length - stream.Position)
        {
            throw new InvalidDataException($"Compressed PRE {context} extends past the end of the archive.");
        }
    }

    /// <summary>Lists and extracts a physical PRE using one retained handle and bounded staged output.</summary>
    /// <param name="prePath">The archive path also supplying its output directory stem.</param>
    /// <param name="outputDir">The destination root under which the archive's own directory is created.</param>
    /// <param name="onFileExtracted">The existing callback after each successfully published entry.</param>
    /// <param name="token">Cancels preflight and between complete entries, preserving completed outputs.</param>
    /// <exception cref="InvalidDataException">The archive, path or compressed payload is invalid.</exception>
    /// <exception cref="IOException">Input, staging or publication fails.</exception>
    /// <exception cref="OperationCanceledException">Cancellation is observed at an entry boundary.</exception>
    public static void ExtractFiles(string prePath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(prePath);
        ExtractFiles(stream, prePath, outputDir, onFileExtracted, token);
    }

    /// <summary>Extracts the same borrowed PRE input used by listing through Shared bounded ranges and staging.</summary>
    /// <param name="stream">The original readable, seekable cursor, serialized and retained by its caller.</param>
    /// <param name="originalPath">The original name supplying the unchanged extraction directory stem.</param>
    /// <param name="outputDir">The caller's contained destination root.</param>
    /// <param name="onFileExtracted">Receives the original ordered count after publication completes.</param>
    /// <param name="token">Cancels preflight or before the next entry; an admitted entry finishes before cancellation.</param>
    /// <exception cref="InvalidDataException">Metadata, paths or the declared decoded size are invalid.</exception>
    /// <exception cref="IOException">A complete stored range cannot be read or staging/publication fails.</exception>
    /// <remarks>
    ///     LZSS still stops at the declared decoded size and permits unused encoded tails. The complete stored range
    ///     is nevertheless read before publication, including entries declaring zero decoded bytes. A failed entry
    ///     leaves its old destination intact and retains prior successful outputs.
    /// </remarks>
    internal static void ExtractFiles(Stream stream, string originalPath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var entries = GetFileList(stream);
        var archiveName = ArchiveNaming.GetExtractionStem(originalPath);
        var outputRoot = Path.GetFullPath(outputDir);
        var extractionRoot = ArchiveExtractionPath.GetContainedPath(
            outputRoot, archiveName, "Compressed PRE extraction directory");
        var exportPaths = new string[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            exportPaths[i] = ArchiveExtractionPath.GetContainedPath(
                extractionRoot, entries[i].FullName, "Compressed PRE entry");
        }

        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();

            var entry = entries[i];
            var storedSize = entry.IsCompressed ? entry.CompressedSize : entry.Size;
            using var payload = new BorrowedReadOnlyRangeStream(stream, entry.Offset, storedSize);
            if (entry.IsCompressed)
            {
                StagedStreamExport.WriteGeneratedAsync(exportPaths[i], (output, _) =>
                {
                    LzssDecoder.DecodeTo(payload, output, checked((int)entry.Size));
                    // The original ReadExactly validated the entire encoded range before decoding, including tails.
                    payload.CopyTo(Stream.Null, 64 * 1024);
                    return Task.CompletedTask;
                }, overwrite: true, cancellationToken: CancellationToken.None).GetAwaiter().GetResult();
            }
            else
            {
                StagedStreamExport.WriteAsync(payload, exportPaths[i], entry.Size, overwrite: true,
                    cancellationToken: CancellationToken.None).GetAwaiter().GetResult();
            }

            onFileExtracted?.Invoke(i + 1, entries.Count);
        }
    }
}
