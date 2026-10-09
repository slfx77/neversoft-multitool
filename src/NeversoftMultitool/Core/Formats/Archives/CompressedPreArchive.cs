using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;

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
        var version = reader.ReadUInt32();
        return version is VersionV2 or VersionV3 or VersionV4;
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

        var version = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        return version is VersionV2 or VersionV3 or VersionV4;
    }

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

    private static List<ArchiveEntry> GetFileList(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.ASCII, true);

        EnsureAvailable(stream, HeaderSize, "header");
        _ = reader.ReadInt32(); // totalFileSize (not needed for parsing)
        var version = reader.ReadUInt32();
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

    private static void EnsureAvailable(Stream stream, long byteCount, string context)
    {
        if (stream.Position > stream.Length || byteCount < 0 || byteCount > stream.Length - stream.Position)
        {
            throw new InvalidDataException($"Compressed PRE {context} extends past the end of the archive.");
        }
    }

    public static void ExtractFiles(string prePath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var entries = GetFileList(prePath);
        var archiveName = ArchiveNaming.GetExtractionStem(prePath);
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

        using var stream = File.OpenRead(prePath);

        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();

            var entry = entries[i];
            stream.Seek(entry.Offset, SeekOrigin.Begin);

            var actualDataSize = entry.IsCompressed ? (int)entry.CompressedSize : (int)entry.Size;
            var rawData = new byte[actualDataSize];
            stream.ReadExactly(rawData);

            var outputData = entry.IsCompressed
                ? LzssDecoder.Decode(rawData, (int)entry.Size)
                : rawData;

            var exportPath = exportPaths[i];
            var exportDir = Path.GetDirectoryName(exportPath);
            if (!string.IsNullOrEmpty(exportDir))
            {
                Directory.CreateDirectory(exportDir);
            }

            File.WriteAllBytes(exportPath, outputData);

            onFileExtracted?.Invoke(i + 1, entries.Count);
        }
    }
}
