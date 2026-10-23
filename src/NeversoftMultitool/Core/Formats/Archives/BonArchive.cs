using System.Text;
using NeversoftMultitool.Core.Formats.Texture.Pvr;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     Extracts textures from Neversoft BON (Bone) model archives.
///     BON files bundle textures, mesh geometry, and skeleton data into a single file.
///     Supports Xbox versions 3/4 (DDS textures) and Dreamcast version 1 (PVR textures decoded to PNG).
/// </summary>
public static class BonArchive
{
    private static readonly byte[] Magic = "Bon\0"u8.ToArray();

    /// <summary>
    ///     Reads the texture list from a BON archive.
    /// </summary>
    public static List<ArchiveEntry> GetFileList(string bonPath)
    {
        using var stream = File.OpenRead(bonPath);
        return GetFileList(stream);
    }

    /// <summary>Lists the existing BON grammar from offset zero without closing its borrowed cursor.</summary>
    /// <param name="stream">Readable, seekable input exclusively accessed by the caller until return.</param>
    /// <returns>The original ordered texture descriptors for versions 1, 3 and 4.</returns>
    internal static List<ArchiveEntry> GetFileList(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        stream.Position = 0;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        var (version, textureCount) = ReadHeader(reader);

        return version == 1
            ? ReadV1Entries(reader, stream, textureCount)
            : ReadV3V4Entries(reader, stream, textureCount);
    }

    /// <summary>
    ///     Extracts all textures from a BON archive.
    ///     Xbox (v3/v4): extracts raw DDS files.
    ///     Dreamcast (v1): decodes PVR textures to PNG.
    /// </summary>
    /// <param name="bonPath">The physical archive and original extraction naming path, opened once.</param>
    /// <param name="outputDir">The existing caller-selected output directory.</param>
    /// <param name="onFileExtracted">Receives the original processed-texture counts.</param>
    /// <param name="token">Cancels before listing, during path planning and between complete textures.</param>
    public static void ExtractFiles(string bonPath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(bonPath);
        ExtractFiles(stream, bonPath, outputDir, onFileExtracted, token);
    }

    /// <summary>Extracts from the same borrowed BON input used to enumerate texture descriptors.</summary>
    /// <param name="stream">Readable, seekable source retained and exclusively accessed through all callbacks.</param>
    /// <param name="bonPath">Original naming path; this overload never opens it.</param>
    /// <param name="outputDir">The destination root; every texture path is checked before writing any output.</param>
    /// <param name="onFileExtracted">Receives original texture counts, including duplicate names and v1 decoder skips.</param>
    /// <param name="token">Preserves cancellation between entries; an admitted texture finishes its existing work.</param>
    /// <remarks>
    ///     The source remains open. Versions 3/4 copy bounded DDS ranges through Shared's 64 KiB staged exporter,
    ///     protecting existing files on read or write failure. Version 1 retains the existing PVR decoder and skip
    ///     policy, then borrows its RGBA pixels for Shared's staged PNG publication without an extra ImageSharp pixel
    ///     copy. Decoded surfaces remain O(width * height); the PNG encoder also retains compressed-IDAT workspace.
    ///     An admitted texture completes decoding and publication before the next entry observes cancellation.
    /// </remarks>
    internal static void ExtractFiles(Stream stream, string bonPath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        token.ThrowIfCancellationRequested();
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("BON extraction requires a readable, seekable input.", nameof(stream));
        }
        stream.Position = 0;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        var (version, textureCount) = ReadHeader(reader);
        var entries = version == 1
            ? ReadV1Entries(reader, stream, textureCount)
            : ReadV3V4Entries(reader, stream, textureCount);

        var archiveName = Path.GetFileNameWithoutExtension(bonPath);
        var outputRoot = Path.GetFullPath(outputDir);
        var extractionRoot = ArchiveExtractionPath.GetContainedPath(
            outputRoot, archiveName, "BON extraction directory");
        var exportPaths = new string[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var outputName = version == 1
                ? Path.ChangeExtension(entries[i].Name, ".png")
                : entries[i].Name;
            exportPaths[i] = ArchiveExtractionPath.GetContainedPath(
                extractionRoot, outputName, "BON entry");
        }

        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();

            var entry = entries[i];

            if (version == 1)
            {
                // Decode PVR texture to PNG
                var exportPath = exportPaths[i];
                var exportDir = Path.GetDirectoryName(exportPath);
                if (!string.IsNullOrEmpty(exportDir))
                {
                    Directory.CreateDirectory(exportDir);
                }

                if (PvrFileDecoder.DecodeToRgba(reader, entry.Offset) is { } decoded)
                {
                    PngExporter.WritePng(exportPath, decoded.Width, decoded.Height, decoded.Rgba);
                }
            }
            else
            {
                // Finish one admitted DDS before observing cancellation or replacing an existing destination.
                using var payload = new BorrowedReadOnlyRangeStream(stream, entry.Offset, entry.Size);
                StagedStreamExport.WriteAsync(payload, exportPaths[i], entry.Size, overwrite: true,
                    cancellationToken: CancellationToken.None).GetAwaiter().GetResult();
            }

