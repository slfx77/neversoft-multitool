using System.Buffers.Binary;
using System.Globalization;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     Reads the numbered res*.raw resource bundles used by Project 8 and Proving Ground J2ME.
///     Their table.raw companion is a resource-to-bundle lookup and is not an archive.
///     See docs/formats/mobile-later-j2me.md for loader evidence and corpus validation.
/// </summary>
public static class J2MeResourceArchive
{
    private const int HeaderSize = 5;
    private const int RecordSize = 10;

    public static bool IsArchive(string filePath)
    {
        if (!IsResourceFileName(filePath))
        {
            return false;
        }

        using var stream = File.OpenRead(filePath);
        return TryReadIndex(stream, out _);
    }

    public static bool IsArchive(ReadOnlySpan<byte> data)
    {
        return TryValidateIndex(data, data.Length);
    }

    /// <summary>Probes the existing directory through a borrowed original cursor.</summary>
    /// <param name="stream">Readable, seekable source retained and exclusively accessed by the caller until return.</param>
    /// <returns>Whether the original header, directory and payload bounds satisfy the existing grammar.</returns>
    /// <remarks>Preserves the source position and lifetime. Invalid data returns false; source failures still propagate.</remarks>
    internal static bool IsArchive(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var input = new BorrowedReadOnlyRangeStream(stream, 0, stream.Length);
        return TryReadIndex(input, out _);
    }

