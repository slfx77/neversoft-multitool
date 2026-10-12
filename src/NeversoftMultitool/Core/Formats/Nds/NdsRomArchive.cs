using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Files;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Nds;

/// <summary>
///     Read-only archive view over a Nintendo DS <c>.nds</c> ROM. Unlike the N64
///     carts, DS ROMs carry a real filesystem (Nitro FS), so entries are plain
///     contiguous byte ranges — the disk-backed
///     <see cref="ArchiveFs.FileArchiveFileSystem" /> serves them directly with
///     no carve/decompress step.
///     Header layout (little-endian, GBATEK): title[12]@0x00, gameCode[4]@0x0C,
///     ARM9 <c>{romOff, entry, ram, size}</c>@0x20 and ARM7@0x30, then
///     <c>{fntOff, fntSize, fatOff, fatSize}</c>@0x40 and the overlay tables
///     <c>{ov9Off, ov9Size, ov7Off, ov7Size}</c>@0x50. The FAT is 8-byte
///     <c>{start, end}</c> slots; the FNT is a directory main-table of 8-byte
///     records <c>{subTableOffset, firstFileId, parentId|dirCount}</c> followed
///     by name sub-tables (1-byte length+flag, bit7 = directory, then the name,
///     then a u16 child-dir id for directories).
///     Alongside the Nitro tree the listing exposes the loader components under
///     <c>_system/</c> — header, ARM9/ARM7 binaries, the banner, and the ARM9
///     overlays — because the Vicarious Visions GOB container loader lives in
///     ARM9/overlay code and reverse-engineering the GOB format needs it. Those
///     names cannot collide: these carts' Nitro roots hold a handful of files
///     under real directories (<c>vvobj/</c>, <c>gob/</c>, <c>bink/</c>, …).
///     Detection gates on the fixed Nintendo-logo CRC16 (<c>0xCF56</c> for every
///     commercial cart) plus the header CRC16 and in-bounds FNT/FAT fields, so a
///     truncated or non-DS file is rejected rather than mis-parsed.
/// </summary>
public static class NdsRomArchive
{
    private const int HeaderSize = 0x200;
    private const int LogoCrcOffset = 0x15C;
    private const int HeaderCrcOffset = 0x15E;
    private const ushort CommercialLogoCrc = 0xCF56;
    private const int MinRomSize = 0x8000;

    public static bool IsNdsRom(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length is < MinRomSize or > 0x20000000)
            {
                return false;
            }

            var header = new byte[HeaderSize];
            stream.ReadExactly(header);
            return IsNdsHeader(header, stream.Length);
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Classification string for the detector ("NDS ROM" or null).</summary>
    public static string? ClassifyRom(string path)
    {
        return IsNdsRom(path) ? "NDS ROM" : null;
    }

    /// <summary>Applies the unchanged logo/header CRC and filesystem-field admission to borrowed header bytes.</summary>
    /// <param name="header">The original leading header bytes.</param>
    /// <param name="fileLength">The original complete extent used by the existing FNT/FAT field checks.</param>
    /// <returns>The original header verdict, without adding detector-only size restrictions to metadata parsing.</returns>
    private static bool IsNdsHeader(ReadOnlySpan<byte> header, long fileLength)
    {
        if (header.Length < HeaderSize)
        {
            return false;
        }

        // Fixed logo CRC is the strongest, cheapest magic; the header CRC then
        // confirms the whole header is intact.
        if (BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(LogoCrcOffset)) != CommercialLogoCrc)
        {
            return false;
        }