            onFileExtracted?.Invoke(i + 1, entries.Count);
        }
    }

    /// <summary>Admits the supported BON header and material count before allocating the texture listing.</summary>
    /// <param name="reader">The borrowed reader at the beginning of the archive.</param>
    /// <returns>The original version and number of material records, including untextured materials.</returns>
    private static (uint Version, int TextureCount) ReadHeader(BinaryReader reader)
    {
        var magic = reader.ReadBytes(4);
        if (!magic.AsSpan().SequenceEqual(Magic))
        {
            throw new InvalidDataException("Invalid BON file: missing 'Bon\\0' magic");
        }

        var version = reader.ReadUInt32();
        if (version is not (1 or 3 or 4))
        {
            throw new NotSupportedException($"Unsupported BON version: {version}");
        }

        var textureCount = version == 3
            ? reader.ReadUInt16()
            : reader.ReadUInt32();

        // Even an untextured material needs its name-length, fixed fields and flags.
        // Bound the count before it becomes a List capacity or a signed loop bound.
        var minimumMaterialBytes = version == 1 ? 31 : 15;
        var remainingBytes = reader.BaseStream.Length - reader.BaseStream.Position;
        if (textureCount > int.MaxValue || textureCount > remainingBytes / minimumMaterialBytes)
        {
            throw new InvalidDataException(
                $"Invalid BON file: material count {textureCount} cannot fit in {remainingBytes} remaining bytes");
        }

        return (version, (int)textureCount);
    }

    /// <summary>
    ///     Parses Dreamcast BON v1 texture entries.
    ///     V1 uses uint8 name lengths, 7 material floats, a hasTexture flag,
    ///     and embeds PVR textures (GBIX+PVRT) instead of DDS.
    /// </summary>
    private static List<ArchiveEntry> ReadV1Entries(BinaryReader reader, Stream stream, int textureCount)
    {
        var entries = new List<ArchiveEntry>(textureCount);

        for (var i = 0; i < textureCount; i++)
        {
            // Part name (uint8 length + chars, NOT null-terminated)
            var nameLen = reader.ReadByte();
            reader.ReadBytes(nameLen); // skip display name (e.g. "Shirt", "Face")

            // 7 material floats (RGBA tint + unknown + specular + glossiness)
            reader.ReadBytes(7 * 4);

            // Flags
            reader.ReadByte(); // flag1 (always 0)
            var hasTexture = reader.ReadByte();

            if (hasTexture == 0)
            {
                continue; // No texture data for this entry
            }

            // Dev build path (uint8 length + chars)
            var pathLen = reader.ReadByte();
            var pathBytes = reader.ReadBytes(pathLen);
            var devPath = Encoding.ASCII.GetString(pathBytes);

            // 3 flag bytes
            reader.ReadBytes(3);

            // PVR data size and offset
            var pvrSize = reader.ReadUInt32();
            var pvrOffset = stream.Position;
            EnsurePayloadFits(stream, pvrSize, "PVR", i);

            // Use the filename stem from the dev path as the entry name
            var textureName = Path.GetFileNameWithoutExtension(devPath);
            if (string.IsNullOrEmpty(textureName))
            {
                textureName = $"texture_{entries.Count}";
            }

            entries.Add(new ArchiveEntry
            {
                Name = textureName + ".pvr",
                Size = pvrSize,
                Offset = pvrOffset
            });

            // Skip past the PVR data
            stream.Seek(pvrSize, SeekOrigin.Current);
        }

        return entries;
    }

    /// <summary>
    ///     Parses Xbox BON v3/v4 texture entries.
    ///     V3/V4 use uint16 name lengths, RGBA bytes + 2 floats + 1 flag,
    ///     and embed DDS textures.
    /// </summary>
    private static List<ArchiveEntry> ReadV3V4Entries(BinaryReader reader, Stream stream, int textureCount)
    {
        var entries = new List<ArchiveEntry>(textureCount);

        for (var i = 0; i < textureCount; i++)
        {
            // Display name (uint16 length + chars)
            var displayNameLen = reader.ReadUInt16();
            reader.ReadBytes(displayNameLen);

            // Material properties: RGBA (4 bytes) + 2 floats + has-texture flag
            reader.ReadBytes(4); // RGBA color
            reader.ReadBytes(4); // float specular
            reader.ReadBytes(4); // float glossiness
            var hasTexture = reader.ReadByte();

            if (hasTexture == 0)
            {
                continue; // No texture data for this material
            }

            // Internal name (uint16 length + chars)
            var internalNameLen = reader.ReadUInt16();
            var internalNameBytes = reader.ReadBytes(internalNameLen);
            var internalName = Encoding.ASCII.GetString(internalNameBytes);

            // 3 flag bytes + DDS size
            reader.ReadBytes(3);
            var ddsSize = reader.ReadUInt32();
            var ddsOffset = stream.Position;
            EnsurePayloadFits(stream, ddsSize, "DDS", i);

            entries.Add(new ArchiveEntry
            {
                Name = internalName + ".DDS",
                Size = ddsSize,
                Offset = ddsOffset
            });

            // Skip past the DDS data
            stream.Seek(ddsSize, SeekOrigin.Current);
        }

        return entries;
    }

    private static void EnsurePayloadFits(Stream stream, uint payloadSize, string payloadKind, int entryIndex)
    {
        var payloadOffset = stream.Position;
        if (payloadOffset > stream.Length || payloadSize > stream.Length - payloadOffset)
        {
            throw new InvalidDataException(
                $"Invalid BON file: {payloadKind} payload for entry {entryIndex} extends past end of file");
        }
    }
}
