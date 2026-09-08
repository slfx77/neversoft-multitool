using NeversoftMultitool.Core.Formats.Texture.Ps1;
using NeversoftMultitool.Core.Formats.Texture.Pvr;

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
        var targetIndex = Array.IndexOf(texNames, targetHash);
        if (targetIndex < 0)
        {
            diagnostics?.Add(
                $"{label}: hash 0x{targetHash:X8} not found in texture name list");
            return null;
        }

        for (var i = 0; i < textureCount; i++)
        {
            reader.ReadBytes(4);
        }

        return FindAndDecodeTexture(
            reader,
            (int)textureCount,
            targetIndex,
            false,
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
        bool preserveRuntimeSemiTransparency)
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
            textureIndex,
            true,
            palette4Bit,
            palette8Bit,
            diagnostics,
            label,
            preserveRuntimeSemiTransparency);
    }

    public static List<(PsxTextureHeader Header, uint NameHash)> EnumerateTextures(string inputFile)
    {
        using var stream = File.OpenRead(inputFile);
        using var reader = new BinaryReader(stream);
        return EnumerateTexturesCore(reader);
    }

    public static List<(PsxTextureHeader Header, uint NameHash)> EnumerateTextures(byte[] data)
    {
        using var stream = new MemoryStream(data, false);
        using var reader = new BinaryReader(stream);
        return EnumerateTexturesCore(reader);
    }

    private static List<(PsxTextureHeader Header, uint NameHash)> EnumerateTexturesCore(BinaryReader reader)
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

        var results = new List<(PsxTextureHeader, uint)>((int)textureCount);
        for (var i = 0; i < textureCount; i++)
        {
            var header = PsxLibrary.GetTextureHeader(reader);
            var nameHash = header.Index < texNames.Length ? texNames[header.Index] : 0u;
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

    private static (byte[] Rgba, int Width, int Height)? FindAndDecodeTexture(
        BinaryReader reader,
        int textureCount,
        int targetIndex,
        bool matchPhysicalOrdinal,
        List<PsxPalette> palette4Bit,
        List<PsxPalette> palette8Bit,
        List<string>? diagnostics,
        string fileName,
        bool preserveRuntimeSemiTransparency)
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

            var isTarget = matchPhysicalOrdinal
                ? i == targetIndex
                : header.Index == (uint)targetIndex;
            if (!isTarget)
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

            return (finalPixels, header.Width, header.Height);
        }

        diagnostics?.Add($"{fileName}: target index {targetIndex} not reached in {textureCount} textures");
        return null;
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
