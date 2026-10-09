using System.IO.Compression;
using System.IO.Hashing;
using System.Text;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     Extracts files from Neversoft PKR3 archives.
/// </summary>
public static class PkrArchive
{
    private const uint FileCompressed = 0x00000002;
    private const int FileHeaderSize = 8;
    private const int DirectoryHeaderSize = 12;
    private const int DirectoryEntrySize = 40;
    private const int FileEntrySize = 52;

    /// <summary>
    ///     Reads the file list from a PKR archive.
    /// </summary>
    /// <param name="pkrPath">The original archive opened for this listing only.</param>
    /// <returns>The original directory and file table order.</returns>
    public static List<ArchiveEntry> GetFileList(string pkrPath)
    {
        using var stream = File.OpenRead(pkrPath);
        return GetFileList(stream);
    }

    /// <summary>
    ///     In-memory variant for PKR archives nested inside another archive.
    /// </summary>
    /// <param name="data">The complete archive supplied by an existing in-memory caller.</param>
    /// <returns>The original directory and file table order.</returns>
    public static List<ArchiveEntry> GetFileList(byte[] data)
    {
        using var stream = new MemoryStream(data, false);
        return GetFileList(stream);
    }

    /// <summary>Lists one exclusively borrowed PKR cursor from its beginning without closing it.</summary>
    /// <param name="stream">The readable, seekable input retained and serialized by its caller.</param>
    /// <returns>The same descriptors and order as the path and byte-array entry points.</returns>
    internal static List<ArchiveEntry> GetFileList(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        stream.Position = 0;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var dirs = SetupDirectories(reader);
        return ReadAllFileEntries(reader, dirs);
    }

    /// <summary>
    ///     Extracts all files from a PKR archive.
    /// </summary>
    /// <param name="pkrPath">The original physical archive retained until extraction and callbacks finish.</param>
    /// <param name="outputDir">The existing destination root; PKR does not add an archive-stem directory.</param>
    /// <param name="onFileExtracted">Receives completed-entry counts after validated publication.</param>
    /// <param name="token">Cancels before listing, during path planning and between complete entries.</param>
    public static void ExtractFiles(string pkrPath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(pkrPath);
        ExtractFiles(stream, pkrPath, outputDir, onFileExtracted, token);
    }

    /// <summary>Extracts and CRC-checks the borrowed input with bounded payload memory and staged output publication.</summary>
    /// <param name="stream">The readable, seekable input retained and exclusively accessed by its caller.</param>
    /// <param name="archivePath">The original naming path, never reopened; PKR output names come from its own tables.</param>
    /// <param name="outputDir">The existing output root used directly by the PKR directory records.</param>
    /// <param name="onFileExtracted">Receives the existing completed-entry counts after each output is published.</param>
    /// <param name="token">Retains cancellation admission before directories and complete entries.</param>
    /// <remarks>
    ///     The source remains open. Compressed entries retain ZLibStream's exact declared-prefix policy, without
    ///     introducing a raw-deflate fallback or an additional decoded EOF/trailer probe. The full encoded range
    ///     remains required, including an unused tail. CRC32 covers only the declared output. A failed entry leaves
    ///     an existing destination and previous successful outputs intact.
    /// </remarks>
    internal static void ExtractFiles(Stream stream, string archivePath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(archivePath);
        stream.Position = 0;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var dirs = SetupDirectories(reader);
        var allEntries = ReadAllFileEntries(reader, dirs);
        var outputRoot = Path.GetFullPath(outputDir);
        var directoryPaths = new string[dirs.Count];
        for (var i = 0; i < dirs.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            directoryPaths[i] = string.IsNullOrEmpty(dirs[i].Name)
                ? outputRoot
                : ArchiveExtractionPath.GetContainedPath(
                    outputRoot, dirs[i].Name, "PKR directory");
        }

        var exportPaths = new string[allEntries.Count];
        for (var i = 0; i < allEntries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            exportPaths[i] = ArchiveExtractionPath.GetContainedPath(
                outputRoot, allEntries[i].FullName, "PKR entry");
        }

        var totalFiles = allEntries.Count;
        var filesProcessed = 0;
        var buffer = new byte[64 * 1024];

        // Reset to after directory headers to read file entries again for extraction
        stream.Seek(0, SeekOrigin.Begin);
        var extractDirs = SetupDirectories(reader);

        for (var directoryIndex = 0; directoryIndex < extractDirs.Count; directoryIndex++)
        {
            token.ThrowIfCancellationRequested();
            var dir = extractDirs[directoryIndex];
            var extractedPath = directoryPaths[directoryIndex];
            Directory.CreateDirectory(extractedPath);

            for (var i = 0; i < dir.NumFiles; i++)
            {
                token.ThrowIfCancellationRequested();

                var fileEntry = ReadFileEntry(reader);
                var originalPos = stream.Position;

                var outputPath = exportPaths[filesProcessed];
                // PKR historically creates its declared directories, not additional parents embedded in a filename.
                if (!Directory.Exists(Path.GetDirectoryName(outputPath)))
                {
                    // The former array decoder validated payload/CRC before discovering a missing output parent.
                    WriteEntryAsync(stream, fileEntry, Stream.Null, buffer, CancellationToken.None).GetAwaiter().GetResult();
                    throw new DirectoryNotFoundException($"Could not find a part of the path '{outputPath}'.");
                }
                // Once admitted, the original extractor finishes this entry even when cancellation arrives during I/O.
                StagedStreamExport.WriteGeneratedAsync(outputPath,
                    (output, cancellationToken) => WriteEntryAsync(stream, fileEntry, output, buffer, cancellationToken),
                    overwrite: true, cancellationToken: CancellationToken.None).GetAwaiter().GetResult();

                stream.Seek(originalPos, SeekOrigin.Begin);

                filesProcessed++;
                onFileExtracted?.Invoke(filesProcessed, totalFiles);
            }
        }
    }

