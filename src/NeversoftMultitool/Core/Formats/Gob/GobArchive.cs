using Microsoft.Win32.SafeHandles;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Gob;

/// <summary>
///     Archive view over the Vicarious Visions GOB container: a <c>.gob</c> data blob
///     paired with a <c>.gfc</c> index (<see cref="GobIndex" />). It holds essentially
///     all content in the three Tony Hawk Nintendo DS carts, which otherwise expose
///     nothing but this pair through their Nitro filesystem.
///     The <c>.gob</c> is the archive and the <c>.gfc</c> is its companion index — the
///     same way round as WAD/HED. A logical file is a CHAIN of independently-compressed
///     chunks rather than one byte range, so unlike the other container formats this one
///     cannot be served by <c>FileArchiveFileSystem</c> and has its own filesystem.
/// </summary>
public static class GobArchive
{
    /// <summary>Companion index path for a <c>.gob</c> (<c>main.gob</c> → <c>main.gfc</c>).</summary>
    public static string GetIndexPath(string gobPath)
    {
        var directory = Path.GetDirectoryName(gobPath) ?? "";
        var name = Path.GetFileName(gobPath);
        var extension = name.LastIndexOf(".gob", StringComparison.OrdinalIgnoreCase);
        var indexName = extension < 0 ? name + ".gfc" : name[..extension] + ".gfc" + name[(extension + 4)..];
        return Path.Combine(directory, indexName);
    }

