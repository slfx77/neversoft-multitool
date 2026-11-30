using System.Buffers;
using System.IO.Compression;
using System.IO.Hashing;
using System.Runtime.ExceptionServices;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     Java/J2ME packages read through their ZIP central directory, including data descriptors.
///     QTex's deliberately tolerant local-header reader remains separate. Entry offsets here
///     are central-directory ordinals, not byte ranges; reads must use this reader.
/// </summary>
public static class JarArchive
{
    private const int MaximumEntryBytes = 64 * 1024 * 1024;
    private const long MaximumExpandedBytes = 512L * 1024 * 1024;
    private const int MaximumEntries = 100_000;
    private const int EntryBufferBytes = 64 * 1024;
    private static readonly IReadOnlyList<IReadOnlyList<string>> MemberRetirementStages =
        [[StagedStreamExport.OutputRetirementDataKey], [StreamingMediaProcess.RetirementDataKey],
            ["SeekableInputSnapshot.InputRetirement"]];

    public static bool IsJar(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            return GetFileList(archive).Count > 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
                                       or NotSupportedException)
        {
            return false;
        }
    }

    public static bool IsJar(byte[] data)
    {
        try
        {
            using var stream = new MemoryStream(data, false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            return GetFileList(archive).Count > 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
                                       or NotSupportedException)
        {
            return false;
        }
    }

    public static List<ArchiveEntry> GetFileList(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        return GetFileList(archive);
    }

    /// <summary>Lists central-directory occurrences from the original exclusively borrowed archive cursor.</summary>
    /// <param name="source">Readable, seekable archive starting at absolute zero; remains open after listing.</param>
    /// <param name="token">Cancels before parsing and before publishing the completed listing.</param>
    /// <returns>The original ordered descriptors, including their central-directory ordinals and CRC values.</returns>
    /// <remarks>The caller serializes access. This operation repositions the cursor; its final position is unspecified.</remarks>
    internal static List<ArchiveEntry> GetFileList(Stream source, CancellationToken token = default)
    {
        using var archive = OpenBorrowedArchive(source, token);
        var entries = GetFileList(archive);
        token.ThrowIfCancellationRequested();
        return entries;
    }

    internal static List<ArchiveEntry> GetFileList(ZipArchive archive)
    {
        if (archive.Entries.Count > MaximumEntries)
        {
            throw new InvalidDataException("JAR exceeds the 100,000 entry limit.");
        }

        var paths = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        List<ArchiveEntry> result = [];
        long expanded = 0;
        for (var index = 0; index < archive.Entries.Count; index++)
        {
            var entry = archive.Entries[index];
            if (entry.Length > MaximumEntryBytes || entry.Length > MaximumExpandedBytes - expanded)
            {
                throw new InvalidDataException("JAR exceeds the 64 MiB member or 512 MiB expansion limit.");
            }

            expanded += entry.Length;
            var path = entry.FullName.Replace('\\', '/');
            var directory = path.EndsWith('/');
            if (directory)
            {
                path = path[..^1];
            }

            ValidateName(path);
            var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixType is not (0 or 0x8000 or 0x4000) ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException($"JAR contains a special filesystem entry: {path}");
            }

            if (directory && entry.Length != 0)
            {
                throw new InvalidDataException($"JAR directory contains data: {path}");
            }

            if (!paths.TryAdd(path, directory))
            {
                throw new InvalidDataException($"Duplicate JAR destination: {path}");
            }

            if (directory)
            {
                continue;
            }

            var slash = path.LastIndexOf('/');
            result.Add(new ArchiveEntry
            {
                Name = path[(slash + 1)..],
                Directory = slash < 0 ? "" : path[..slash],
                Offset = index,
                Size = entry.Length,
                CompressedSize = entry.CompressedLength,
                Crc = entry.Crc32
            });
        }

        foreach (var path in paths.Keys)
        {
            for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
            {
                if (paths.TryGetValue(path[..slash], out var isDirectory) && !isDirectory)
                {
                    throw new InvalidDataException($"JAR file is also used as a directory: {path[..slash]}");
                }
            }
        }

        if (!paths.TryGetValue("META-INF/MANIFEST.MF", out var manifestDirectory) || manifestDirectory)
        {
            throw new InvalidDataException("JAR has no META-INF/MANIFEST.MF file.");
        }

        return result;
    }

    /// <summary>Reads a validated central-directory member into the original independent byte-array result.</summary>
    /// <param name="archive">The caller-owned package, with access serialized by its filesystem when shared.</param>
    /// <param name="entry">The original member ordinal, path, size and CRC declaration.</param>
    /// <param name="token">Cancels bounded delivery without disposing the archive.</param>
    /// <returns>A fresh array containing the exact validated member bytes.</returns>
    /// <exception cref="InvalidDataException">Member identity, size, complete extent or CRC is invalid.</exception>
    /// <exception cref="OperationCanceledException">Delivery is canceled with the caller's token.</exception>
    internal static byte[] ReadEntry(ZipArchive archive, ArchiveEntry entry, CancellationToken token = default)
    {
        var member = GetMember(archive, entry);
        var bytes = new byte[(int)member.Length];
        using var output = new MemoryStream(bytes, writable: true);
        CopyMember(member, entry, output, token);
        return bytes;
    }

    /// <summary>Captures validated decoded member bytes through Shared's bounded generated snapshot.</summary>
    /// <param name="archive">The borrowed package, kept alive and serialized by its existing source owner.</param>
    /// <param name="entry">The original central-directory occurrence and expected identity.</param>
    /// <param name="token">Cancels bounded decoding, writes and completed-snapshot admission.</param>
    /// <returns>The completed private snapshot whose ownership transfers to the caller.</returns>
    /// <exception cref="InvalidDataException">The original member identity, size, length or CRC validation fails.</exception>
    /// <exception cref="OperationCanceledException">Opening is canceled with the caller's token.</exception>
    /// <remarks>The package remains borrowed; the member cursor closes before return. Working memory is one
    /// rented 64 KiB buffer, fixed CRC/hash state and the ZIP decoder's external costs. Private temporary disk
    /// is O(member bytes) and deletes with its owning cursor. Shared retains any failed private-file retirement.</remarks>
    internal static SeekableInputSnapshot CaptureEntry(ZipArchive archive, ArchiveEntry entry, CancellationToken token)
    {
        var member = GetMember(archive, entry);
        return SeekableInputSnapshot.CreateGenerated(
            (output, copyToken) => CopyMember(member, entry, output, copyToken), member.Length, token);
    }

    /// <summary>Copies one original ZIP occurrence to borrowed output with the same extent and CRC checks as extraction.</summary>
    internal static void CopyEntry(ZipArchive archive, ArchiveEntry entry, Stream output, CancellationToken token) =>
        CopyMember(GetMember(archive, entry), entry, output, token);

    /// <summary>Resolves the original ordinal and validates the unchanged central-directory identity and size limit.</summary>
    /// <param name="archive">The borrowed central-directory package.</param>
    /// <param name="entry">The original ordinal, path, size and CRC declaration.</param>
    /// <returns>The borrowed member to read without acquiring another archive owner.</returns>
    /// <exception cref="InvalidDataException">The original ordinal or identity validation fails.</exception>
    private static ZipArchiveEntry GetMember(ZipArchive archive, ArchiveEntry entry)
    {
        if (entry.Offset < 0 || entry.Offset >= archive.Entries.Count)
        {
            throw new InvalidDataException("JAR member ordinal is outside the central directory.");
        }

        var member = archive.Entries[(int)entry.Offset];
        if (member.FullName.Replace('\\', '/') != entry.FullName || member.Length != entry.Size ||
            member.Crc32 != entry.Crc || member.Length > MaximumEntryBytes)
        {
            throw new InvalidDataException("JAR member does not match its central-directory entry.");
        }

        return member;
    }

    /// <summary>Copies one complete member in bounded chunks and preserves the original final-byte and CRC checks.</summary>
    /// <param name="member">The borrowed member after original central-directory admission.</param>
    /// <param name="entry">The source label used by unchanged truncation and CRC diagnostics.</param>
    /// <param name="output">The caller-owned array or generated-snapshot destination, never disposed here.</param>
    /// <param name="token">Cancels around bounded source reads and writes and before final validation.</param>
    /// <exception cref="InvalidDataException">A member is truncated, excessive or fails the original CRC check.</exception>
    /// <exception cref="OperationCanceledException">Delivery is canceled with the caller's token.</exception>
    /// <remarks>The source member cursor closes and the buffer returns on success or failure. The parent
    /// package and output owner remain borrowed. CRC values retain the original ZIP unsigned interpretation.</remarks>
    private static void CopyMember(ZipArchiveEntry member, ArchiveEntry entry, Stream output, CancellationToken token)
    {
        using var input = member.Open();
        var buffer = ArrayPool<byte>.Shared.Rent(EntryBufferBytes);
        try
        {
            var crc = new Crc32();
            long remaining = member.Length;
            while (remaining > 0)
            {
                token.ThrowIfCancellationRequested();
                var count = input.Read(buffer, 0, (int)Math.Min(EntryBufferBytes, remaining));
                if (count == 0)
                {
                    throw new InvalidDataException($"Truncated JAR member: {entry.FullName}");
                }

                token.ThrowIfCancellationRequested();
                var chunk = buffer.AsSpan(0, count);
                crc.Append(chunk);
                output.Write(chunk);
                remaining -= count;
            }

            token.ThrowIfCancellationRequested();
            if (input.ReadByte() != -1 || crc.GetCurrentHashAsUInt32() != member.Crc32)
            {
                throw new InvalidDataException($"JAR member failed length/CRC validation: {entry.FullName}");
            }

            token.ThrowIfCancellationRequested();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Validates every member before creating output, then publishes complete files through bounded Shared staging.</summary>
    /// <param name="path">The source package owned by this call until extraction finishes.</param>
    /// <param name="outputDir">The destination containing the original package-stem directory.</param>
    /// <param name="onFileExtracted">Receives the original one-based count after each complete file is published and its input retired.</param>
    /// <param name="token">Cancels validation, capture and publication without removing earlier completed files.</param>
    /// <exception cref="InvalidDataException">Package limits, member identity, length, CRC or destination validation fails.</exception>
    /// <exception cref="OperationCanceledException">Cancellation is observed before an item's publication, using the caller's token.</exception>
    /// <exception cref="IOException">Input, private storage or output publication fails.</exception>
    /// <remarks>
    /// No member-sized managed array is created. Preflight discards decoded chunks; each member is then validated into
    /// an owned private snapshot before creating its destination parent. Shared publishes by staged replacement, preserving
    /// existing final files on prepublication failure. Temporary disk is O(largest member), including its snapshot and staged
    /// output; ZIP decoding, two validation passes and copying remain external costs. Failed snapshot retirement retains its
    /// owner under SeekableInputSnapshot.InputRetirement and never replaces an earlier publication exception.
    /// A pending output/snapshot owner also retains the public facade's original ZIP source under
    /// StreamingMediaProcess.RetirementDataKey until an explicit retry succeeds.
    /// </remarks>
    public static void ExtractFiles(string path, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var archive = ZipFile.OpenRead(path);
        var owner = new MediaInputOwner(new ExploreArchiveOwner(archive));
        try
        {
            ExtractFiles(archive, path, outputDir, onFileExtracted, token);
        }
        catch (Exception failure)
        {
            var pending = AssetInputRetirement.GetRetirement(failure, "JarArchive.SourceRetirement",
                MemberRetirementStages, []);
            if (pending is not null)
            {
                failure.Data[StreamingMediaProcess.RetirementDataKey] = new MediaInputOwner(pending, owner);
            }
            else
            {
                try
                {
                    AssetInputRetirement.RetireOwner(owner);
                }
                catch (Exception cleanupFailure)
                {
                    failure.Data["JarArchive.SourceCleanupFailure"] = cleanupFailure;
                    failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
                }
            }
            throw;
        }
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

    /// <summary>Extracts from one retained original cursor through the existing complete-member validation and staging.</summary>
    /// <param name="source">Readable, seekable archive starting at absolute zero; borrowed through the final callback.</param>
    /// <param name="archivePath">Original naming path, never reopened and used only for the extraction directory stem.</param>
    /// <param name="outputDir">The destination containing the original package-stem directory.</param>
    /// <param name="onFileExtracted">Receives the original one-based count after publication and member snapshot retirement.</param>
    /// <param name="token">Cancels validation, bounded capture and publication without removing completed files.</param>
    /// <remarks>The caller serializes access. The source remains open with an unspecified final position. Existing
    /// limits, path/CRC checks and preflight remain unchanged. A failed member snapshot remains reachable through
    /// SeekableInputSnapshot.InputRetirement on the original exception and must retire before the source owner.</remarks>
    internal static void ExtractFiles(Stream source, string archivePath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        using var archive = OpenBorrowedArchive(source, token);
        ExtractFiles(archive, archivePath, outputDir, onFileExtracted, token);
    }

    /// <summary>Runs the unchanged JAR preflight and complete-file publication against a caller-owned ZIP view.</summary>
    /// <param name="archive">The borrowed central-directory archive, alive through every callback.</param>
    /// <param name="path">The original naming path used only for the extraction stem.</param>
    /// <param name="outputDir">The original caller-selected destination.</param>
    /// <param name="onFileExtracted">The original completed-member progress callback.</param>
    /// <param name="token">The original validation and publication cancellation token.</param>
    private static void ExtractFiles(ZipArchive archive, string path, string outputDir,
        Action<int, int>? onFileExtracted, CancellationToken token)
    {
        var entries = GetFileList(archive);
        var root = ArchiveExtractionPath.GetContainedPath(outputDir, ArchiveNaming.GetExtractionStem(path), "JAR");
        var destinations = entries.Select(entry =>
            ArchiveExtractionPath.GetContainedPath(root, entry.FullName, "JAR member")).ToArray();
        // Prove every member readable before creating a tree that the recursive unpacker
        // could mistake for a completed extraction on a later run.
        for (var index = 0; index < entries.Count; index++)
        {
            RejectReparseTraversal(destinations[index]);
            CopyMember(GetMember(archive, entries[index]), entries[index], Stream.Null, token);
        }

        for (var index = 0; index < entries.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            RejectReparseTraversal(destinations[index]);
            var captured = CaptureEntry(archive, entries[index], token);
            Exception? failure = null;
            try
            {
                var destination = destinations[index];
                StagedStreamExport.WriteAsync(captured.Stream, destination, captured.Length, overwrite: true,
                    validateBeforePublish: () => RejectReparseTraversal(destination), cancellationToken: token)
                    .GetAwaiter().GetResult();
            }
            catch (Exception error)
            {
                failure = error;
            }
            failure = RetireMemberSnapshot(captured, failure);
            if (failure is not null)
            {
                ExceptionDispatchInfo.Capture(failure).Throw();
            }
            onFileExtracted?.Invoke(index + 1, entries.Count);
        }
    }

    /// <summary>Retires a completed member snapshot only after any pending Shared output has finished.</summary>
    /// <param name="captured">The actual complete private snapshot used by this member's stage writer.</param>
    /// <param name="failure">The unchanged operation failure, or null after normal publication.</param>
    /// <returns>The original error with explicit snapshot ownership, an original close failure, or null.</returns>
    /// <remarks>Lookup never retries output cleanup. Raw output and snapshot markers remain separate so the
    /// retained caller can compose output-before-snapshot-before-source without duplicating the output owner.</remarks>
    internal static Exception? RetireMemberSnapshot(SeekableInputSnapshot captured, Exception? failure)
    {
        if (failure is not null && StagedStreamExport.GetOutputRetirement(failure) is not null)
        {
            failure.Data["SeekableInputSnapshot.InputRetirement"] = captured;
            return failure;
        }
        try
        {
            captured.Dispose();
        }
        catch (Exception cleanupFailure)
        {
            failure ??= cleanupFailure;
            failure.Data["SeekableInputSnapshot.InputCleanupFailure"] = cleanupFailure;
            failure.Data["SeekableInputSnapshot.InputRetirement"] = captured;
        }
        return failure;
    }

    /// <summary>Opens only a borrowed seekable archive, preventing ZipArchive from buffering a forward-only source.</summary>
    /// <param name="source">The caller's original archive cursor, repositioned to absolute zero.</param>
    /// <param name="token">Cancels before any source positioning or archive reads.</param>
    /// <returns>A read-only ZIP view whose disposal leaves the source open.</returns>
    /// <exception cref="ArgumentException">The source is not readable and seekable.</exception>
    private static ZipArchive OpenBorrowedArchive(Stream source, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException("JAR input must be readable and seekable.", nameof(source));
        }
        source.Position = 0;
        return new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
    }

    private static void ValidateName(string path)
    {
        if (path.Split('/').Any(segment =>
                segment.Length is 0 or > 255 || segment is "." or ".." ||
                segment.EndsWith(' ') || segment.EndsWith('.') ||
                segment.Any(character => char.IsControl(character) || "<>:\"|?*".Contains(character))))
        {
            throw new InvalidDataException($"Unsafe JAR member path: {path}");
        }

        _ = ArchiveExtractionPath.GetContainedPath(Path.GetTempPath(), path, "JAR member");
    }

    private static void RejectReparseTraversal(string path)
    {
        for (var current = new FileInfo(path) as FileSystemInfo;
             current != null;
             current = current is DirectoryInfo directory ? directory.Parent : new FileInfo(current.FullName).Directory)
        {
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    $"Refusing JAR extraction through a filesystem link: {current.FullName}");
            }
        }
    }
}
