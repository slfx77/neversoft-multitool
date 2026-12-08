using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Font;

/// <summary>Reads the retail THUG2 PS2 and THUG2 Remix PSP version-1 bitmap font layout.</summary>
internal static class FntIndexedAtlasReader
{
    private const int FontHeaderSize = 20;
    private const int CharacterSize = 6;
    private const int TextureHeaderSize = 16;
    private const int PaletteSize = 256 * 4;
    private const int RectangleSize = 8;
    private const int MaxGlyphCount = 4096;
    private const int MaxAtlasDimension = 4096;
    private const int MaxDecodedGlyphPixels = MaxAtlasDimension * MaxAtlasDimension;

    internal const int MaxFileSize = FontHeaderSize + TextureHeaderSize + PaletteSize + sizeof(int)
                                    + MaxGlyphCount * (CharacterSize + RectangleSize)
                                    + MaxAtlasDimension * MaxAtlasDimension;

    internal static bool IsFont(ReadOnlySpan<byte> data) => TryMeasure(data, out _);

    internal static int CountGlyphs(ReadOnlySpan<byte> data) =>
        TryMeasure(data, out var atlas) ? atlas.GlyphCount : 0;

    internal static bool TryRead(ReadOnlySpan<byte> data, FntLayout layout, out FntFile font)
    {
        font = null!;
        if (!TryMeasure(data, out var atlas))
        {
            return false;
        }

        var glyphs = new FntGlyph[atlas.GlyphCount];
        for (var index = 0; index < glyphs.Length; index++)
        {
            var character = FontHeaderSize + index * CharacterSize;
            var rectangle = ReadRectangle(data, atlas.RectangleOffset + index * RectangleSize);
            var pixelOffset = atlas.PixelOffset + rectangle.Y * atlas.Width + rectangle.X;
            var pixels = new byte[rectangle.Width * rectangle.Height];
            for (var row = 0; row < rectangle.Height; row++)
            {
                data.Slice(pixelOffset + row * atlas.Width, rectangle.Width)
                    .CopyTo(pixels.AsSpan(row * rectangle.Width));
            }

            glyphs[index] = new FntGlyph
            {
                Index = index,
                Width = rectangle.Width,
                Height = rectangle.Height,
                Baseline = ReadUInt16(data, character),
                AdvanceWidth = null,
                WidthUnits = rectangle.Width,
                PixelDataOffset = pixelOffset,
                PixelDataLength = pixels.Length,
                Pixels = pixels,
                SourceCode = BinaryPrimitives.ReadInt16LittleEndian(data[(character + 2)..]),
                SourceX = rectangle.X,
                SourceY = rectangle.Y
            };
        }

        font = new FntFile
        {
            Layout = layout,
            Glyphs = glyphs,
            Palette = [],
            SerializedSize = data.Length,
            IndexedAtlas = new FntIndexedAtlas(
                atlas.Width,
                atlas.Height,
                ReadInt32(data, 12),
                ReadInt32(data, 16),
                data.Slice(atlas.PaletteOffset, PaletteSize).ToArray())
        };
        return true;
    }

    private static bool TryMeasure(ReadOnlySpan<byte> data, out AtlasLayout atlas)
    {
        atlas = default;
        if (data.Length < FontHeaderSize || ReadInt32(data, 4) != 1)
        {
            return false;
        }

        var glyphCount = ReadInt32(data, 8);
        if (glyphCount is <= 0 or > MaxGlyphCount
            || ReadInt32(data, 0) != data.Length - 2 * glyphCount - sizeof(int)
            || ReadInt32(data, 12) <= 0
            || ReadInt32(data, 16) < 0)
        {
            return false;
        }

        var textureOffset = FontHeaderSize + glyphCount * CharacterSize;
        if (data.Length < textureOffset + TextureHeaderSize
            || ReadInt32(data, textureOffset) != data.Length - textureOffset
            || ReadUInt16(data, textureOffset + 8) != 8)
        {
            return false;
        }

        var width = ReadUInt16(data, textureOffset + 4);
        var height = ReadUInt16(data, textureOffset + 6);
        if (width is 0 or > MaxAtlasDimension || height is 0 or > MaxAtlasDimension)
        {
            return false;
        }

        var pixelOffset = textureOffset + TextureHeaderSize;
        var paletteOffset = pixelOffset + ((width * height + 3) & ~3);
        var rectangleCountOffset = paletteOffset + PaletteSize;
        var rectangleOffset = rectangleCountOffset + sizeof(int);
        if (rectangleOffset + glyphCount * RectangleSize != data.Length
            || ReadInt32(data, rectangleCountOffset) != glyphCount)
        {
            return false;
        }

        var decodedPixels = 0;
        for (var index = 0; index < glyphCount; index++)
        {
            var rect = ReadRectangle(data, rectangleOffset + index * RectangleSize);
            if (rect.Width == 0 || rect.Height == 0
                || rect.X + rect.Width > width || rect.Y + rect.Height > height)
            {
                return false;
            }

            decodedPixels += rect.Width * rect.Height;
            if (decodedPixels > MaxDecodedGlyphPixels)
            {
                return false;
            }
        }

        atlas = new AtlasLayout(glyphCount, width, height, pixelOffset, paletteOffset, rectangleOffset);
        return true;
    }

    private static GlyphRectangle ReadRectangle(ReadOnlySpan<byte> data, int offset) =>
        new(ReadUInt16(data, offset), ReadUInt16(data, offset + 2),
            ReadUInt16(data, offset + 4), ReadUInt16(data, offset + 6));

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);

    private static int ReadInt32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);

    private readonly record struct GlyphRectangle(int X, int Y, int Width, int Height);

    private readonly record struct AtlasLayout(
        int GlyphCount, int Width, int Height, int PixelOffset, int PaletteOffset, int RectangleOffset);
}