    /// <summary>The generic .raw suffix alone is not evidence of a mobile resource bundle.</summary>
    public static bool IsResourceFileName(string path)
    {
        var name = Path.GetFileName(path);
        if (name.Equals("res.raw", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!name.StartsWith("res", StringComparison.OrdinalIgnoreCase) ||
            !name.EndsWith(".raw", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var number = name.AsSpan(3, name.Length - 7);
        return number.Length > 0 && number[0] != '0' &&
               int.TryParse(number, NumberStyles.None,
                   CultureInfo.InvariantCulture, out var index) && index is >= 2 and <= 255;
    }

    public static List<ArchiveEntry> GetFileList(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return ReadFileList(stream);
    }

    public static List<ArchiveEntry> GetFileList(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var stream = new MemoryStream(data, false);
        return ReadFileList(stream);
    }

    /// <summary>Lists the complete existing resource bundle through an independent cursor without owning its input.</summary>
    /// <param name="stream">Readable, seekable source retained and exclusively accessed by the caller until return.</param>
    /// <returns>The original ordered resource names, absolute payload offsets and declared sizes.</returns>
    /// <remarks>Reads begin at source offset zero and preserve the caller's position and lifetime, including on failure.
    /// Existing payload-based extension detection and long-sized source ranges are retained.</remarks>
    internal static List<ArchiveEntry> GetFileList(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var input = new BorrowedReadOnlyRangeStream(stream, 0, stream.Length);
        return ReadFileList(input);
    }

    public static void ExtractFiles(string filePath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(filePath);
        ExtractFilesCore(stream, filePath, outputDir, onFileExtracted, token);
    }

    /// <summary>Extracts through the original borrowed cursor without reopening its naming path.</summary>
    /// <param name="stream">Readable, seekable source retained and exclusively accessed by the caller until return.</param>
    /// <param name="filePath">Original naming path used only for the existing output stem.</param>
    /// <param name="outputDir">The existing extraction destination.</param>
    /// <param name="onFileExtracted">The original callback after each complete member.</param>
    /// <param name="token">Cancels before capture and at the existing copy boundaries; completed or partial files remain.</param>
    /// <remarks>Preserves source position and lifetime, including on malformed input, cancellation or I/O failure.</remarks>
    internal static void ExtractFiles(Stream stream, string filePath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(stream);
        using var input = new BorrowedReadOnlyRangeStream(stream, 0, stream.Length);
        ExtractFilesCore(input, filePath, outputDir, onFileExtracted, token);
    }

    /// <summary>Preserves the shared path and borrowed routes' existing directory, output and copy policy.</summary>
    /// <param name="stream">The exclusively borrowed cursor, beginning its existing grammar at offset zero.</param>
    /// <param name="filePath">The original naming path, independent of source ownership.</param>
    /// <param name="outputDir">The destination whose complete member paths are validated before creation.</param>
    /// <param name="onFileExtracted">The original completed-member callback.</param>
    /// <param name="token">The caller's cancellation token at the existing entry and copy boundaries.</param>
    private static void ExtractFilesCore(Stream stream, string filePath, string outputDir,
        Action<int, int>? onFileExtracted, CancellationToken token)
    {
        var entries = ReadFileList(stream);
        var extractionRoot = ArchiveExtractionPath.GetContainedPath(
            Path.GetFullPath(outputDir), ArchiveNaming.GetExtractionStem(filePath), "J2ME archive");
        var exportPaths = entries.Select(entry => ArchiveExtractionPath.GetContainedPath(
            extractionRoot, entry.Name, "J2ME resource")).ToArray();

        // Validate the complete directory and every destination before creating output.
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(extractionRoot);
        var buffer = new byte[81920];
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = entries[i];
            stream.Position = entry.Offset;
            using (var output = File.Create(exportPaths[i]))
            {
                var remaining = entry.Size;
                while (remaining > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var length = (int)Math.Min(remaining, buffer.Length);
                    stream.ReadExactly(buffer.AsSpan(0, length));
                    output.Write(buffer, 0, length);
                    remaining -= length;
                }
            }

            onFileExtracted?.Invoke(i + 1, entries.Count);
        }
    }

    private static List<ArchiveEntry> ReadFileList(Stream stream)
    {
        if (!TryReadIndex(stream, out var index))
        {
            throw new InvalidDataException("Invalid J2ME resource bundle directory or payload bounds");
        }

        var entries = new List<ArchiveEntry>(index[4]);
        Span<byte> prefix = stackalloc byte[33];
        for (var i = 0; i < index[4]; i++)
        {
            var record = index.AsSpan(HeaderSize + i * RecordSize, RecordSize);
            var offset = index.Length + BinaryPrimitives.ReadUInt32BigEndian(record[2..]);
            var length = BinaryPrimitives.ReadUInt32BigEndian(record[6..]);
            var prefixLength = (int)Math.Min(length, (uint)prefix.Length);
            stream.Position = offset;
            stream.ReadExactly(prefix[..prefixLength]);
            var extension = GetExtension(prefix[..prefixLength], length);
            if (extension == ".bin" && length <= 65536 && NokiaOtaAudio.HasMagic(prefix[..prefixLength]))
            {
                var tone = new byte[(int)length];
                stream.Position = offset;
                stream.ReadExactly(tone);
                try
                {
                    NokiaOtaAudio.Parse(tone);
                    extension = ".ott";
                }
                catch (InvalidDataException)
                {
                    /* Keep malformed or unsupported carriers as original binary data. */
                }
            }

            entries.Add(new ArchiveEntry
            {
                Name = string.Create(CultureInfo.InvariantCulture,
                    $"resource_{record[0]:D3}_type_{record[1]:X2}{extension}"),
                Offset = offset,
                Size = length,
                CompressedSize = length,
                IsCompressed = false
            });
        }

        return entries;
    }

    private static bool TryReadIndex(Stream stream, out byte[] index)
    {
        index = [];
        if (stream.Length < HeaderSize)
        {
            return false;
        }

        Span<byte> header = stackalloc byte[HeaderSize];
        stream.Position = 0;
        stream.ReadExactly(header);
        var indexLength = HeaderSize + header[4] * RecordSize;
        if (indexLength > stream.Length)
        {
            return false;
        }

        index = new byte[indexLength];
        header.CopyTo(index);
        stream.ReadExactly(index.AsSpan(HeaderSize));
        return TryValidateIndex(index, stream.Length);
    }

    private static bool TryValidateIndex(ReadOnlySpan<byte> index, long fileLength)
    {
        if (index.Length < HeaderSize || index[4] == 0 ||
            BinaryPrimitives.ReadUInt32BigEndian(index) != fileLength - 4)
        {
            return false;
        }

        var indexLength = HeaderSize + index[4] * RecordSize;
        if (index.Length < indexLength)
        {
            return false;
        }

        Span<bool> seenIds = stackalloc bool[256];
        seenIds.Clear();
        long previousEnd = 0;
        var payloadLength = fileLength - indexLength;
        for (var i = 0; i < index[4]; i++)
        {
            var record = index.Slice(HeaderSize + i * RecordSize, RecordSize);
            if (seenIds[record[0]] || record[1] is not (0 or 2 or 3 or 6))
            {
                return false;
            }

            seenIds[record[0]] = true;
            var offset = BinaryPrimitives.ReadUInt32BigEndian(record[2..]);
            var length = BinaryPrimitives.ReadUInt32BigEndian(record[6..]);
            if (offset != previousEnd || length > payloadLength - offset)
            {
                return false;
            }

            previousEnd = (long)offset + length;
        }

        // All supplied bundles pack their resources contiguously without a trailer.
        // This is intentionally strict because the format has no identifying magic.
        return previousEnd == payloadLength;
    }

    private static string GetExtension(ReadOnlySpan<byte> prefix, long length)
    {
        if (prefix.Length >= 33 && prefix[0] == 0x89 && prefix.Slice(1, 7).SequenceEqual("PNG\r\n\u001a\n"u8) &&
            BinaryPrimitives.ReadUInt32BigEndian(prefix[8..]) == 13 &&
            prefix.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            return ".png";
        }

        if (prefix.Length >= 14 && prefix[..4].SequenceEqual("MThd"u8) &&
            BinaryPrimitives.ReadUInt32BigEndian(prefix[4..]) == 6)
        {
            return ".mid";
        }

        if (prefix.Length >= 8 && prefix[..4].SequenceEqual("MMMD"u8) &&
            BinaryPrimitives.ReadUInt32BigEndian(prefix[4..]) == length - 8)
        {
            return ".mmf";
        }

        return ".bin";
    }
}
