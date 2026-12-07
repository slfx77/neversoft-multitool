using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture.Ps1;
using NeversoftMultitool.Core.Formats.Texture.Pvr;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Texture.Psx;

internal static class PsxLibraryLookup
{
    public static (byte[] Rgba, int Width, int Height)? ExtractTextureByHash(
        string psxFilePath,
        uint targetHash,
        List<string>? diagnostics = null,
        bool preserveRuntimeSemiTransparency = false)
    {
        try
        {
            using var stream = File.OpenRead(psxFilePath);
            using var reader = new BinaryReader(stream);
            return ExtractTextureByHashCore(
                reader,
                targetHash,
                diagnostics,
                Path.GetFileName(psxFilePath),
                preserveRuntimeSemiTransparency);
        }
        catch (Exception ex)
        {
            diagnostics?.Add($"{Path.GetFileName(psxFilePath)}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    public static (byte[] Rgba, int Width, int Height)? ExtractTextureByHash(
        byte[] data,
        uint targetHash,
        string label,
        List<string>? diagnostics = null,
        bool preserveRuntimeSemiTransparency = false)
    {
        try
        {
            using var stream = new MemoryStream(data, false);
            using var reader = new BinaryReader(stream);
            return ExtractTextureByHashCore(
                reader,
                targetHash,
                diagnostics,
                label,
                preserveRuntimeSemiTransparency);
        }
        catch (Exception ex)
        {
            diagnostics?.Add($"{label}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    public static (byte[] Rgba, int Width, int Height)? ExtractTextureAt(
        byte[] data,
        int textureIndex,
        string label,
        List<string>? diagnostics = null,
        bool preserveRuntimeSemiTransparency = false)
    {
        try
        {
            using var stream = new MemoryStream(data, false);
            using var reader = new BinaryReader(stream);
            return ExtractTextureAtCore(
                reader,
                textureIndex,
                diagnostics,
                label,
                preserveRuntimeSemiTransparency);
        }
        catch (Exception ex)
        {
            diagnostics?.Add($"{label}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Decodes one physical texture and snapshots the exact first matching source CLUT in the same parse.</summary>
    /// <param name="data">The already-read original library; it is neither changed nor retained.</param>
    /// <param name="textureIndex">The physical record ordinal, independent of its name-table index or name hash.</param>
    /// <param name="label">The original library display name, not an occurrence identity.</param>
    /// <param name="paletteLocation">The retained original asset occurrence; unknown CLUT byte extents remain unknown.</param>
    /// <param name="diagnostics">The existing optional null/rejection diagnostics sink.</param>
    /// <returns>Unchanged ordinary preview pixels and an immutable palette, or null under the existing lookup failure policy.</returns>
    /// <remarks>Direct-color textures have no CLUT. Shared receives the reader's declared rules without changing pixels
    /// or interpreting native STP/ABE/ABR. The legacy pixel-only lookup paths do not construct palette metadata.</remarks>
    /// <exception cref="ArgumentNullException">The original source location is null.</exception>
    internal static (byte[] Rgba, int Width, int Height, ScenePalette? Palette)? ExtractPreviewAt(
        byte[] data, int textureIndex, string label, SceneSourceLocation paletteLocation,
        List<string>? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(paletteLocation);
        try
        {
            using var stream = new MemoryStream(data, false);
            using var reader = new BinaryReader(stream);
            ScenePalette? palette = null;
            var decoded = ExtractTextureAtCore(reader, textureIndex, diagnostics, label,
                preserveRuntimeSemiTransparency: false,
                acceptPalette: (header, selected) => palette = DescribePalette(header, selected, paletteLocation));
            return decoded is { } image ? (image.Rgba, image.Width, image.Height, palette) : null;
        }
        catch (Exception ex)
        {
            diagnostics?.Add($"{label}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static (byte[] Rgba, int Width, int Height)? ExtractTextureByHashCore(
        BinaryReader reader,
        uint targetHash,
        List<string>? diagnostics,
        string label,
        bool preserveRuntimeSemiTransparency)
    {
        var magic = reader.ReadBytes(4);
        if (!PsxLibrary.IsValidMagic(magic))
        {
            diagnostics?.Add($"{label}: invalid magic");
            return null;
        }

        PsxLibrary.SkipModelData(reader);
        var texNames = PsxLibrary.ReadTextureInfo(reader);
        var palette4Bit = PsxLibrary.ReadPalettes(reader, 16);
        var palette8Bit = PsxLibrary.ReadPalettes(reader, 256);

        var textureCount = ReadTextureCount(reader);
        if (Array.IndexOf(texNames, targetHash) < 0)
        {
            diagnostics?.Add(
                $"{label}: hash 0x{targetHash:X8} not found in texture name list");
            return null;
        }

        for (var i = 0; i < textureCount; i++)
        {
            reader.ReadBytes(4);
        }

        // The engine keys textures on the full checksum, 0 included, and uploads
        // the first record in record order whose name slot holds it; later
        // records with the same checksum are skipped as already resident. A
        // record whose slot is past the name table names no checksum.
        return FindAndDecodeTexture(
            reader,
            (int)textureCount,
            (_, header) => header.Index < (uint)texNames.Length && texNames[header.Index] == targetHash,
            $"hash 0x{targetHash:X8}",
            palette4Bit,
            palette8Bit,
            diagnostics,
            label,
            preserveRuntimeSemiTransparency);
    }

    private static (byte[] Rgba, int Width, int Height)? ExtractTextureAtCore(
        BinaryReader reader,
        int textureIndex,
        List<string>? diagnostics,
        string label,
        bool preserveRuntimeSemiTransparency,
        Action<PsxTextureHeader, PsxPalette>? acceptPalette = null)
    {
        var magic = reader.ReadBytes(4);
        if (!PsxLibrary.IsValidMagic(magic))
        {
            diagnostics?.Add($"{label}: invalid magic");
            return null;
        }

        PsxLibrary.SkipModelData(reader);
        PsxLibrary.ReadTextureInfo(reader);
        var palette4Bit = PsxLibrary.ReadPalettes(reader, 16);
        var palette8Bit = PsxLibrary.ReadPalettes(reader, 256);

        var textureCount = ReadTextureCount(reader);
        if (textureIndex < 0 || (uint)textureIndex >= textureCount || textureCount > int.MaxValue)
        {
            diagnostics?.Add($"{label}: texture index {textureIndex} is outside {textureCount} textures");
            return null;
        }

        for (var i = 0; i < textureCount; i++)
        {
            reader.ReadBytes(4);
        }

        return FindAndDecodeTexture(
            reader,
            (int)textureCount,
            (ordinal, _) => ordinal == textureIndex,
            $"target index {textureIndex}",
            palette4Bit,
            palette8Bit,
            diagnostics,
            label,
            preserveRuntimeSemiTransparency,
            acceptPalette);
    }

    /// <summary>Lists the texture records with their name checksums, writing 0 for a record whose slot is past the name table.</summary>
    /// <remarks>Kept for callers that predate <see cref="EnumerateTextureNames(string)" />; the 0 it writes there is not a checksum.</remarks>
    public static List<(PsxTextureHeader Header, uint NameHash)> EnumerateTextures(string inputFile)
    {
        return WithoutMissingNames(EnumerateTextureNames(inputFile));
    }

    /// <summary>In-memory variant of <see cref="EnumerateTextures(string)" />.</summary>
    public static List<(PsxTextureHeader Header, uint NameHash)> EnumerateTextures(byte[] data)
    {
        return WithoutMissingNames(EnumerateTextureNames(data));
    }

    /// <summary>Lists the texture records in record order with the checksum each one's name slot holds.</summary>
    /// <param name="inputFile">The library file.</param>
    /// <returns>Each record with its checksum, 0 being an ordinary checksum, or null when its slot is past the name table.</returns>
    public static List<(PsxTextureHeader Header, uint? NameHash)> EnumerateTextureNames(string inputFile)
    {
        using var stream = File.OpenRead(inputFile);
        using var reader = new BinaryReader(stream);
        return EnumerateTexturesCore(reader);
    }

    /// <summary>In-memory variant of <see cref="EnumerateTextureNames(string)" />.</summary>
    /// <param name="data">The library bytes.</param>
    /// <returns>Each record with its checksum, or null when its slot is past the name table.</returns>
    public static List<(PsxTextureHeader Header, uint? NameHash)> EnumerateTextureNames(byte[] data)
    {
        using var stream = new MemoryStream(data, false);
        using var reader = new BinaryReader(stream);
        return EnumerateTexturesCore(reader);
    }

    private static List<(PsxTextureHeader Header, uint NameHash)> WithoutMissingNames(
        List<(PsxTextureHeader Header, uint? NameHash)> entries)
    {
        return entries.ConvertAll(static entry => (entry.Header, entry.NameHash ?? 0u));
    }

    /// <summary>Reads Xbox companion headers at their authored pointers, including detail-stage declarations.</summary>
    /// <remarks>This dialect is selected only by DDM consumers; PS1/Dreamcast pixel readers keep their existing layouts.</remarks>
    internal static List<PsxTextureHeader> EnumerateXboxTextureHeaders(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (PsxHashEnumerator.EnumerateAllHashes(data) is null)
        {
            throw new InvalidDataException("Xbox texture name/pointer tables are incomplete.");
        }
        using var stream = new MemoryStream(data, false);
        using var reader = new BinaryReader(stream);
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual(new byte[] { 6, 0, 2, 0 }))
        {
            throw new InvalidDataException("Xbox DDM texture declarations require a version 6 PSX companion.");
        }
        PsxHashEnumerator.ReadModelDataWithHashes(reader);
        PsxLibrary.ReadTextureInfo(reader);
        PsxLibrary.ReadPalettes(reader, 16);
        PsxLibrary.ReadPalettes(reader, 256);
        var count = ReadTextureCount(reader);
        if (count > (stream.Length - stream.Position) / sizeof(uint))
        {
            throw new InvalidDataException("Xbox texture pointer table is truncated.");
        }
        var pointers = new uint[checked((int)count)];
        for (var index = 0; index < pointers.Length; index++)
        {
            pointers[index] = reader.ReadUInt32();
        }
        var payloadStart = stream.Position;
        var result = new List<PsxTextureHeader>(pointers.Length);
        foreach (var pointer in pointers)
        {
            if (pointer < payloadStart || pointer > stream.Length - 20)
            {
                throw new InvalidDataException("Xbox texture header pointer is outside its payload.");
            }
            stream.Position = pointer;
            var header = new PsxTextureHeader
            {
                Offset = pointer,
                Unk = reader.ReadUInt32(),
                PalSize = reader.ReadUInt32(),
                TexId = reader.ReadUInt32(),
                Index = reader.ReadUInt32(),
                Width = reader.ReadUInt16(),
                Height = reader.ReadUInt16()
            };
            if ((header.Unk & 0x200) != 0)
            {
                header.DetailIndex = reader.ReadUInt32();
                header.DetailUvScale = reader.ReadSingle();
            }
            // Retain the actual start of pixels without interpreting unsupported cube/animation fields.
            if ((header.Unk & 0x400) != 0)
            {
                reader.ReadUInt32();
                reader.ReadSingle();
            }
            if ((header.Unk & 0x800) != 0)
            {
                reader.ReadUInt32();
                reader.ReadUInt32();
            }
            if ((header.Unk & 0x1000) != 0)
            {
                reader.ReadUInt32();
            }
            header.TextureOffset = stream.Position;
            result.Add(header);
        }
        return result;
    }

    private static List<(PsxTextureHeader Header, uint? NameHash)> EnumerateTexturesCore(BinaryReader reader)
    {
        var magic = reader.ReadBytes(4);
        if (!PsxLibrary.IsValidMagic(magic))
        {
            return [];
        }

        PsxLibrary.SkipModelData(reader);
        var texNames = PsxLibrary.ReadTextureInfo(reader);
        PsxLibrary.ReadPalettes(reader, 16);
        PsxLibrary.ReadPalettes(reader, 256);

        var textureCount = ReadTextureCount(reader);
        for (var i = 0; i < textureCount; i++)
        {
            reader.ReadBytes(4);
        }

        var results = new List<(PsxTextureHeader, uint?)>((int)textureCount);
        for (var i = 0; i < textureCount; i++)
        {
            var header = PsxLibrary.GetTextureHeader(reader);
            uint? nameHash = header.Index < texNames.Length ? texNames[header.Index] : null;
            results.Add((header, nameHash));
            SkipTextureData(reader, header, i == textureCount - 1);
        }

        return results;
    }

    private static uint ReadTextureCount(BinaryReader reader)
    {
        var textureCount = reader.ReadUInt32();
        if (textureCount != 0xFFFFFFFF)
        {
            return textureCount;
        }

        var detailCount = reader.ReadUInt32();
        reader.ReadBytes((int)detailCount * 36);

        var cubemapCount = reader.ReadUInt32();
        reader.ReadBytes((int)cubemapCount * 36);

        return reader.ReadUInt32();
    }

    /// <summary>Decodes the first record, in record order, that the predicate accepts.</summary>
    /// <param name="reader">Positioned at the first texture record.</param>
    /// <param name="textureCount">The number of texture records.</param>
    /// <param name="isTarget">Takes a record's physical ordinal and header; true selects that record.</param>
    /// <param name="target">Names the wanted record in the not-found diagnostic.</param>
    private static (byte[] Rgba, int Width, int Height)? FindAndDecodeTexture(
        BinaryReader reader,
        int textureCount,
        Func<int, PsxTextureHeader, bool> isTarget,
        string target,
        List<PsxPalette> palette4Bit,
        List<PsxPalette> palette8Bit,
        List<string>? diagnostics,
        string fileName,
        bool preserveRuntimeSemiTransparency,
        Action<PsxTextureHeader, PsxPalette>? acceptPalette = null)
    {
        for (var i = 0; i < textureCount; i++)
        {
            var header = PsxLibrary.GetTextureHeader(reader);
            if (header.PalSize == 65536)
            {
                var formatType = (int)(header.PixelFormat & 0xFF00);
                if (!PvrTextureDecoder.IsSupportedFormat(formatType)
                    || header.TextureOffset + header.Size > reader.BaseStream.Length)
                {
                    diagnostics?.Add($"{fileName}: corrupt header at texture {i}");
                    return null;
                }
            }

            if (!isTarget(i, header))
            {
                SkipTextureData(reader, header, i == textureCount - 1);
                continue;
            }

            var pixels = DecodeTexture(
                reader,
                header,
                palette4Bit,
                palette8Bit,
                preserveRuntimeSemiTransparency,
                i == textureCount - 1);
            if (pixels == null)
            {
                diagnostics?.Add($"{fileName}: texture at index {i} (pal={header.PalSize}) decode returned null");
                return null;
            }

            var finalPixels = header.PalSize != 65536
                ? ColorHelpers.FixPixelData(header.Width, header.Height, pixels)
                : pixels;

            if (acceptPalette is not null)
            {
                AcceptPalette(header, palette4Bit, palette8Bit, acceptPalette);
            }

            return (finalPixels, header.Width, header.Height);
        }

        diagnostics?.Add($"{fileName}: {target} not reached in {textureCount} textures");
        return null;
    }

    /// <summary>Projects the same first TexId match as the already successful indexed decoder.</summary>
    /// <param name="header">The accepted physical texture header.</param>
    /// <param name="palette4Bit">Original ordered sixteen-entry CLUT records.</param>
    /// <param name="palette8Bit">Original ordered 256-entry CLUT records.</param>
    /// <param name="acceptPalette">The preview-only metadata receiver, never used by pixel-only callers.</param>
    private static void AcceptPalette(PsxTextureHeader header, List<PsxPalette> palette4Bit,
        List<PsxPalette> palette8Bit, Action<PsxTextureHeader, PsxPalette> acceptPalette)
    {
        var palettes = header.PalSize switch
        {
            16 => palette4Bit,
            256 => palette8Bit,
            _ => null
        };
        if (palettes is null)
        {
            return;
        }
        // Name hashes and header.Index are separate from the decoder's first TexId occurrence.
        foreach (var selected in palettes)
        {
            if (selected.TexId == header.TexId)
            {
                acceptPalette(header, selected);
                return;
            }
        }
    }

    /// <summary>Snapshots source words and the existing ordinary preview's independent color/key interpretation.</summary>
    /// <param name="header">The same physical texture record accepted by the decoder.</param>
    /// <param name="selected">The decoder's first matching CLUT, including its original high bits and repeated colors.</param>
    /// <param name="location">Original member/generation provenance with no invented CLUT byte range.</param>
    /// <returns>Bounded immutable metadata without retaining the library, cursor or decoded pixel buffer.</returns>
    internal static ScenePalette DescribePalette(PsxTextureHeader header, PsxPalette selected,
        SceneSourceLocation location)
    {
        var original = new byte[selected.ColorData.Length * 2];
        var entries = new ScenePaletteEntry[selected.ColorData.Length];
        var transparent = new List<int>();
        Span<byte> rgba = stackalloc byte[4];
        for (var index = 0; index < entries.Length; index++)
        {
            var value = selected.ColorData[index];
            BinaryPrimitives.WriteUInt16LittleEndian(original.AsSpan(index * 2, 2), value);
            ColorHelpers.Ps1To32Bpp(value, rgba, treatMagentaAsTransparent: false);
            entries[index] = new ScenePaletteEntry(rgba[0], rgba[1], rgba[2], rgba[3]);
            if ((value & 0x7FFF) == 0x7C1F)
            {
                transparent.Add(index);
            }
        }

        return new ScenePalette($"CLUT 0x{header.TexId:X8}", ScenePaletteEncoding.X555,
            location.SourceIdentity, original, entries,
            new ScenePaletteRule("psx.bgr555.floor-scale", SceneValueProvenance.ReverseEngineered,
                "The existing ordinary decoder expands each five-bit RGB component using value * 255 / 31. " +
                "Bit 15 is retained in the original words and does not alter these opaque expanded colors."),
            location, transparent,
            new ScenePaletteRule("psx.preview.magenta-key", SceneValueProvenance.Assumed,
                "The existing ordinary texture preview/export treats every RGB word 0x7C1F as a transparent hole, " +
                "regardless of bit 15. This is its color-key policy, not native STP, ABE or ABR behavior."));
    }

    private static byte[]? DecodeTexture(
        BinaryReader reader,
        PsxTextureHeader header,
        List<PsxPalette> palette4Bit,
        List<PsxPalette> palette8Bit,
        bool preserveRuntimeSemiTransparency,
        bool allowMissingFinalAlignment)
    {
        if (header.PalSize == 16)
        {
            return Ps1TextureDecoder.Extract4BitTexture(
                reader,
                header,
                palette4Bit,
                preserveRuntimeSemiTransparency,
                allowMissingFinalAlignment);
        }

        if (header.PalSize == 256)
        {
            return Ps1TextureDecoder.Extract8BitTexture(
                reader,
                header,
                palette8Bit,
                preserveRuntimeSemiTransparency,
                allowMissingFinalAlignment);
        }

        if (header.PalSize != 65536)
        {
            return null;
        }

        var textureBuffer = PvrTextureDecoder.Extract16BitTexture(reader, header);
        if (textureBuffer == null)
        {
            return null;
        }

        return ColorHelpers.Convert16BitTextureToRgba(
            header.PixelFormat,
            header.Width,
            header.Height,
            textureBuffer);
    }

    private static void SkipTextureData(BinaryReader reader, PsxTextureHeader header, bool isFinalTexture)
    {
        long payloadLength;
        var padding = 0;
        if (header.PalSize == 65536)
        {
            payloadLength = header.Size;
        }
        else if (header.PalSize == 16)
        {
            var paddedWidth = (((long)header.Width + 0x3) & ~0x3L) >> 1;
            padding = GetPaddingAmount(header, paddedWidth);
            payloadLength = paddedWidth * header.Height + padding;
        }
        else if (header.PalSize == 256)
        {
            var paddedWidth = ((long)header.Width + 0x1) & ~0x1L;
            padding = GetPaddingAmount(header, paddedWidth);
            payloadLength = paddedWidth * header.Height + padding;
        }
        else
        {
            return;
        }

        var streamLength = reader.BaseStream.Length;
        var available = header.TextureOffset >= 0 && header.TextureOffset <= streamLength
            ? streamLength - header.TextureOffset
            : 0;
        if (isFinalTexture && padding != 0 && available == payloadLength - padding)
        {
            payloadLength = available;
        }

        if (header.TextureOffset < 0 || header.TextureOffset > streamLength || payloadLength > available)
        {
            throw new InvalidDataException(
                $"PSX texture payload is truncated: expected {payloadLength} bytes, but only {available} remain");
        }

        reader.BaseStream.Seek(header.TextureOffset + payloadLength, SeekOrigin.Begin);
    }

    private static int GetPaddingAmount(PsxTextureHeader header, long paddedWidth)
    {
        if (header.Height % 2 != 0)
        {
            return paddedWidth % 4 != 0 ? 2 : 0;
        }

        return 0;
    }
}
