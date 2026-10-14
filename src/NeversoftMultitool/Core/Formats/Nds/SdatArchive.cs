using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Files;

namespace NeversoftMultitool.Core.Formats.Nds;

/// <summary>
///     Nintendo Nitro SDK <c>SDAT</c> sound archive. American Sk8land ships one in
///     its Nitro filesystem — <c>vvobj/generated/sound/sound_stream.sdat</c>, 40 MB
///     holding the game's whole 62-minute soundtrack as 30 <see cref="StrmFile" />
///     streams.
///     Four blocks, located by the 16-byte file header's block table:
///     <c>SYMB</c> (names), <c>INFO</c> (per-record metadata), <c>FAT </c>
///     (<c>{offset, size}</c> per member) and <c>FILE</c> (the payloads). Members
///     are listed under a directory named for the record type that owns them
///     (<c>strm/</c>, <c>wave/</c>, …), taking the SYMB name where the archive
///     supplies one and the FAT ordinal where it does not.
///     Detection is structural, not just the magic: the block table has to be
///     in-bounds and the FAT has to describe members that fit inside the file.
/// </summary>
public static class SdatArchive
{
    private const int HeaderSize = 16;
    private const int MinSize = 64;

    /// <summary>INFO/SYMB record kinds, in their fixed table order.</summary>
    private static readonly string[] RecordKinds =
        ["seq", "seqarc", "bank", "wave", "player", "group", "player2", "strm"];

    public static bool IsSdat(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length is < MinSize or > int.MaxValue)
            {
                return false;
            }

            var header = new byte[HeaderSize];
            stream.ReadExactly(header);
            return IsSdatHeader(header, stream.Length);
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

    public static bool IsSdat(ReadOnlySpan<byte> data)
    {
        return data.Length >= MinSize && IsSdatHeader(data, data.Length);
    }

