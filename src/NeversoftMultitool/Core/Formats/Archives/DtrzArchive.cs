using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Files;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     Reads the DTRZ method-8 variant in N-Gage THPS. Each member has a fixed
///     gzip header and raw DEFLATE data, with no gzip CRC/size trailer.
/// </summary>
public static class DtrzArchive
{
    private const int MaxStringBytes = 4096;
    private const long MaxMemberBytes = 256L * 1024 * 1024;
    private const long MaxTotalBytes = 1024L * 1024 * 1024;
    private static readonly IReadOnlyList<IReadOnlyList<string>> MemberRetirementStages =
    [
        [StreamingMediaProcess.RetirementDataKey],
        ["SeekableInputSnapshot.InputRetirement"]
    ];
    private static ReadOnlySpan<byte> MemberHeader => [0x1f, 0x8b, 8, 0, 0, 0, 0, 0, 0, 0x0b];

    public static bool IsArchive(string path)
    {
        try
        {
            _ = GetFileList(path);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                       or ArgumentException)
        {
            return false;
        }
    }

    public static bool IsArchive(ReadOnlySpan<byte> data)
    {
        if (data.Length < 9 || !data[..4].SequenceEqual("DTRZ"u8))
        {
            return false;
        }

        try
        {
            _ = GetFileList(data.ToArray());
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return false;
        }
    }

    public static List<ArchiveEntry> GetFileList(string path)
    {
        using var stream = File.OpenRead(path);
        return ReadEntries(stream);
    }

    public static List<ArchiveEntry> GetFileList(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var stream = new MemoryStream(data, false);
        return ReadEntries(stream);
    }

    /// <summary>Lists the existing DTRZ directory and member headers through a borrowed independent cursor.</summary>
    /// <param name="stream">Readable, seekable source retained and exclusively accessed by the caller until return.</param>
    /// <returns>The original ordered paths, raw DEFLATE offsets, stored extents and declared decoded sizes.</returns>
    /// <exception cref="ArgumentNullException">The borrowed source is null.</exception>
    /// <exception cref="ArgumentException">The source cannot read or seek, or its extent changes during range admission.</exception>
    /// <exception cref="NotSupportedException">The source cannot report its complete extent.</exception>
    /// <exception cref="InvalidDataException">The existing directory, attributes, bounds or fixed member headers are invalid or truncated.</exception>
    /// <exception cref="IOException">The original source fails an extent, directory or member-header read.</exception>
    /// <remarks>Reads begin at offset zero and preserve the caller's position and lifetime, including on failure.
    /// The original stream grammar and metadata-only admission are reused without copying the container.</remarks>
    internal static List<ArchiveEntry> GetFileList(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var input = new BorrowedReadOnlyRangeStream(stream, 0, stream.Length);
        return ReadEntries(input);
    }