    private static List<PkrDir> SetupDirectories(BinaryReader reader)
    {
        var stream = reader.BaseStream;
        RequireRange(stream, 0, FileHeaderSize, "PKR3 file header");

        // Read PKR3 file header
        var magic = Encoding.ASCII.GetString(reader.ReadBytes(4)).TrimEnd('\0');
        if (magic != "PKR3")
        {
            throw new InvalidDataException("Invalid PKR3 header");
        }

        var dirOffset = reader.ReadUInt32();

        // Seek to directory header
        if (dirOffset < FileHeaderSize)
        {
            throw new InvalidDataException(
                $"PKR3 directory header offset {dirOffset} overlaps the {FileHeaderSize}-byte file header");
        }

        RequireRange(stream, dirOffset, DirectoryHeaderSize, "PKR3 directory header");
        stream.Seek(dirOffset, SeekOrigin.Begin);

        reader.ReadUInt32(); // unknown directory-header word
        var numDirs = reader.ReadUInt32();
        reader.ReadUInt32(); // aggregate file count; per-directory counts locate the entries

        var directoryTableOffset = stream.Position;
        var directoryTableSize = (long)numDirs * DirectoryEntrySize;
        RequireRange(stream, directoryTableOffset, directoryTableSize, "PKR3 directory table");
        if (numDirs > int.MaxValue)
        {
            throw new InvalidDataException($"PKR3 directory count {numDirs} exceeds the supported range");
        }

        // Read directory entries
        var dirs = new List<PkrDir>((int)numDirs);
        for (var i = 0; i < (int)numDirs; i++)
        {
            var nameBytes = reader.ReadBytes(32);
            // PKR directory records are inconsistent about carrying a trailing
            // slash (Spider-Man PC's data.pkr stores "data/"). ArchiveEntry
            // supplies the separator in FullName, so retain a canonical
            // relative directory here rather than producing "data//file" in
            // scanner rows, tooltips, and path indexes.
            var name = Encoding.ASCII.GetString(nameBytes)
                .TrimEnd('\0')
                .Replace('\\', '/')
                .Trim('/');
            reader.ReadUInt32(); // unknown directory-entry word
            var dirNumFiles = reader.ReadUInt32();
            if (dirNumFiles > int.MaxValue)
            {
                throw new InvalidDataException(
                    $"PKR3 directory {i} file count {dirNumFiles} exceeds the supported range");
            }

            dirs.Add(new PkrDir(name, (int)dirNumFiles));
        }

        return dirs;
    }

    private static List<ArchiveEntry> ReadAllFileEntries(BinaryReader reader, List<PkrDir> dirs)
    {
        long entryCount = 0;
        foreach (var dir in dirs)
        {
            entryCount += dir.NumFiles;
        }

        if (entryCount > int.MaxValue)
        {
            throw new InvalidDataException($"PKR3 file count {entryCount} exceeds the supported range");
        }

        var stream = reader.BaseStream;
        var remaining = stream.Length - stream.Position;
        if (entryCount > remaining / FileEntrySize)
        {
            throw new InvalidDataException(
                $"PKR3 file table for {entryCount} entries runs past end of file");
        }

        var entries = new List<ArchiveEntry>((int)entryCount);

        foreach (var dir in dirs)
        {
            for (var i = 0; i < dir.NumFiles; i++)
            {
                var entry = ReadFileEntry(reader);
                entry.Directory = dir.Name;
                entries.Add(entry);
            }
        }

        return entries;
    }

