using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     Reads the uncompressed outer THSL.dat container shipped with Zodiac THPS4.
///     Payload formats, including LVC compression and KVAG audio, are left intact.
/// </summary>
public static class ZodiacArchive
{
    private static readonly IReadOnlyList<IReadOnlyList<string>> RetirementStages =
        [[StagedStreamExport.OutputRetirementDataKey], [StagedStreamExport.InputRetirementDataKey],
            [StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]];
    private const int EntrySize = 76;
    private const int MaxEntries = 4096;
    private const string InstallationPrefix = "\\PALM\\PROGRAMS\\TonyHawk-THSL\\";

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
        try
        {
            _ = ReadEntries(data, data.Length);
            return true;
        }
        catch (InvalidDataException)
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
        return ReadEntries(data, data.Length);
    }

    /// <summary>Lists the complete existing Zodiac container through an independent cursor without owning its input.</summary>
    /// <param name="stream">Readable, seekable source retained and exclusively accessed by the caller until return.</param>
    /// <returns>The original ordered relative paths, absolute payload offsets and declared sizes.</returns>
    /// <remarks>Reads begin at source offset zero and preserve the caller's position and lifetime, including on failure.
    /// Payloads remain opaque and the original long-sized source range validation is retained.</remarks>
    internal static List<ArchiveEntry> GetFileList(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var input = new BorrowedReadOnlyRangeStream(stream, 0, stream.Length);
        return ReadEntries(input);
    }

    /// <summary>Extracts the original physical Zodiac source through borrowed ranges and staged member publication.</summary>
    /// <param name="path">The original physical source, opened once and kept behind any pending output cleanup.</param>
    /// <param name="outputDir">The existing parent of the archive-stem extraction directory.</param>
    /// <param name="callback">The original completed-entry callback, invoked only after a member publishes.</param>
    /// <param name="token">Cancels admission and each original bounded copy; an accepted final read still publishes.</param>
    /// <remarks>Completed earlier outputs remain after a later failure. Failed retirement preserves the exact error
    /// and an ordered retryable owner before releasing the original source.</remarks>
    public static void ExtractFiles(string path, string outputDir,
        Action<int, int>? callback = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var stream = File.OpenRead(path);
        var sourceOwner = new MediaInputOwner(stream);
        try
        {
            ExtractFiles(stream, path, outputDir, callback, token);
        }
        catch (Exception failure)
        {
            var pending = AssetInputRetirement.GetRetirement(failure, "ZodiacArchive.SourcePrerequisites",
                RetirementStages, []);
            if (pending is not null)
            {
                failure.Data[StreamingMediaProcess.RetirementDataKey] = new MediaInputOwner(pending, sourceOwner);
            }
            else
            {
                AssetInputRetirement.RetireFailedAdmission(failure, [sourceOwner], "ZodiacArchive");
            }
            throw;
        }
        try
        {
            AssetInputRetirement.RetireOwner(sourceOwner);
        }
        catch (Exception failure)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = sourceOwner;
            throw;
        }
    }

    /// <summary>Preflights the complete original table and copies each borrowed payload into an owned sibling stage.</summary>
    /// <param name="stream">The readable, seekable original cursor; its position and lifetime remain with the caller.</param>
    /// <param name="archivePath">The unchanged naming path, also protected from output replacement.</param>
    /// <param name="outputDir">The existing extraction parent.</param>
    /// <param name="callback">The original source-order callback after successful publication, including the final entry.</param>
    /// <param name="token">The original token, checked within each 81920-byte copy as well as between entries.</param>
    /// <remarks>No archive or payload snapshot is introduced. A failed or canceled current member preserves its
    /// previous destination and earlier completed outputs. The caller retains declared output-cleanup owners
    /// before retiring this borrowed source. External in-place writes are not frozen by this retained cursor.</remarks>
    internal static void ExtractFiles(Stream stream, string archivePath, string outputDir,
        Action<int, int>? callback = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(stream);
        using var input = new BorrowedReadOnlyRangeStream(stream, 0, stream.Length);
        var entries = ReadEntries(input);
        var extractionRoot = ArchiveExtractionPath.GetContainedPath(
            Path.GetFullPath(outputDir), ArchiveNaming.GetExtractionStem(archivePath), "Zodiac extraction directory");
        var exportPaths = new string[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            exportPaths[i] =
                ArchiveExtractionPath.GetContainedPath(extractionRoot, entries[i].FullName, "Zodiac entry");
            TransactionalOutputFile.RejectSourceAliases(exportPaths[i], archivePath);
        }

        var buffer = new byte[81920];
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = entries[i];
            input.Position = entry.Offset;
            Directory.CreateDirectory(Path.GetDirectoryName(exportPaths[i])!);
            var outputPath = exportPaths[i];
            Task Publish() => StagedStreamExport.WriteGeneratedAsync(outputPath,
                (output, _) =>
                {
                    var remaining = entry.Size;
                    while (remaining > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        var length = (int)Math.Min(buffer.Length, remaining);
                        input.ReadExactly(buffer.AsSpan(0, length));
                        output.Write(buffer, 0, length);
                        remaining -= length;
                    }
                    return Task.CompletedTask;
                }, StagedStreamPublicationPolicy.Move, overwrite: true,
                validateBeforePublish: () => TransactionalOutputFile.RejectSourceAliases(outputPath, archivePath),
                // The old extractor writes an accepted final read and calls progress even if that read canceled.
                // Only the generator checks the original token at the original copy boundaries.
                cancellationToken: CancellationToken.None);
            // Shared failure retirement yields. A synchronous context/scheduler must not block its continuation.
            if (SynchronizationContext.Current is null && TaskScheduler.Current == TaskScheduler.Default)
            {
                Publish().GetAwaiter().GetResult();
            }
            else
            {
                Task.Run(Publish, CancellationToken.None).GetAwaiter().GetResult();
            }
            callback?.Invoke(i + 1, entries.Count);
        }
    }

    private static List<ArchiveEntry> ReadEntries(Stream stream)
    {
        if (stream.Length < 4)
        {
            throw Invalid("truncated count");
        }

        Span<byte> header = stackalloc byte[4];
        stream.ReadExactly(header);
        var count = ReadCount(header, stream.Length);
        var table = new byte[4 + count * EntrySize];
        header.CopyTo(table);
        stream.ReadExactly(table.AsSpan(4));
        return ReadEntries(table, stream.Length);
    }

    private static List<ArchiveEntry> ReadEntries(ReadOnlySpan<byte> data, long fileLength)
    {
        var count = ReadCount(data, fileLength);
        var tableLength = 4 + count * EntrySize;
        if (data.Length < tableLength)
        {
            throw Invalid("truncated directory");
        }

        var entries = new List<ArchiveEntry>(count);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long nextOffset = tableLength;
        for (var i = 0; i < count; i++)
        {
            var row = data.Slice(4 + i * EntrySize, EntrySize);
            var pathBytes = row[..64];
            var terminator = pathBytes.IndexOf((byte)0);
            if (terminator < 0)
            {
                throw Invalid($"entry {i} has no path terminator");
            }

            for (var j = 0; j < pathBytes.Length; j++)
            {
                if (j < terminator ? pathBytes[j] is < 32 or > 126 : pathBytes[j] != 0)
                {
                    throw Invalid($"entry {i} has invalid path bytes or padding");
                }
            }

            var path = Encoding.ASCII.GetString(pathBytes[..terminator]);
            if (!path.StartsWith(InstallationPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw Invalid($"entry {i} has an unknown installation prefix");
            }

            var name = path[InstallationPrefix.Length..].Replace('\\', '/');
            if (name.Length == 0 || name.Split('/').Any(component =>
                    component is "" or "." or ".." || component.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0))
            {
                throw Invalid($"entry {i} has an unsafe relative path");
            }

            if (!names.Add(name))
            {
                throw Invalid($"entry {i} repeats a filename");
            }

            // The word at +64 is a path-associated value, not a payload CRC.
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(row[68..]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(row[72..]);
            if (offset != nextOffset || size > fileLength - nextOffset)
            {
                throw Invalid($"entry {i} has an invalid or noncontiguous payload range");
            }

            var separator = name.LastIndexOf('/');
            entries.Add(new ArchiveEntry
            {
                Name = name[(separator + 1)..],
                Directory = separator >= 0 ? name[..separator] : "",
                Offset = offset,
                Size = size
            });
            nextOffset += size;
        }

        if (nextOffset != fileLength)
        {
            throw Invalid("payload ranges do not end at EOF");
        }

        return entries;
    }

    private static int ReadCount(ReadOnlySpan<byte> data, long fileLength)
    {
        if (data.Length < 4)
        {
            throw Invalid("truncated count");
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (count is 0 or > MaxEntries || 4L + count * EntrySize > fileLength)
        {
            throw Invalid("invalid directory count or truncated directory");
        }

        return (int)count;
    }

    private static InvalidDataException Invalid(string reason)
    {
        return new InvalidDataException($"Invalid Zodiac archive: {reason}");
    }
}