    /// <summary>Extracts bounded, completely validated DTRZ members from one owned physical source.</summary>
    /// <param name="path">The original physical input, opened once and retired after all dependent work.</param>
    /// <param name="outputDir">The existing extraction root whose member paths are preflighted before decoding.</param>
    /// <param name="callback">The existing completed-member callback, invoked only after publication and snapshot retirement.</param>
    /// <param name="token">Cancels opening, complete member validation and output publication.</param>
    /// <exception cref="InvalidDataException">The original directory, path, method or exact decoded extent is invalid.</exception>
    /// <exception cref="IOException">Input, private storage, publication or owned-resource retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled before a member publishes.</exception>
    /// <remarks>Previously completed outputs remain on later failure. Marked retirement retains the original cursor
    /// behind decoder, writer, stage and snapshot prerequisites instead of closing it prematurely.</remarks>
    public static void ExtractFiles(string path, string outputDir,
        Action<int, int>? callback = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var stream = File.OpenRead(path);
        var sourceOwner = new MediaInputOwner(stream);
        Exception? failure = null;
        try
        {
            ExtractFiles(stream, path, outputDir, callback, token);
        }
        catch (Exception error)
        {
            failure = error;
        }
        failure = CompleteRetirement(sourceOwner, failure, "DtrzArchive.SourceCleanupFailure");
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <summary>Extracts from a borrowed zero-based cursor using Shared ranges, generated snapshots and stage writers.</summary>
    /// <param name="stream">The readable, seekable original cursor, retained and eventually retired by its caller.</param>
    /// <param name="inputPath">The original input identity used for naming and physical-source alias protection.</param>
    /// <param name="outputDir">The existing planned extraction root.</param>
    /// <param name="callback">The original callback after each complete member's publication and retirement.</param>
    /// <param name="token">The unchanged validation and extraction token.</param>
    /// <exception cref="ArgumentNullException">The borrowed stream is null.</exception>
    /// <exception cref="ArgumentException">The cursor cannot be read and sought.</exception>
    /// <exception cref="InvalidDataException">The original format, path or decoded-size admission fails.</exception>
    /// <exception cref="IOException">Input, snapshot, output or retained retirement fails.</exception>
    /// <exception cref="OperationCanceledException">Extraction is canceled.</exception>
    /// <remarks>The caller keeps its source lease behind any owner carried by a failed extraction. Each member
    /// completes exact-length validation before its destination parent is created. Memory is bounded by decoder
    /// workspace and fixed 64 KiB buffers; the Shared snapshot owns temporary disk proportional to one member.</remarks>
    internal static void ExtractFiles(Stream stream, string inputPath, string outputDir,
        Action<int, int>? callback = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("DTRZ input must be readable and seekable.", nameof(stream));
        }
        stream.Position = 0;
        var entries = ReadEntries(stream);
        var extractionRoot = ArchiveExtractionPath.GetContainedPath(
            Path.GetFullPath(outputDir), ArchiveNaming.GetExtractionStem(inputPath), "DTRZ extraction directory");
        var exportPaths = new string[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            exportPaths[i] = ArchiveExtractionPath.GetContainedPath(extractionRoot, entries[i].FullName, "DTRZ entry");
        }

        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            SeekableInputSnapshot captured;
            try
            {
                captured = SeekableInputSnapshot.CreateGenerated(
                    (output, copyToken) => CopyDecodedMember(stream, entries[i], output, copyToken), entries[i].Size, token);
            }
            catch (Exception preparationFailure)
            {
                var pending = AssetInputRetirement.GetRetirement(preparationFailure,
                    "DtrzArchive.MemberInputRetirement", MemberRetirementStages, []);
                if (pending is not null)
                {
                    preparationFailure.Data[StreamingMediaProcess.RetirementDataKey] = pending;
                }
                throw;
            }
            var snapshotOwner = new MediaInputOwner(new ExploreArchiveOwner(captured));
            Exception? failure = null;
            try
            {
                TransactionalOutputFile.WriteTransactionallyOwned(exportPaths[i], [inputPath], stage =>
                    MediaOutputFileWriter.Write(stage, output =>
                    {
                        using var input = new BorrowedReadOnlyRangeStream(captured.Stream, 0, captured.Length, token);
                        input.CopyTo(output, 64 * 1024);
                    }, cleanupFailureDataKey: "DtrzArchive.OutputCleanupFailure", cancellationToken: token),
                    temporaryExtension: ".bin", cancellationToken: token);
            }
            catch (Exception error)
            {
                failure = error;
            }
            failure = CompleteRetirement(snapshotOwner, failure, "SeekableInputSnapshot.InputCleanupFailure");
            if (failure is not null)
            {
                ExceptionDispatchInfo.Capture(failure).Throw();
            }
            callback?.Invoke(i + 1, entries.Count);
        }
    }

    /// <summary>Validates one trailerless member's exact decoded extent into Shared's private snapshot producer.</summary>
    /// <param name="source">The borrowed original archive cursor.</param>
    /// <param name="entry">The unchanged validated encoded range and decoded declaration.</param>
    /// <param name="output">The Shared-owned bounded snapshot destination, left open.</param>
    /// <param name="token">Checked around each at most 64 KiB read and write and final EOF validation.</param>
    /// <exception cref="InvalidDataException">The member decodes shorter or longer than its original declaration.</exception>
    /// <exception cref="IOException">Original source, decoder, snapshot write or decoder retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    private static void CopyDecodedMember(Stream source, ArchiveEntry entry, Stream output, CancellationToken token)
    {
        var input = new BorrowedReadOnlyRangeStream(source, entry.Offset, entry.CompressedSize, token);
        DeflateStream? decoder = null;
        Exception? failure = null;
        try
        {
            var buffer = new byte[64 * 1024];
            for (long remainingEncoded = entry.CompressedSize; remainingEncoded > 0;)
            {
                token.ThrowIfCancellationRequested();
                var count = (int)Math.Min(remainingEncoded, buffer.Length);
                input.ReadExactly(buffer.AsSpan(0, count));
                token.ThrowIfCancellationRequested();
                remainingEncoded -= count;
            }
            input.Position = 0;
            decoder = new DeflateStream(input, CompressionMode.Decompress, leaveOpen: true);
            var remaining = entry.Size;
            while (remaining > 0)
            {
                token.ThrowIfCancellationRequested();
                var read = decoder.Read(buffer.AsSpan(0, (int)Math.Min(remaining, buffer.Length)));
                token.ThrowIfCancellationRequested();
                if (read == 0)
                {
                    throw Invalid($"entry '{entry.Name}' decoded shorter than declared");
                }
                output.Write(buffer.AsSpan(0, read));
                token.ThrowIfCancellationRequested();
                remaining -= read;
            }
            token.ThrowIfCancellationRequested();
            if (decoder.ReadByte() != -1)
            {
                throw Invalid($"entry '{entry.Name}' decoded longer than declared");
            }
            token.ThrowIfCancellationRequested();
        }
        catch (Exception error)
        {
            failure = error;
        }
        var retirement = decoder is null
            ? new MediaInputOwner(new ExploreArchiveOwner(input))
            : new MediaInputOwner(decoder, new ExploreArchiveOwner(input));
        failure = CompleteRetirement(retirement, failure, "DtrzArchive.DecoderCleanupFailure");
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <summary>Uses the existing Shared retryable owner to retire one stage or append it after a pending prerequisite.</summary>
    /// <param name="owner">The exact existing ordered owner; no individual resource is retried separately.</param>
    /// <param name="failure">The original operation failure, preserved when independent cleanup also fails.</param>
    /// <param name="cleanupKey">The existing resource-specific diagnostic key for independent cleanup failure.</param>
    /// <returns>The unchanged primary failure with complete retirement ownership, or null after successful retirement.</returns>
    private static Exception? CompleteRetirement(MediaInputOwner owner, Exception? failure, string cleanupKey)
    {
        if (failure?.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable upstream)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = new MediaInputOwner(upstream, owner);
            return failure;
        }
        try
        {
            RetireAsync(owner).GetAwaiter().GetResult();
        }
        catch (Exception cleanup)
        {
            if (failure is null)
            {
                failure = cleanup;
            }
            else
            {
                failure.Data[cleanupKey] = cleanup;
            }
            failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        }
        return failure;
    }

    /// <summary>Awaits one fresh Shared owner-retirement attempt without consuming its ValueTask more than once.</summary>
    /// <param name="owner">The exact ordered resource owner.</param>
    /// <returns>Completion after that attempt or its original retryable retirement failure.</returns>
    private static async Task RetireAsync(MediaInputOwner owner) => await owner.DisposeAsync().ConfigureAwait(false);

    private static List<ArchiveEntry> ReadEntries(Stream stream)
    {
        try
        {
            using var reader = new BinaryReader(stream, Encoding.ASCII, true);
            if (stream.Length < 9 || reader.ReadUInt32() != 0x5a525444)
            {
                throw Invalid("missing DTRZ header");
            }

            var fileCount = reader.ReadUInt16();
            var folderCount = reader.ReadUInt16();
            if (fileCount == 0 || folderCount == 0 || reader.ReadByte() != 0 ||
                13L + fileCount * 23L + (folderCount - 1) > stream.Length)
            {
                throw Invalid("invalid counts or root folder marker");
            }

            var names = new string[fileCount];
            for (var i = 0; i < fileCount; i++)
            {
                names[i] = ReadPath(reader);
            }

            var folders = new string[folderCount];
            folders[0] = "";
            for (var i = 1; i < folderCount; i++)
            {
                folders[i] = ReadPath(reader);
            }

            if (stream.Position > 16 * 1024 * 1024 ||
                stream.Length - stream.Position < fileCount * 22L + 4)
            {
                throw Invalid("directory strings or tables exceed bounds");
            }

            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < fileCount; i++)
            {
                var folder = reader.ReadUInt16();
                var index = reader.ReadUInt16();
                var flags = reader.ReadUInt16();
                if (folder >= folderCount || index != i || flags != ushort.MaxValue)
                {
                    throw Invalid($"unsupported attributes at entry {i}");
                }

                names[i] = folder == 0 ? names[i] : folders[folder] + "/" + names[i];
                if (!seenNames.Add(names[i]))
                {
                    throw Invalid($"entry {i} repeats a filename");
                }
            }

            if (reader.ReadUInt16() != 1 || reader.ReadUInt16() != fileCount)
            {
                throw Invalid("unsupported location table header");
            }

            var dataStart = stream.Position + fileCount * 16L;
            var offsets = new long[fileCount + 1];
            offsets[^1] = stream.Length;
            var sizes = new uint[fileCount];
            long totalSize = 0;
            for (var i = 0; i < fileCount; i++)
            {
                offsets[i] = reader.ReadUInt32();
                sizes[i] = reader.ReadUInt32();
                var secondSize = reader.ReadUInt32();
                var method = reader.ReadUInt32();
                if (sizes[i] != secondSize || method != 8 || sizes[i] > MaxMemberBytes ||
                    (totalSize += sizes[i]) > MaxTotalBytes)
                {
                    throw Invalid($"unsupported size or compression at entry {i}");
                }
            }

            if (offsets[0] != dataStart)
            {
                throw Invalid("first payload does not follow the directory");
            }

            var entries = new List<ArchiveEntry>(fileCount);
            Span<byte> header = stackalloc byte[10];
            for (var i = 0; i < fileCount; i++)
            {
                var encodedSize = offsets[i + 1] - offsets[i];
                if (offsets[i] < dataStart || offsets[i + 1] > stream.Length ||
                    encodedSize <= MemberHeader.Length || encodedSize > MaxMemberBytes)
                {
                    throw Invalid($"entry {i} has an invalid payload range");
                }

                stream.Position = offsets[i];
                stream.ReadExactly(header);
                if (!header.SequenceEqual(MemberHeader))
                {
                    throw Invalid($"entry {i} has an unsupported member header");
                }

                var separator = names[i].LastIndexOf('/');
                entries.Add(new ArchiveEntry
                {
                    Name = names[i][(separator + 1)..],
                    Directory = separator >= 0 ? names[i][..separator] : "",
                    Offset = offsets[i] + MemberHeader.Length,
                    Size = sizes[i],
                    CompressedSize = encodedSize - MemberHeader.Length,
                    IsCompressed = true
                });
            }

            return entries;
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("Invalid DTRZ archive: truncated directory or member header", ex);
        }
    }

    private static string ReadPath(BinaryReader reader)
    {
        var bytes = new List<byte>();
        while (bytes.Count < MaxStringBytes)
        {
            if (reader.BaseStream.Position >= 16 * 1024 * 1024)
            {
                throw Invalid("directory strings exceed metadata bounds");
            }

            var value = reader.ReadByte();
            if (value == 0)
            {
                var path = Encoding.ASCII.GetString(bytes.ToArray()).Replace('\\', '/');
                if (path.Length == 0 || path.Split('/').Any(component => component is "" or "." or ".." ||
                                                                         component.IndexOfAny([
                                                                             ':', '*', '?', '"', '<', '>', '|'
                                                                         ]) >= 0))
                {
                    throw Invalid("unsafe directory path");
                }

                return path;
            }

            if (value is < 32 or > 126)
            {
                throw Invalid("non-ASCII directory path");
            }

            bytes.Add(value);
        }

        throw Invalid("unterminated or excessive directory path");
    }

    private static InvalidDataException Invalid(string reason)
    {
        return new InvalidDataException($"Invalid DTRZ archive: {reason}");
    }
}