        if (Crc16(header.Slice(0, HeaderCrcOffset)) !=
            BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(HeaderCrcOffset)))
        {
            return false;
        }

        var fntOff = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(0x40));
        var fntSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(0x44));
        var fatOff = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(0x48));
        var fatSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(0x4C));

        if ((fntOff & 3) != 0 || (fatOff & 3) != 0)
        {
            return false;
        }

        if (fatSize == 0 || fatSize % 8 != 0)
        {
            return false;
        }

        if (fntOff < HeaderSize || fatOff < HeaderSize)
        {
            return false;
        }

        if (fntOff + fntSize > fileLength || fatOff + fatSize > fileLength)
        {
            return false;
        }

        return true;
    }

    /// <summary>Fully admits a physical ROM once and reads Nitro metadata without copying its complete payload.</summary>
    /// <param name="path">The original Nintendo DS ROM, opened only once by this listing.</param>
    /// <returns>The unchanged system components and Nitro files in original order.</returns>
    /// <exception cref="IOException">Full encoded admission, metadata or source retirement fails.</exception>
    /// <exception cref="InvalidDataException">The existing header admission rejects the ROM.</exception>
    public static List<ArchiveEntry> GetFileList(string path)
    {
        var source = File.OpenRead(path);
        return ArchiveSnapshotPreparation.RunOwned(new MediaInputOwner(source), () => GetFileList(source),
            "NdsRomArchive.SourceCleanupFailure");
    }

    /// <summary>Lists the complete zero-based borrowed ROM after bounded full-source admission.</summary>
    /// <param name="stream">The readable, seekable stable source, left open with its incoming position preserved.</param>
    /// <returns>The unchanged metadata descriptors; no ROM or member payload is retained in an array.</returns>
    /// <exception cref="IOException">Complete encoded admission or a metadata reread fails.</exception>
    /// <exception cref="InvalidDataException">The existing header admission rejects the ROM.</exception>
    internal static List<ArchiveEntry> GetFileList(Stream stream)
    {
        using var input = ArchiveSnapshotPreparation.BorrowInput(stream, "NDS");
        AdmitInput(input);
        var rom = new NdsArchiveCursor(input);
        return BuildFileList(ref rom);
    }

    /// <summary>Lists the existing retained snapshot after its original source has closed successfully.</summary>
    /// <param name="preparation">The owning complete capture retained by the archive input root and its jobs.</param>
    /// <returns>The unchanged ordered descriptors from this exact capture.</returns>
    internal static List<ArchiveEntry> GetFileList(ArchiveSnapshotPreparation preparation)
    {
        preparation.Initialize();
        var input = preparation.Stream;
        input.Position = 0;
        var rom = new NdsArchiveCursor(input);
        return BuildFileList(ref rom);
    }

    /// <summary>Builds the original Nitro listing directly from caller-owned ROM bytes through the common grammar.</summary>
    /// <param name="rom">The unchanged complete ROM bytes, borrowed without a copy.</param>
    /// <returns>The original system and Nitro descriptors.</returns>
    /// <exception cref="InvalidDataException">The existing header, logo or filesystem fields fail admission.</exception>
    /// <remarks>Existing parser-first behavior and permissive directory rules remain unchanged.</remarks>
    public static List<ArchiveEntry> BuildFileList(byte[] rom)
    {
        var input = new NdsArchiveCursor(rom.AsSpan(0, rom.Length));
        return BuildFileList(ref input);
    }

    /// <summary>Applies one unchanged metadata grammar to borrowed bytes or a bounded stream cursor.</summary>
    /// <param name="rom">The original complete coordinate space.</param>
    /// <returns>The original ordered system and Nitro descriptors.</returns>
    private static List<ArchiveEntry> BuildFileList(ref NdsArchiveCursor rom)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        if (rom.Length < HeaderSize)
        {
            throw new InvalidDataException("Not a Nintendo DS ROM (header/logo CRC or FNT/FAT check failed).");
        }
        rom.Read(0, header);
        if (!IsNdsHeader(header, rom.Length))
        {
            throw new InvalidDataException("Not a Nintendo DS ROM (header/logo CRC or FNT/FAT check failed).");
        }

        var entries = new List<ArchiveEntry>();
        AddSystemEntries(ref rom, entries);
        AddNitroEntries(ref rom, entries);
        return entries;
    }

    /// <summary>Adds the original in-bounds loader components and overlay descriptors before Nitro files.</summary>
    /// <param name="rom">The common complete ROM metadata cursor.</param>
    /// <param name="entries">The existing ordered listing, appended without changing component skip rules.</param>
    private static void AddSystemEntries(ref NdsArchiveCursor rom, List<ArchiveEntry> entries)
    {
        var romLength = rom.Length;
        void AddRange(string name, long offset, long size)
        {
            if (size <= 0 || offset < 0 || offset + size > romLength)
            {
                return;
            }

            entries.Add(new ArchiveEntry { Directory = "_system", Name = name, Offset = offset, Size = size });
        }

        AddRange("header.bin", 0, HeaderSize);

        // ARM9 block: {romOff@0x20, entry@0x24, ram@0x28, size@0x2C}; ARM7 at 0x30.
        var arm9Off = rom.ReadUInt32(0x20);
        var arm9Size = rom.ReadUInt32(0x2C);
        AddRange("arm9.bin", arm9Off, arm9Size);

        var arm7Off = rom.ReadUInt32(0x30);
        var arm7Size = rom.ReadUInt32(0x3C);
        AddRange("arm7.bin", arm7Off, arm7Size);

        var bannerOff = rom.ReadUInt32(0x68);
        if (bannerOff != 0)
        {
            AddRange("banner.bin", bannerOff, 0xA00); // standard v1 banner size
        }

        AddOverlays(ref rom, entries, 0x50, "overlay9");
        AddOverlays(ref rom, entries, 0x58, "overlay7");
    }

    /// <summary>Reads original 32-byte overlay records and resolves their FAT ranges using unchanged admission rules.</summary>
    /// <param name="rom">The complete common metadata cursor.</param>
    /// <param name="entries">The listing receiving valid nonempty overlay descriptors.</param>
    /// <param name="tableFieldOffset">The original ARM9 or ARM7 overlay header field.</param>
    /// <param name="prefix">The unchanged overlay filename prefix.</param>
    private static void AddOverlays(ref NdsArchiveCursor rom, List<ArchiveEntry> entries, int tableFieldOffset, string prefix)
    {
        var tableOff = rom.ReadUInt32(tableFieldOffset);
        var tableSize = rom.ReadUInt32(tableFieldOffset + 4);
        if (tableOff == 0 || tableSize == 0 || tableOff + tableSize > rom.Length)
        {
            return;
        }

        var fat = ReadFat(ref rom);
        for (long i = 0; i + 32 <= tableSize; i += 32)
        {
            var record = tableOff + i;
            var fileId = rom.ReadUInt32((int)record + 0x18);
            if (fileId >= (uint)fat.Count)
            {
                continue;
            }

            var (start, end) = fat[(int)fileId];
            if (start >= end || end > rom.Length)
            {
                continue;
            }

            entries.Add(new ArchiveEntry
            {
                Directory = "_system",
                Name = $"{prefix}_{fileId:D4}.bin",
                Offset = start,
                Size = end - start
            });
        }
    }

    /// <summary>Reads original eight-byte FAT metadata without retaining any file payload.</summary>
    /// <param name="rom">The common complete ROM cursor.</param>
    /// <returns>The original ordered FAT ranges; storage scales with reported filesystem metadata.</returns>
    private static List<(long Start, long End)> ReadFat(ref NdsArchiveCursor rom)
    {
        var fatOff = rom.ReadUInt32(0x48);
        var fatSize = rom.ReadUInt32(0x4C);
        var slots = (int)(fatSize / 8);
        var fat = new List<(long, long)>(slots);
        for (var i = 0; i < slots; i++)
        {
            var start = rom.ReadUInt32((int)fatOff + i * 8);
            var end = rom.ReadUInt32((int)fatOff + i * 8 + 4);
            fat.Add((start, end));
        }

        return fat;
    }

    /// <summary>Preserves the original directory walk, name decoding and permissive ROM-boundary termination.</summary>
    /// <param name="rom">The complete ROM metadata cursor; names may extend beyond the declared FNT extent as before.</param>
    /// <param name="entries">The listing receiving original FAT-backed file descriptors in directory order.</param>
    private static void AddNitroEntries(ref NdsArchiveCursor rom, List<ArchiveEntry> entries)
    {
        var fat = ReadFat(ref rom);
        var fntOff = (int)rom.ReadUInt32(0x40);

        // Main table: record i = {u32 subTableOffset, u16 firstFileId, u16 parentId|dirCount}.
        // Record 0 (root) stores the total directory count in the last field.
        var dirCount = rom.ReadUInt16(fntOff + 6);
        if (dirCount is 0 or > 4096)
        {
            return;
        }

        var subOffset = new int[dirCount];
        var firstFile = new int[dirCount];
        var parentId = new int[dirCount];
        for (var i = 0; i < dirCount; i++)
        {
            var record = fntOff + i * 8;
            if (record + 8 > rom.Length)
            {
                return;
            }

            subOffset[i] = (int)rom.ReadUInt32(record);
            firstFile[i] = rom.ReadUInt16(record + 4);
            parentId[i] = rom.ReadUInt16(record + 6);
        }

        // Walk each directory's sub-table once, collecting its own name (for
        // directories) and its files. Full paths are then assembled from the
        // parent chain (record 0 is the root, parent field is a count there).
        var localName = new string?[dirCount]; // this dir's own name, if its parent table supplied one
        localName[0] = "";
        var files = new List<(int DirIndex, string Name, int FileId)>();
        for (var i = 0; i < dirCount; i++)
        {
            var pos = fntOff + subOffset[i];
            var fileId = firstFile[i];
            while (pos < rom.Length)
            {
                var length = rom.ReadByte(pos++);
                if (length == 0)
                {
                    break;
                }

                var isDir = (length & 0x80) != 0;
                var nameLen = length & 0x7F;
                if (pos + nameLen > rom.Length)
                {
                    break;
                }

                var name = rom.ReadName(pos, nameLen);
                pos += nameLen;
                if (isDir)
                {
                    if (pos + 2 > rom.Length)
                    {
                        break;
                    }

                    var childId = rom.ReadUInt16(pos) & 0x0FFF;
                    pos += 2;
                    if (childId < dirCount)
                    {
                        localName[childId] = name;
                    }
                }
                else
                {
                    files.Add((i, name, fileId));
                    fileId++;
                }
            }
        }

        foreach (var (dirIndex, name, fileId) in files)
        {
            if (fileId >= fat.Count)
            {
                continue;
            }

            var (start, end) = fat[fileId];
            if (start > end || end > rom.Length)
            {
                continue;
            }

            entries.Add(new ArchiveEntry
            {
                Directory = BuildDirPath(dirIndex, localName, parentId),
                Name = name,
                Offset = start,
                Size = end - start
            });
        }
    }

    private static string BuildDirPath(int dirIndex, string?[] localName, int[] parentId)
    {
        if (dirIndex == 0)
        {
            return "";
        }

        var parts = new List<string>();
        var current = dirIndex;
        var guard = 0;
        while (current > 0 && guard++ < localName.Length)
        {
            parts.Add(localName[current] ?? "");
            var parent = parentId[current] & 0x0FFF;
            if (parent == current || parent >= localName.Length)
            {
                break;
            }

            current = parent;
        }

        parts.Reverse();
        return string.Join('/', parts.Where(p => p.Length > 0));
    }

    /// <summary>Captures a physical ROM with bounded private storage and closes its source before publishing members.</summary>
    /// <param name="romPath">The original physical ROM, opened once without pathname reopening.</param>
    /// <param name="outputDir">The caller-selected extraction root.</param>
    /// <param name="onFileExtracted">The original completed-member callback and counts.</param>
    /// <param name="token">Checked before opening and at the original member boundaries.</param>
    /// <exception cref="IOException">Complete capture, metadata, publication or input retirement fails.</exception>
    /// <exception cref="InvalidDataException">The original header or per-member containment guard rejects input.</exception>
    /// <exception cref="OperationCanceledException">An original extraction boundary observes cancellation.</exception>
    public static void ExtractFiles(
        string romPath,
        string outputDir,
        Action<int, int>? onFileExtracted = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var preparation = new ArchiveSnapshotPreparation(File.OpenRead(romPath), "NDS");
        ArchiveSnapshotPreparation.RunOwned(preparation, () =>
        {
            ExtractFiles(preparation, outputDir, onFileExtracted, token);
            return true;
        }, "NdsRomArchive.SourceCleanupFailure");
    }

    /// <summary>Admits and extracts the complete borrowed ROM without reopening a path or owning its source.</summary>
    /// <param name="stream">The immutable readable, seekable source, left open with its incoming position preserved.</param>
    /// <param name="outputDir">The existing extraction root.</param>
    /// <param name="onFileExtracted">The original completed-member callback.</param>
    /// <param name="token">Checked before admission and at original member boundaries.</param>
    /// <remarks>Complete encoded admission and metadata remain noncancellable. The caller retains its source behind
    /// marked failed output owners. This overload adds neither a snapshot nor a whole-ROM/member array.</remarks>
    internal static void ExtractFiles(Stream stream, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var input = ArchiveSnapshotPreparation.BorrowInput(stream, "NDS");
        AdmitInput(input);
        ExtractAdmitted(input, outputDir, onFileExtracted, token);
    }

    /// <summary>Extracts the retained complete capture after its original handle has retired.</summary>
    /// <param name="preparation">The existing owned snapshot retained by the operation or archive job.</param>
    /// <param name="outputDir">The unchanged destination root.</param>
    /// <param name="onFileExtracted">The original completed-member callback.</param>
    /// <param name="token">Original member cancellation boundaries; preparation itself remains noncancellable.</param>
    internal static void ExtractFiles(ArchiveSnapshotPreparation preparation, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        preparation.Initialize();
        var input = preparation.Stream;
        input.Position = 0;
        ExtractAdmitted(input, outputDir, onFileExtracted, token);
    }

    /// <summary>Parses once and publishes bounded member ranges using the existing Shared owning output implementation.</summary>
    /// <param name="input">The fully admitted original immutable coordinate space, positioned at zero.</param>
    /// <param name="outputDir">The original root, created after parsing and before per-member path admission as before.</param>
    /// <param name="onFileExtracted">The original callback, invoked only after a complete member publishes.</param>
    /// <param name="token">The original between-member token; final callback cancellation has no extra check.</param>
    /// <remarks>Previously successful members remain available after a later failure. Admitted member writes are
    /// noncancellable; empty source guards preserve legacy alias replacement for already prepared physical input.</remarks>
    private static void ExtractAdmitted(Stream input, string outputDir,
        Action<int, int>? onFileExtracted, CancellationToken token)
    {
        var rom = new NdsArchiveCursor(input);
        var entries = BuildFileList(ref rom);
        Directory.CreateDirectory(outputDir);

        var done = 0;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            // Real on-disc names — route through the containment guard.
            var target = ArchiveExtractionPath.GetContainedPath(outputDir, entry.FullName, "NDS entry");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            TransactionalOutputFile.WriteTransactionallyOwned(target, [], stage =>
                MediaOutputFileWriter.Write(stage, output =>
                {
                    using var payload = new BorrowedReadOnlyRangeStream(input, entry.Offset, entry.Size);
                    payload.CopyTo(output, 64 * 1024);
                }, cleanupFailureDataKey: "NdsRomArchive.OutputCleanupFailure", cancellationToken: CancellationToken.None),
                temporaryExtension: ".bin", cancellationToken: CancellationToken.None);
            onFileExtracted?.Invoke(++done, entries.Count);
        }
    }

    /// <summary>Verifies every encoded byte before metadata or outputs using one fixed-size admission buffer.</summary>
    /// <param name="input">The complete independent source range, rewound after successful admission.</param>
    /// <exception cref="IOException">An original read failure or premature end prevents complete admission.</exception>
    /// <remarks>No cancellation checks are added to the old synchronous full-file read boundary.</remarks>
    private static void AdmitInput(Stream input)
    {
        input.Position = 0;
        var buffer = new byte[64 * 1024];
        var remaining = input.Length;
        while (remaining > 0)
        {
            var count = (int)Math.Min(buffer.Length, remaining);
            input.ReadExactly(buffer.AsSpan(0, count));
            remaining -= count;
        }
        input.Position = 0;
    }

    /// <summary>CRC16 (poly 0xA001, init 0xFFFF) as used for the DS header/logo checksums.</summary>
    private static ushort Crc16(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                var carry = crc & 1;
                crc >>= 1;
                if (carry != 0)
                {
                    crc ^= 0xA001;
                }
            }
        }

        return (ushort)crc;
    }
}
