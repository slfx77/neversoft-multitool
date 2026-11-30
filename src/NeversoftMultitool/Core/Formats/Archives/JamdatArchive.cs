using System.Buffers.Binary;
using System.Globalization;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Files;
using Slfx77.Multitool.Media.Processes;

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

    /// <summary>Probes numbered JAMDAT chunks through bounded metadata reads without joining payloads.</summary>
    /// <param name="path">The candidate game.0 naming path.</param>
    /// <returns>False for ordinary naming, format and input failures; true after complete table and input retirement.</returns>
    /// <remarks>Errors carrying pending retirement propagate so their captured resources remain available for retry.</remarks>
    public static bool IsArchive(string path)
    {
        if (!IsFirstChunk(path))
        {
            return false;
        }

        try
        {
            _ = GetFileList(path);
            return true;
        }
        catch (Exception ex) when (ex.Data[StreamingMediaProcess.RetirementDataKey] is not IAsyncDisposable &&
                                   (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException))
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

    /// <summary>Lists a physical bundle through the existing retained owner without joining its payloads.</summary>
    /// <param name="path">The original game.0 path and numeric companion-selection directory.</param>
    /// <returns>The original complete ordered descriptors after every opened input retires successfully.</returns>
    /// <remarks>Probing uses this same bounded metadata route. A failed retirement remains attached to the
    /// original exception and must finish before the same captured companions and primary can close.</remarks>
    public static List<ArchiveEntry> GetFileList(string path)
    {
        if (!IsFirstChunk(path))
        {
            throw new InvalidDataException("A JAMDAT bundle must be opened through game.0.");
        }
        var input = RetainedArchiveInput.Open(path, ArchiveExtractionFormat.Jamdat);
        var owner = new MediaInputOwner(input);
        List<ArchiveEntry> entries;
        try
        {
            if (!input.TryLoadListing(CancellationToken.None))
            {
                throw new InvalidDataException("A JAMDAT bundle must be opened through game.0.");
            }
            entries = input.Entries.ToList();
        }
        catch (Exception failure)
        {
            RetireFailedPathInput(failure, owner, "JamdatArchive.Listing");
            throw;
        }
        RetirePathInput(owner);
        return entries;
    }

    public static List<ArchiveEntry> GetFileList(byte[] data)
    {
        return Parse(data);
    }

    /// <summary>Lists exact captured chunks without joining their unparsed member payloads.</summary>
    /// <param name="capturedChunks">Original numeric chunk streams, borrowed and left open.</param>
    /// <param name="token">Cancels header, extent, table and member-descriptor admission.</param>
    /// <returns>The unchanged complete ordered member table in joined-stream coordinates.</returns>
    /// <remarks>Every chunk extent is validated before the table is read. At most 131087 bytes are read,
    /// including the constructor's repeated eight-byte header and 131068 offset bytes. Payload I/O failures
    /// are observed when their members are copied.</remarks>
    internal static List<ArchiveEntry> GetFileList(IReadOnlyList<Stream> capturedChunks, CancellationToken token = default)
    {
        using var input = new JamdatChunkReadStream(capturedChunks, token);
        return GetFileList(input, token);
    }

    /// <summary>Reads the complete original JAMDAT table from bounded joined coordinates without payload buffering.</summary>
    /// <param name="stream">Readable, seekable original coordinates retained and serialized by the caller.</param>
    /// <param name="token">Cancels each bounded metadata read and descriptor validation.</param>
    /// <returns>The same names, offsets and sizes as the byte-array grammar.</returns>
    /// <remarks>The caller's logical position and original chunk positions are preserved. Physical chunk
    /// validation belongs to <see cref="JamdatChunkReadStream"/> before this table reader is used.</remarks>
    internal static List<ArchiveEntry> GetFileList(Stream stream, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(stream);
        using var input = new BorrowedReadOnlyRangeStream(stream, 0, stream.Length, token);
        if (input.Length < 8)
        {
            throw new InvalidDataException("JAMDAT stream header is truncated.");
        }
        Span<byte> header = stackalloc byte[8];
        input.ReadExactly(header);
        var (_, totalLength) = ReadHeader(header);
        if (totalLength != input.Length)
        {
            throw new InvalidDataException("JAMDAT total length does not match the joined stream.");
        }
        Span<byte> encodedCount = stackalloc byte[3];
        input.ReadExactly(encodedCount);
        var cursor = 0;
        var count = ReadCount(encodedCount, ref cursor);
        if (count > (totalLength - 8 - cursor) / 4)
        {
            throw new InvalidDataException("Invalid JAMDAT member count.");
        }
        var tableEnd = 8 + cursor + 4 * count;
        var table = new byte[4 * count];
        input.Position = 8 + cursor;
        input.ReadExactly(table);
        return ParseEntries(table, tableEnd, totalLength, token);
    }

    /// <summary>Checks every original numeric extent before exposing the format's joined coordinates.</summary>
    /// <param name="capturedChunks">The exact bounded, numeric chunk sequence.</param>
    /// <param name="token">Cancels header admission and each extent check.</param>
    /// <returns>The validated chunk stride and total joined length.</returns>
    /// <remarks>Only the eight-byte header is read; no original position is changed or source disposed.</remarks>
    internal static (int ChunkSize, int TotalLength) ValidateCapturedChunks(IReadOnlyList<Stream> capturedChunks,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(capturedChunks);
        token.ThrowIfCancellationRequested();
        if (capturedChunks.Count is 0 or > 16384)
        {
            throw new InvalidDataException("JAMDAT captured chunk count exceeds its stream bounds.");
        }
        var first = capturedChunks[0];
        ValidateChunkStream(first);
        if (first.Length < 9)
        {
            throw new InvalidDataException("JAMDAT first chunk is truncated.");
        }
        Span<byte> header = stackalloc byte[8];
        using (var input = new BorrowedReadOnlyRangeStream(first, 0, header.Length, token))
        {
            input.ReadExactly(header);
        }
        var (chunkSize, totalLength) = ReadHeader(header);
        var chunkCount = (totalLength + chunkSize - 1) / chunkSize;
        if (capturedChunks.Count != chunkCount)
        {
            throw new InvalidDataException("JAMDAT captured chunk count does not match the stream header.");
        }
        for (var index = 0; index < chunkCount; index++)
        {
            token.ThrowIfCancellationRequested();
            var chunk = capturedChunks[index];
            ValidateChunkStream(chunk);
            if (chunk.Length != Math.Min(chunkSize, totalLength - index * chunkSize))
            {
                throw new InvalidDataException($"Missing or incorrectly sized JAMDAT companion game.{index}.");
            }
        }
        token.ThrowIfCancellationRequested();
        return (chunkSize, totalLength);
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
            var index = GetChunkIndex(name, chunkCount);
            if (index < 0)
            {
                continue;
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

    /// <summary>Reads one verified member from captured chunks without allocating the complete joined bundle.</summary>
    /// <param name="path">The original game.0 path and numeric companion directory.</param>
    /// <param name="entry">An exact uncompressed member descriptor, including its original name and extent.</param>
    /// <returns>An independently owned array containing only the requested member.</returns>
    /// <remarks>The complete original table is validated before matching the descriptor. Original chunk handles
    /// retire through the same existing owner on success or failure; failed retirement remains available for retry.</remarks>
    public static byte[] ReadEntry(string path, ArchiveEntry entry)
    {
        if (!IsFirstChunk(path))
        {
            throw new InvalidDataException("A JAMDAT bundle must be opened through game.0.");
        }
        var archive = FileArchiveFileSystem.OpenJamdatWithListing(path);
        var owner = new MediaInputOwner(new ExploreArchiveOwner(archive));
        byte[] bytes;
        try
        {
            var selected = archive.Entries.FirstOrDefault(candidate => candidate.Offset == entry.Offset &&
                candidate.Size == entry.Size && candidate.FullName == entry.FullName &&
                !entry.IsCompressed && entry.CompressedSize == candidate.CompressedSize);
            if (selected is null)
            {
                throw new InvalidDataException("The entry does not belong to this JAMDAT bundle.");
            }
            bytes = archive.ReadEntry(selected);
        }
        catch (Exception failure)
        {
            RetireFailedPathInput(failure, owner, "JamdatArchive.MemberRead");
            throw;
        }
        RetirePathInput(owner);
        return bytes;
    }

    /// <summary>Extracts a physical bundle through the existing retained input and independently owned job lease.</summary>
    /// <param name="path">The original game.0 naming path and numeric companion directory.</param>
    /// <param name="outputDir">The unchanged extraction destination.</param>
    /// <param name="onFileExtracted">The existing callback after each completely published member.</param>
    /// <param name="token">Cancels original input admission, complete table validation and bounded member copies.</param>
    /// <remarks>Earlier completed members survive failure; an incomplete current member is unpublished.
    /// Failed output retirement remains ahead of the lease, captured companions and primary.</remarks>
    public static void ExtractFiles(string path, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!IsFirstChunk(path))
        {
            throw new InvalidDataException("A JAMDAT bundle must be opened through game.0.");
        }
        var input = RetainedArchiveInput.Open(path, ArchiveExtractionFormat.Jamdat, token);
        var owner = new MediaInputOwner(input);
        try
        {
            if (!input.TryLoadListing(token))
            {
                throw new InvalidDataException("A JAMDAT bundle must be opened through game.0.");
            }
            var lease = input.AcquireExtractionLease();
            owner = new MediaInputOwner(lease, owner);
            lease.Extract(outputDir, onFileExtracted, token);
        }
        catch (Exception failure)
        {
            RetireFailedPathInput(failure, owner, "JamdatArchive.Extraction");
            throw;
        }
        RetirePathInput(owner);
    }

    /// <summary>Preserves a path operation's original failure and retained input's already captured prerequisites.</summary>
    /// <param name="failure">The fully observed retained listing or extraction failure.</param>
    /// <param name="owner">The exact owner containing the retained input and any admitted extraction lease.</param>
    /// <param name="prefix">The stable facade-specific cleanup diagnostic prefix.</param>
    /// <remarks>The retained input already owns marked upstream work. Replacing that marker with the complete
    /// owner avoids separately projecting and retiring the same raw prerequisite twice.</remarks>
    private static void RetireFailedPathInput(Exception failure, MediaInputOwner owner, string prefix)
    {
        if (failure.Data["RetainedArchiveInput.JamdatRetirement"] is IAsyncDisposable)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
            AssetInputRetirement.RetireFailedAdmission(failure, [], prefix);
        }
        else
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [owner], prefix);
        }
    }

    /// <summary>Completes one normal path-owner retirement attempt and retains it if cleanup fails.</summary>
    /// <param name="owner">The exact facade owner; completed stages remain recorded by Shared.</param>
    /// <remarks>Runs outside the operation catch so a failed close is not immediately retried.</remarks>
    private static void RetirePathInput(MediaInputOwner owner)
    {
        try
        {
            AssetInputRetirement.RetireOwner(owner);
        }
        catch (Exception failure)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
            throw;
        }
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

    /// <summary>Extracts exact captured numeric chunks without a joined archive or member array.</summary>
    /// <param name="capturedChunks">Original numeric streams borrowed from the enclosing retained owner.</param>
    /// <param name="outputDir">The unchanged extraction destination.</param>
    /// <param name="onFileExtracted">The callback after each successfully published and retired member.</param>
    /// <param name="token">Cancels full table admission, destination preflight and bounded member copies.</param>
    internal static void ExtractFiles(IReadOnlyList<Stream> capturedChunks, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        using var input = new JamdatChunkReadStream(capturedChunks, token);
        ExtractFiles(input, outputDir, onFileExtracted, token);
    }

    /// <summary>Publishes complete members from retained joined coordinates using Shared ranges and stage writers.</summary>
    /// <param name="stream">Original readable, seekable coordinates retained through all failed output retirement.</param>
    /// <param name="outputDir">The unchanged extraction destination.</param>
    /// <param name="onFileExtracted">The existing completed-member callback, after writer and stage retirement.</param>
    /// <param name="token">Cancels validation, output admission and every bounded source read.</param>
    /// <remarks>The complete member table and all contained destinations pass before any output is created.
    /// Copy memory is fixed at 16 KiB, in addition to bounded metadata. Earlier completed members survive a
    /// later failure; a failed current member remains unpublished and any prior destination remains intact.
    /// Pending Shared output retirement is carried by its existing exception marker ahead of source release.</remarks>
    internal static void ExtractFiles(Stream stream, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        var entries = GetFileList(stream, token);
        var root = ArchiveExtractionPath.GetContainedPath(Path.GetFullPath(outputDir), "game", "JAMDAT bundle");
        var destinations = new string[entries.Count];
        for (var index = 0; index < entries.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            destinations[index] = ArchiveExtractionPath.GetContainedPath(root, entries[index].FullName, "JAMDAT member");
        }
        for (var index = 0; index < entries.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(root);
            var entry = entries[index];
            TransactionalOutputFile.WriteTransactionallyOwned(destinations[index], [], stage =>
                MediaOutputFileWriter.Write(stage, output =>
                {
                    using var input = new BorrowedReadOnlyRangeStream(stream, entry.Offset, entry.Size, token);
                    input.CopyTo(output, 16384);
                }, cleanupFailureDataKey: "JamdatArchive.OutputCleanupFailure", cancellationToken: token),
                temporaryExtension: ".bin", cancellationToken: token);
            onFileExtracted?.Invoke(index + 1, entries.Count);
        }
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
        return ParseEntries(data.Slice(cursor, 4 * count), tableEnd, totalLength, CancellationToken.None);
    }

    /// <summary>Applies the original offset grammar and numeric naming to either metadata representation.</summary>
    /// <param name="table">The exact count-times-four offset bytes, excluding header and encoded count.</param>
    /// <param name="tableEnd">The original joined payload start.</param><param name="totalLength">The admitted joined extent.</param>
    /// <param name="token">Cancels each offset and descriptor admission.</param>
    /// <returns>The complete ordered nonempty members, with the final extent implied by the original header.</returns>
    private static List<ArchiveEntry> ParseEntries(ReadOnlySpan<byte> table, int tableEnd, int totalLength,
        CancellationToken token)
    {
        var count = table.Length / 4;
        var offsets = new int[count + 1];
        offsets[count] = totalLength;
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            offsets[i] = BinaryPrimitives.ReadInt32BigEndian(table.Slice(4 * i, 4));
            if (offsets[i] < tableEnd || offsets[i] >= totalLength ||
                (i == 0 && offsets[i] != tableEnd) || (i > 0 && offsets[i] <= offsets[i - 1]))
            {
                throw new InvalidDataException("Invalid JAMDAT member offset table.");
            }
        }

        var entries = new List<ArchiveEntry>(count);
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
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

    internal static (int ChunkSize, int TotalLength) ReadHeader(ReadOnlySpan<byte> data)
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

    /// <summary>Returns the canonical numeric index, ignores unrelated names and rejects aliases or extra chunks.</summary>
    internal static int GetChunkIndex(string name, int chunkCount)
    {
        if (!name.StartsWith("game.", StringComparison.OrdinalIgnoreCase))
            return -1;
        var suffix = name.AsSpan(5);
        if (suffix.IsEmpty || !ContainsOnlyDigits(suffix))
            return -1;
        if (!int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
            index >= chunkCount || !suffix.SequenceEqual(index.ToString(CultureInfo.InvariantCulture).AsSpan()))
            throw new InvalidDataException($"Unexpected JAMDAT companion '{name}'.");
        return index;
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