    /// <summary>
    ///     True when this <c>.gob</c> has a companion <c>.gfc</c> that describes it: the
    ///     index magic, an index length that matches its own declared counts, and a
    ///     declared data length equal to this file's. That triple is settled from 16
    ///     bytes plus two file lengths, with no record walk.
    /// </summary>
    public static bool IsGobArchive(string gobPath)
    {
        try
        {
            var indexPath = GetIndexPath(gobPath);
            if (!File.Exists(indexPath) || !File.Exists(gobPath))
            {
                return false;
            }

            using var stream = File.OpenRead(indexPath);
            if (stream.Length < GobIndex.HeaderSize)
            {
                return false;
            }

            var header = new byte[GobIndex.HeaderSize];
            stream.ReadExactly(header);
            var expected = GobIndex.GetExpectedIndexLength(header, out var gobLength);
            return expected == stream.Length && gobLength == new FileInfo(gobPath).Length;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Classification string for the detector ("GOB" or null).</summary>
    public static string? ClassifyArchive(string gobPath)
    {
        return IsGobArchive(gobPath) ? "GOB" : null;
    }

    /// <summary>Parses the companion index, checking it really describes this <c>.gob</c>.</summary>
    public static GobIndex ReadIndex(string gobPath)
    {
        var indexPath = GetIndexPath(gobPath);
        if (!File.Exists(indexPath))
        {
            throw new InvalidDataException(
                $"GOB data file '{Path.GetFileName(gobPath)}' has no companion index " +
                $"'{Path.GetFileName(indexPath)}'.");
        }

        using var stream = File.OpenRead(indexPath);
        return ReadIndex(stream, new FileInfo(gobPath).Length);
    }

    /// <summary>Parses index bytes against a known <c>.gob</c> length.</summary>
    public static GobIndex ReadIndex(byte[] indexData, long gobLength)
    {
        return ValidateGobLength(GobIndex.Parse(indexData), gobLength);
    }

    /// <summary>Parses a complete borrowed index stream against the known companion length.</summary>
    /// <param name="indexStream">Readable, seekable source at the first index byte; never disposed here.</param>
    /// <param name="gobLength">The actual companion data length.</param>
    /// <param name="cancellationToken">Cancels full-extent validation, table reads and chain validation.</param>
    /// <returns>The strictly validated index, with its source left at the index end.</returns>
    /// <exception cref="InvalidDataException">The index is invalid or declares a different companion length.</exception>
    /// <exception cref="OperationCanceledException">The original caller token is canceled.</exception>
    public static GobIndex ReadIndex(Stream indexStream, long gobLength, CancellationToken cancellationToken = default)
    {
        return ValidateGobLength(GobIndex.Parse(indexStream, cancellationToken), gobLength);
    }

    /// <summary>Preserves the original companion-length diagnostic after complete index validation.</summary>
    /// <param name="index">The fully validated index.</param>
    /// <param name="gobLength">The actual companion length supplied by the caller.</param>
    /// <returns>The same index when its declaration matches.</returns>
    /// <exception cref="InvalidDataException">The original companion lengths disagree.</exception>
    private static GobIndex ValidateGobLength(GobIndex index, long gobLength)
    {
        if (index.GobLength != gobLength)
        {
            throw new InvalidDataException(
                $"GOB index describes a {index.GobLength}-byte data file, but the companion is {gobLength} bytes.");
        }

        return index;
    }

    public static List<ArchiveEntry> GetFileList(string gobPath)
    {
        var index = ReadIndex(gobPath);
        using var handle = File.OpenHandle(
            gobPath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        return BuildFileList(index, CreateReader(handle, RandomAccess.GetLength(handle)));
    }

    /// <summary>
    ///     One entry per logical file. <see cref="ArchiveEntry.Offset" /> is the FILE
    ///     INDEX, not a byte offset — a file's bytes are scattered across a chunk chain
    ///     — and <see cref="ArchiveEntry.Crc" /> carries the container's name key.
    ///     Files whose name is not in <see cref="GobNames" /> are named after that key,
    ///     which is stable across runs and across carts.
    ///     <para>
    ///         Given a <paramref name="sniff" /> reader, an unnamed file additionally
    ///         gets a real extension from its content (<see cref="GobContentTypes" />)
    ///         instead of a bare <c>.bin</c>. Only the file's FIRST CHUNK is decoded
    ///         for that, so listing a 14,606-file container stays cheap.
    ///     </para>
    /// </summary>
    public static List<ArchiveEntry> BuildFileList(GobIndex index, GobDataReader? sniff = null)
    {
        var entries = new List<ArchiveEntry>(index.Files.Count);
        for (var i = 0; i < index.Files.Count; i++)
        {
            var file = index.Files[i];
            var resolved = GobNames.TryResolve(file.NameCrc);
            string path;
            if (resolved != null)
            {
                path = GobNames.ToRelativePath(resolved);
            }
            else
            {
                var extension = sniff == null ? null : DetectExtension(index, i, sniff);
                path = $"{file.NameCrc:x8}{extension ?? ".bin"}";
            }

            var slash = path.LastIndexOf('/');
            entries.Add(new ArchiveEntry
            {
                Directory = slash > 0 ? path[..slash] : "",
                Name = slash >= 0 ? path[(slash + 1)..] : path,
                Size = file.UncompressedSize,
                Offset = i,
                Crc = file.NameCrc
            });
        }

        return entries;
    }

    /// <summary>
    ///     Content extension for one file, decoding only its first chunk. A rule that
    ///     needs the whole file (the fixed-size palette) is served because such a file
    ///     never spans more than one chunk.
    /// </summary>
    private static string? DetectExtension(GobIndex index, int fileIndex, GobDataReader read)
    {
        var file = index.Files[fileIndex];
        if (file.FirstChunk == GobIndex.NoChunk)
        {
            return null;
        }

        try
        {
            var chunk = index.Chunks[(int)file.FirstChunk];
            var stored = new byte[chunk.StoredSize];
            read(chunk.Offset, stored);
            var payload = GobCodec.Decode(chunk, stored, file.UncompressedSize, "GOB sniff");
            return GobContentTypes.Detect(payload);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or OverflowException)
        {
            // A file that will not decode gets no extension rather than a wrong one;
            // reading it later reports the real error.
            return null;
        }
    }

    /// <summary>Rebuilds one logical file into a fresh array using the same validated chunk copier as streamed reads.</summary>
    /// <param name="index">The parsed index containing the original file and chunk chains.</param>
    /// <param name="fileIndex">The original file-table ordinal.</param>
    /// <param name="read">The borrowed reader for this index's exact data source.</param>
    /// <returns>The complete reconstructed bytes, including an empty array for a zero-length file.</returns>
    /// <exception cref="InvalidDataException">The file exceeds the original 2 GB limit or its chunks fail integrity or size validation.</exception>
    public static byte[] ReadFile(GobIndex index, int fileIndex, GobDataReader read)
    {
        var result = new byte[GetFileLength(index, fileIndex)];
        using var destination = new MemoryStream(result, writable: true);
        CopyFile(index, fileIndex, read, destination);
        return result;
    }

    /// <summary>Copies one validated logical file in chunk order without allocating its complete reconstructed payload.</summary>
    /// <param name="index">The parsed index belonging to the borrowed reader.</param>
    /// <param name="fileIndex">The original file-table ordinal, not a byte offset.</param>
    /// <param name="read">Reads exact stored chunks from the retained source.</param>
    /// <param name="destination">A borrowed writable stream positioned where reconstructed bytes should begin.</param>
    /// <param name="cancellationToken">Cancels before reading, decoding and writing each chunk, and before completion.</param>
    /// <exception cref="ArgumentNullException">The index, reader or destination is null.</exception>
    /// <exception cref="ArgumentException">The destination cannot write.</exception>
    /// <exception cref="InvalidDataException">The original file-size limit, chunk integrity or final declared length fails.</exception>
    /// <exception cref="OperationCanceledException">The original caller token is canceled.</exception>
    /// <remarks>The caller retains and disposes both source and destination. Failures may leave a partial borrowed
    /// destination; extraction uses transactional publication. The existing codec still allocates one stored chunk
    /// and its decoded payload, including compressed-chunk inflate scratch.</remarks>
    public static void CopyFile(GobIndex index, int fileIndex, GobDataReader read, Stream destination,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite)
        {
            throw new ArgumentException("GOB copy destination must be writable.", nameof(destination));
        }
        var length = GetFileLength(index, fileIndex);
        var file = index.Files[fileIndex];
        var what = $"GOB file {fileIndex} (0x{file.NameCrc:x8})";
        var written = 0;
        foreach (var chunkIndex in index.ChunksOf(fileIndex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunk = index.Chunks[chunkIndex];
            var stored = new byte[chunk.StoredSize];
            cancellationToken.ThrowIfCancellationRequested();
            read(chunk.Offset, stored);
            cancellationToken.ThrowIfCancellationRequested();
            var payload = GobCodec.Decode(chunk, stored, length - written, $"{what} chunk {chunkIndex}");
            cancellationToken.ThrowIfCancellationRequested();
            destination.Write(payload, 0, payload.Length);
            written += payload.Length;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (written != length)
        {
            throw new InvalidDataException(
                $"{what}: chain produced {written} bytes but the index declares {length}.");
        }
    }

    /// <summary>Admits the original declared file length before any complete array or snapshot allocation.</summary>
    /// <param name="index">The original parsed file table.</param>
    /// <param name="fileIndex">The original file-table ordinal.</param>
    /// <returns>The nonnegative declared length within the original int.MaxValue envelope.</returns>
    /// <exception cref="InvalidDataException">The file exceeds the original 2 GB entry limit.</exception>
    internal static int GetFileLength(GobIndex index, int fileIndex)
    {
        var file = index.Files[fileIndex];
        if (file.UncompressedSize > int.MaxValue)
        {
            throw new InvalidDataException(
                $"GOB file {fileIndex} (0x{file.NameCrc:x8}): {file.UncompressedSize} bytes exceeds the 2 GB entry limit.");
        }
        return (int)file.UncompressedSize;
    }

    /// <summary>Publishes each validated logical file from its chunk chain without constructing a complete payload array.</summary>
    /// <param name="gobPath">The original data file with its required companion index.</param>
    /// <param name="outputDir">The original output root for resolved or checksum-based names.</param>
    /// <param name="onFileExtracted">Receives the original completed count and total after each successful publication.</param>
    /// <param name="token">Cancels between files and each stored-chunk read, decode and write.</param>
    /// <exception cref="InvalidDataException">The source index, chunk integrity, declared size or protected-path validation fails.</exception>
    /// <exception cref="OperationCanceledException">The original caller token is canceled.</exception>
    /// <remarks>Each output is staged beside its destination, protecting both input paths. Failure preserves an existing
    /// destination and prior successful outputs. Output stages close before publication callbacks run; the data-file
    /// handle remains owned throughout the extraction loop and closes when extraction returns or fails.</remarks>
    public static void ExtractFiles(
        string gobPath,
        string outputDir,
        Action<int, int>? onFileExtracted = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var index = ReadIndex(gobPath);

        using var handle = File.OpenHandle(
            gobPath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        var read = CreateReader(handle, RandomAccess.GetLength(handle));
        var entries = BuildFileList(index, read);
        string?[] protectedSources = [gobPath, GetIndexPath(gobPath)];
        Directory.CreateDirectory(outputDir);

        var done = 0;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var target = ArchiveExtractionPath.GetContainedPath(outputDir, entry.FullName, "GOB entry");
            TransactionalOutputFile.WriteTransactionally(target, protectedSources, stagePath =>
            {
                using var destination = new FileStream(stagePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                CopyFile(index, (int)entry.Offset, read, destination, token);
            }, token);
            onFileExtracted?.Invoke(++done, entries.Count);
        }
    }

    /// <summary>Chunk reader over an open <c>.gob</c> handle.</summary>
    public static GobDataReader CreateReader(SafeFileHandle handle, long length)
    {
        return (offset, destination) =>
        {
            if (offset < 0 || destination.Length > length - offset)
            {
                throw new InvalidDataException(
                    $"GOB chunk range [{offset}, {offset + destination.Length}) is outside the " +
                    $"{length}-byte data file.");
            }

            var read = 0;
            while (read < destination.Length)
            {
                var n = RandomAccess.Read(handle, destination[read..], offset + read);
                if (n == 0)
                {
                    throw new EndOfStreamException("Unexpected end of GOB data file.");
                }

                read += n;
            }
        };
    }

    /// <summary>Chunk reader over <c>.gob</c> bytes already in memory (nested opens).</summary>
    public static GobDataReader CreateReader(byte[] data)
    {
        return (offset, destination) =>
        {
            if (offset < 0 || destination.Length > data.LongLength - offset)
            {
                throw new InvalidDataException(
                    $"GOB chunk range [{offset}, {offset + destination.Length}) is outside the " +
                    $"{data.LongLength}-byte data file.");
            }

            data.AsSpan((int)offset, destination.Length).CopyTo(destination);
        };
    }
}