    private static ArchiveEntry ReadFileEntry(BinaryReader reader)
    {
        var stream = reader.BaseStream;
        RequireRange(stream, stream.Position, FileEntrySize, "PKR3 file entry");

        var nameBytes = reader.ReadBytes(32);
        var name = Encoding.ASCII.GetString(nameBytes).TrimEnd('\0');
        var crc = reader.ReadUInt32();
        var compressed = reader.ReadUInt32();
        var fileOffset = reader.ReadUInt32();
        var uncompressedSize = reader.ReadUInt32();
        var compressedSize = reader.ReadUInt32();
        var storedSize = compressed == FileCompressed ? compressedSize : uncompressedSize;
        RequireRange(stream, fileOffset, storedSize, $"PKR3 entry '{name}' payload");

        return new ArchiveEntry
        {
            Name = name,
            Crc = crc,
            IsCompressed = compressed == FileCompressed,
            Offset = fileOffset,
            Size = uncompressedSize,
            CompressedSize = compressedSize
        };
    }

    /// <summary>Streams one stored or zlib entry, requiring its full encoded extent and historical output CRC.</summary>
    /// <param name="source">The borrowed original archive whose table cursor is preserved by bounded reads.</param>
    /// <param name="entry">The exact current file-table descriptor.</param>
    /// <param name="output">The borrowed staged destination, published only after this method succeeds.</param>
    /// <param name="buffer">The single bounded buffer reused by the sequential extraction.</param>
    /// <param name="cancellationToken">The staging lifetime; callers supply None to preserve entry-level cancellation.</param>
    /// <returns>Completion after the declared bytes, encoded tail and CRC have been verified.</returns>
    private static async Task WriteEntryAsync(Stream source, ArchiveEntry entry, Stream output, byte[] buffer,
        CancellationToken cancellationToken)
    {
        var encodedLength = entry.IsCompressed ? entry.CompressedSize : entry.Size;
        using var encoded = new BorrowedReadOnlyRangeStream(source, entry.Offset, encodedLength, cancellationToken);
        var crc = new Crc32();
        if (entry.IsCompressed)
        {
            using (var decoded = new ZLibStream(encoded, CompressionMode.Decompress, leaveOpen: true))
            {
                await CopyPrefixAsync(decoded, output, entry.Size, buffer, crc, cancellationToken).ConfigureAwait(false);
            }
            // The former encoded array read required trailing bytes even for a zero-length decoded prefix.
            await CopyPrefixAsync(encoded, Stream.Null, encoded.Length - encoded.Position, buffer, null,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await CopyPrefixAsync(encoded, output, entry.Size, buffer, crc, cancellationToken).ConfigureAwait(false);
        }
        if (crc.GetCurrentHashAsUInt32() != entry.Crc)
        {
            throw new InvalidDataException($"CRC mismatch for {entry.Name}");
        }
    }

    /// <summary>Copies precisely the required prefix and optionally incorporates its decoded bytes into the CRC.</summary>
    /// <param name="source">The borrowed bounded encoded range or its zlib decoder.</param>
    /// <param name="output">The borrowed staged output, or the discard stream for an encoded tail.</param>
    /// <param name="length">The exact remaining byte count without an additional EOF probe.</param>
    /// <param name="buffer">The operation's shared 64 KiB buffer.</param>
    /// <param name="crc">The output CRC accumulator, or null when consuming encoded trailing bytes.</param>
    /// <param name="cancellationToken">The staging lifetime inherited from the entry's admission policy.</param>
    /// <returns>Completion after the complete prefix has been read and written.</returns>
    private static async Task CopyPrefixAsync(Stream source, Stream output, long length, byte[] buffer, Crc32? crc,
        CancellationToken cancellationToken)
    {
        while (length > 0)
        {
            var count = (int)Math.Min(length, buffer.Length);
            await source.ReadExactlyAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            crc?.Append(buffer.AsSpan(0, count));
            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            length -= count;
        }
    }

    private static void RequireRange(Stream stream, long offset, long size, string context)
    {
        if (offset < 0 || size < 0 || offset > stream.Length || size > stream.Length - offset)
        {
            throw new InvalidDataException(
                $"{context} range [{offset}, {offset + size}) is outside file length {stream.Length}");
        }
    }

    private sealed record PkrDir(string Name, int NumFiles);
}