    private static bool IsSdatHeader(ReadOnlySpan<byte> header, long fileLength)
    {
        if (!header[..4].SequenceEqual("SDAT"u8))
        {
            return false;
        }

        if (BinaryPrimitives.ReadUInt16LittleEndian(header[4..]) != 0xFEFF)
        {
            return false;
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(header[8..]) != fileLength)
        {
            return false;
        }

        var headerSize = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
        var blocks = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);
        return headerSize >= HeaderSize && blocks is > 0 and <= 8
                                        && headerSize + (long)blocks * 8 <= fileLength;
    }

    /// <summary>Classification string for the detector ("SDAT sound archive" or null).</summary>
    public static string? ClassifyArchive(string path)
    {
        return IsSdat(path) ? "SDAT" : null;
    }

    /// <summary>Fully admits one physical SDAT and lists bounded metadata from its original retained handle.</summary>
    /// <param name="path">The original archive, opened only once by this listing.</param>
    /// <returns>The unchanged FAT members in their original order.</returns>
    /// <exception cref="IOException">Complete encoded admission, metadata or source retirement fails.</exception>
    /// <exception cref="InvalidDataException">The original header or FAT admission rejects the archive.</exception>
    public static List<ArchiveEntry> GetFileList(string path)
    {
        var source = File.OpenRead(path);
        return ArchiveSnapshotPreparation.RunOwned(new MediaInputOwner(source), () => GetFileList(source),
            "SdatArchive.SourceCleanupFailure");
    }

    /// <summary>Lists a complete zero-based borrowed SDAT after bounded full-source admission.</summary>
    /// <param name="stream">The stable readable, seekable source, left open with its incoming position preserved.</param>
    /// <returns>The original ordered descriptors without a complete archive or member array.</returns>
    /// <exception cref="IOException">Complete encoded admission or a metadata reread fails.</exception>
    /// <exception cref="InvalidDataException">The original header or FAT admission rejects the archive.</exception>
    internal static List<ArchiveEntry> GetFileList(Stream stream)
    {
        using var input = ArchiveSnapshotPreparation.BorrowInput(stream, "SDAT");
        ArchiveSnapshotPreparation.AdmitInput(input);
        var data = new NdsArchiveCursor(input);
        return BuildFileList(ref data);
    }

    /// <summary>Lists the retained complete capture after its original source has retired.</summary>
    /// <param name="preparation">The existing owning snapshot retained by the archive input root and its jobs.</param>
    /// <returns>The original ordered descriptors from this exact capture.</returns>
    internal static List<ArchiveEntry> GetFileList(ArchiveSnapshotPreparation preparation)
    {
        preparation.Initialize();
        var input = preparation.Stream;
        input.Position = 0;
        var data = new NdsArchiveCursor(input);
        return BuildFileList(ref data);
    }

    /// <summary>Lists caller-owned SDAT bytes through the same bounded metadata grammar as stream input.</summary>
    /// <param name="data">The unchanged complete archive bytes, borrowed without a copy.</param>
    /// <returns>The original ordered FAT descriptors with existing optional names and ownership.</returns>
    /// <exception cref="InvalidDataException">The original header or FAT admission rejects the archive.</exception>
    /// <remarks>Parser-first byte admission and the existing malformed metadata exception boundaries remain unchanged.</remarks>
    public static List<ArchiveEntry> BuildFileList(byte[] data)
    {
        var input = new NdsArchiveCursor(data.AsSpan());
        return BuildFileList(ref input);
    }

    /// <summary>Applies the original SDAT metadata grammar to borrowed bytes or a fixed-size cached stream cursor.</summary>
    /// <param name="data">The complete original int-sized archive coordinate space.</param>
    /// <returns>The original FAT members, first-owner names and extension fallbacks.</returns>
    private static List<ArchiveEntry> BuildFileList(ref NdsArchiveCursor data)
    {
        if (!IsSdat(ref data))
        {
            throw new InvalidDataException("Not a Nitro SDAT sound archive.");
        }

        var length = (int)data.Length;
        var blocks = ReadBlocks(ref data);
        if (!blocks.TryGetValue("FAT ", out var fat))
        {
            throw new InvalidDataException("SDAT has no FAT block.");
        }

        var count = data.ReadUInt32(fat + 8);
        if (count > (length - fat) / 16)
        {
            throw new InvalidDataException($"SDAT FAT declares {count} members, which cannot fit.");
        }

        var owners = ReadOwners(ref data, blocks, (int)count);

        var entries = new List<ArchiveEntry>((int)count);
        for (var i = 0; i < count; i++)
        {
            var record = fat + 12 + i * 16;
            var offset = data.ReadUInt32(record);
            var size = data.ReadUInt32(record + 4);
            if (offset > (uint)length || size > length - offset)
            {
                throw new InvalidDataException($"SDAT member {i} runs outside the archive.");
            }

            var found = owners.TryGetValue(i, out var owned);
            var kind = found ? owned.Kind : "file";
            var name = (found ? owned.Name : null) ?? $"{kind}_{i:D4}";
            entries.Add(new ArchiveEntry
            {
                Directory = kind,
                Name = name + ExtensionFor(ref data, offset, size),
                Offset = offset,
                Size = size
            });
        }

        return entries;
    }

    /// <summary>Checks the same admitted SDAT header using only the original fixed header bytes.</summary>
    /// <param name="data">The complete original archive coordinate space.</param>
    /// <returns>Whether the original minimum size and header fields accept this archive.</returns>
    private static bool IsSdat(ref NdsArchiveCursor data)
    {
        if (data.Length < MinSize)
        {
            return false;
        }

        Span<byte> header = stackalloc byte[HeaderSize];
        data.Read(0, header);
        return IsSdatHeader(header, data.Length);
    }

    /// <summary>Retains the original four-byte payload magic extensions and short-member fallback.</summary>
    /// <param name="data">The admitted archive cursor.</param>
    /// <param name="offset">The validated original member start.</param>
    /// <param name="size">The validated original member size.</param>
    /// <returns>The original recognized extension, or .bin.</returns>
    private static string ExtensionFor(ref NdsArchiveCursor data, uint offset, uint size)
    {
        if (size < 4)
        {
            return ".bin";
        }

        Span<byte> magic = stackalloc byte[4];
        data.Read((int)offset, magic);
        if (magic.SequenceEqual("STRM"u8))
        {
            return ".strm";
        }

        if (magic.SequenceEqual("SWAV"u8))
        {
            return ".swav";
        }

        if (magic.SequenceEqual("SWAR"u8))
        {
            return ".swar";
        }

        if (magic.SequenceEqual("SBNK"u8))
        {
            return ".sbnk";
        }

        if (magic.SequenceEqual("SSEQ"u8))
        {
            return ".sseq";
        }

        if (magic.SequenceEqual("SSAR"u8))
        {
            return ".ssar";
        }

        return ".bin";
    }

    /// <summary>Reads the unchanged fixed-origin block table, retaining skipped offsets and last duplicate ownership.</summary>
    /// <param name="data">The original archive coordinate space.</param>
    /// <returns>The original block names and signed offsets.</returns>
    private static Dictionary<string, int> ReadBlocks(ref NdsArchiveCursor data)
    {
        var length = (int)data.Length;
        var headerSize = data.ReadUInt16(12);
        var blockCount = data.ReadUInt16(14);
        var blocks = new Dictionary<string, int>(StringComparer.Ordinal);
        Span<byte> name = stackalloc byte[4];
        for (var i = 0; i < blockCount; i++)
        {
            var offset = data.ReadUInt32(HeaderSize + i * 8);
            if (offset + 8 > (uint)length)
            {
                continue;
            }

            data.Read((int)offset, name);
            blocks[Encoding.ASCII.GetString(name)] = (int)offset;
        }

        _ = headerSize;
        return blocks;
    }

    /// <summary>Reads the original optional SYMB names per record kind, indexed by record number.</summary>
    /// <param name="data">The original archive coordinate space.</param>
    /// <param name="blocks">The unchanged accepted block table.</param>
    /// <returns>The existing tolerated name tables and null-pointer entries.</returns>
    private static Dictionary<string, List<string?>> ReadNames(ref NdsArchiveCursor data, Dictionary<string, int> blocks)
    {
        var length = (int)data.Length;
        var result = new Dictionary<string, List<string?>>(StringComparer.Ordinal);
        if (!blocks.TryGetValue("SYMB", out var symb))
        {
            return result;
        }

        for (var k = 0; k < RecordKinds.Length; k++)
        {
            var tableOffset = data.ReadUInt32(symb + 8 + k * 4);
            if (tableOffset == 0 || symb + tableOffset + 4 > length)
            {
                continue;
            }

            var at = symb + (int)tableOffset;
            var count = data.ReadUInt32(at);
            if (count > (length - at) / 4)
            {
                continue;
            }

            var list = new List<string?>((int)count);
            for (var i = 0; i < count; i++)
            {
                var pointer = data.ReadUInt32(at + 4 + i * 4);
                list.Add(pointer == 0 ? null : ReadCString(ref data, symb + (int)pointer));
            }

            result[RecordKinds[k]] = list;
        }

        return result;
    }

    /// <summary>
    ///     Maps a FAT index to the record that owns it, so a member can be filed
    ///     under its kind and take that record's SYMB name. INFO records begin with
    ///     a u16 FAT index for every kind that owns file data.
    /// </summary>
    /// <param name="data">The original archive coordinate space.</param>
    /// <param name="blocks">The unchanged accepted block table.</param>
    /// <param name="fatCount">The admitted FAT descriptor count.</param>
    /// <returns>The original first-owner mapping in fixed record-kind and record order.</returns>
    private static Dictionary<int, (string Kind, string? Name)> ReadOwners(
        ref NdsArchiveCursor data, Dictionary<string, int> blocks, int fatCount)
    {
        var length = (int)data.Length;
        var owners = new Dictionary<int, (string, string?)>();
        if (!blocks.TryGetValue("INFO", out var info))
        {
            return owners;
        }

        var names = ReadNames(ref data, blocks);
        for (var k = 0; k < RecordKinds.Length; k++)
        {
            var kind = RecordKinds[k];
            var tableOffset = data.ReadUInt32(info + 8 + k * 4);
            if (tableOffset == 0 || info + tableOffset + 4 > length)
            {
                continue;
            }

            var at = info + (int)tableOffset;
            var count = data.ReadUInt32(at);
            if (count > (length - at) / 4)
            {
                continue;
            }

            names.TryGetValue(kind, out var kindNames);
            for (var i = 0; i < count; i++)
            {
                var recordOffset = data.ReadUInt32(at + 4 + i * 4);
                if (recordOffset == 0 || info + recordOffset + 2 > length)
                {
                    continue;
                }

                var fileId = data.ReadUInt16(info + (int)recordOffset);
                if (fileId >= fatCount || owners.ContainsKey(fileId))
                {
                    continue;
                }

                var name = kindNames != null && i < kindNames.Count ? kindNames[i] : null;
                owners[fileId] = (kind, name);
            }
        }

        return owners;
    }

    /// <summary>Scans an original ASCII name with bounded scratch storage and the same unterminated-name tolerance.</summary>
    /// <param name="data">The original archive coordinate space.</param>
    /// <param name="at">The original signed name pointer, including tolerated invalid pointers.</param>
    /// <returns>The unchanged ASCII name; only returned name storage can scale with its encoded length.</returns>
    private static string ReadCString(ref NdsArchiveCursor data, int at)
    {
        if (at < 0 || at >= data.Length)
        {
            return "";
        }

        var text = new StringBuilder();
        Span<byte> buffer = stackalloc byte[1024];
        while (at < data.Length)
        {
            var count = (int)Math.Min(buffer.Length, data.Length - at);
            var part = buffer[..count];
            data.Read(at, part);
            var end = part.IndexOf((byte)0);
            text.Append(Encoding.ASCII.GetString(end < 0 ? part : part[..end]));
            if (end >= 0)
            {
                break;
            }
            at += count;
        }

        return text.ToString();
    }

    /// <summary>Captures a physical SDAT with bounded private storage and retires its source before publishing members.</summary>
    /// <param name="archivePath">The original physical archive, opened once without pathname reopening.</param>
    /// <param name="outputDir">The original extraction root, created after parsing.</param>
    /// <param name="onFileExtracted">The original completed-member callback and counts.</param>
    /// <param name="token">Checked before opening, during bounded owned capture and at the original member boundaries.</param>
    /// <exception cref="IOException">Complete capture, metadata, publication or input retirement fails.</exception>
    /// <exception cref="InvalidDataException">The original grammar or member containment guard rejects input.</exception>
    /// <exception cref="OperationCanceledException">An original extraction boundary observes cancellation.</exception>
    public static void ExtractFiles(
        string archivePath,
        string outputDir,
        Action<int, int>? onFileExtracted = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var preparation = new ArchiveSnapshotPreparation(File.OpenRead(archivePath), "SDAT");
        ArchiveSnapshotPreparation.RunOwned(preparation, () =>
        {
            ExtractFiles(preparation, outputDir, onFileExtracted, token);
            return true;
        }, "SdatArchive.SourceCleanupFailure");
    }

    /// <summary>Admits and extracts an immutable borrowed SDAT without copying or owning its complete source.</summary>
    /// <param name="stream">The readable, seekable source, left open with its incoming position preserved.</param>
    /// <param name="outputDir">The original extraction root.</param>
    /// <param name="onFileExtracted">The original completed-member callback.</param>
    /// <param name="token">Checked before admission and at original member boundaries.</param>
    /// <remarks>Complete admission and metadata remain noncancellable. The caller retains and serializes its stable
    /// source behind any marked unfinished output owners. No snapshot or archive/member array is created.</remarks>
    internal static void ExtractFiles(Stream stream, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var input = ArchiveSnapshotPreparation.BorrowInput(stream, "SDAT");
        ArchiveSnapshotPreparation.AdmitInput(input);
        ExtractAdmitted(input, outputDir, onFileExtracted, token);
    }

    /// <summary>Extracts a retained complete capture after its original handle has retired.</summary>
    /// <param name="preparation">The existing owning snapshot retained by the operation or archive jobs.</param>
    /// <param name="outputDir">The original extraction root.</param>
    /// <param name="onFileExtracted">The original completed-member callback.</param>
    /// <param name="token">Cancels bounded owned capture and the original member boundaries.</param>
    internal static void ExtractFiles(ArchiveSnapshotPreparation preparation, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        preparation.Initialize(token);
        var input = preparation.Stream;
        input.Position = 0;
        ExtractAdmitted(input, outputDir, onFileExtracted, token);
    }

    /// <summary>Parses once and publishes bounded member ranges through the existing Shared owning output writer.</summary>
    /// <param name="input">The fully admitted immutable archive coordinate space, positioned at zero.</param>
    /// <param name="outputDir">The original root, created after parsing and before member path checks.</param>
    /// <param name="onFileExtracted">The original callback, invoked after each complete member publishes.</param>
    /// <param name="token">Original between-member cancellation; final callback cancellation has no extra check.</param>
    /// <remarks>Earlier outputs survive later failures. Admitted writes remain noncancellable, and empty protected
    /// source guards retain original alias replacement for physical input whose original source has retired.</remarks>
    private static void ExtractAdmitted(Stream input, string outputDir,
        Action<int, int>? onFileExtracted, CancellationToken token)
    {
        var data = new NdsArchiveCursor(input);
        var entries = BuildFileList(ref data);
        Directory.CreateDirectory(outputDir);

        var done = 0;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var target = ArchiveExtractionPath.GetContainedPath(outputDir, entry.FullName, "SDAT member");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            TransactionalOutputFile.WriteTransactionallyOwned(target, [], stage =>
                MediaOutputFileWriter.Write(stage, output =>
                {
                    using var payload = new BorrowedReadOnlyRangeStream(input, entry.Offset, entry.Size);
                    payload.CopyTo(output, 64 * 1024);
                }, cleanupFailureDataKey: "SdatArchive.OutputCleanupFailure", cancellationToken: CancellationToken.None),
                temporaryExtension: ".bin", cancellationToken: CancellationToken.None);
            onFileExtracted?.Invoke(++done, entries.Count);
        }
    }
}
