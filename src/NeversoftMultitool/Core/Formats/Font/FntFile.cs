using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Font;

/// <summary>
///     PS1-era Neversoft <c>.fnt</c> bitmap font: a glyph metric table, an optional
///     16-entry CLUT, and 4bpp glyph bitmaps.
/// </summary>
/// <remarks>
///     <para>
///         The layout is transcribed from <c>Font::Font(unsigned char *)</c> in the matched
///         THPS2 PSX decomp (<c>src/FONTTOOLS.cpp</c>), which is the engine's only reader:
///     </para>
///     <code>
///     +0                        u32 glyphCount
///     +4 + 16*i                 { u32 widthUnits, i32 height, i32 baseline, i32 advanceWidth }
///     +4 + 16*glyphCount        16 x u16 CLUT (PS1 15-bit BGR, bit 15 = STP)
///     +36 + 16*glyphCount       glyph pixels, 4bpp low-nibble-first,
///                               pixel width = widthUnits*4, row stride = widthUnits*2 bytes,
///                               per-glyph size = 2*(widthUnits*height) + 2*((widthUnits*height) &amp; 1)
///     </code>
///     <para>
///         The trailing two bytes on an odd <c>widthUnits*height</c> are the loader's own
///         rounding (<c>oddPixelPadding</c>), not a row pad — rows are unpadded.
///     </para>
///     <para>
///         Parsing is strict: a candidate is accepted only when the metric table, palette and
///         every glyph's pixel run consume the file exactly. That exactness is what separates
///         the two layouts and rejects unrelated formats sharing the <c>.fnt</c> extension
///         (THAW and THPS3-PS2 both ship one). See <see cref="FntLayout" />.
///     </para>
/// </remarks>
public sealed class FntFile
{
    /// <summary>Entries in an embedded CLUT, when the layout carries one.</summary>
    public const int PaletteEntryCount = 16;

    private const int PalettedRecordSize = 16;
    private const int IntensityRecordSize = 12;
    private const int PaletteByteCount = PaletteEntryCount * 2;

    // Generous next to the corpus (glyphCount 10-94, widthUnits 1-10, height 1-40) but tight
    // enough that the size arithmetic below cannot overflow.
    private const int MaxGlyphCount = 4096;
    private const int MaxDimensionUnits = 4096;

    /// <summary>Which serialized layout this file uses.</summary>
    public required FntLayout Layout { get; init; }

    /// <summary>The glyph table, in stored order.</summary>
    public required FntGlyph[] Glyphs { get; init; }

    /// <summary>
    ///     The embedded 16-entry PS1 CLUT. Version-1 fonts store their palette in
    ///     <see cref="IndexedAtlas" />.
    /// </summary>
    public required ushort[] Palette { get; init; }

    /// <summary>Total bytes consumed, which always equals the source length.</summary>
    public required int SerializedSize { get; init; }

    /// <summary>Legacy inspection manifest checksum.</summary>
    public string? SerializedSha256 { get; init; }

    /// <summary>Source atlas metadata for the version-1 indexed layouts.</summary>
    public FntIndexedAtlas? IndexedAtlas { get; init; }

    /// <summary>Number of entries in the embedded palette, if present.</summary>
    public int PaletteColorCount => IndexedAtlas is { } atlas ? atlas.Palette.Length / 4 : Palette.Length;

    /// <summary>Whether pixel values index an embedded palette.</summary>
    public bool HasPalette => PaletteColorCount != 0;

    /// <summary>
    ///     Reads a <c>.fnt</c>, trying the canonical paletted layout first and the reduced
    ///     palette-less layout second.
    /// </summary>
    /// <exception cref="InvalidDataException">The data matches neither layout exactly.</exception>
    public static FntFile Parse(ReadOnlySpan<byte> data)
    {
        if (TryParse(data, out var font))
        {
            return font;
        }

        throw new InvalidDataException(
            "Not a Neversoft bitmap font: no glyph table and pixel run consumes the file exactly.");
    }

    /// <summary>Reads a <c>.fnt</c>, returning false when the data is not one.</summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out FntFile font)
    {
        if (TryParseLayout(data, FntLayout.PalettedWithAdvance, out font))
        {
            return true;
        }

        return TryParseLayout(data, FntLayout.CompactWithoutPalette, out font);
    }

    /// <summary>Structural check that does not decode pixels.</summary>
    public static bool IsFnt(ReadOnlySpan<byte> data)
    {
        return Measure(data, FntLayout.PalettedWithAdvance, out _)
               || Measure(data, FntLayout.CompactWithoutPalette, out _);
    }

    /// <summary>Whether a file name has a supported Neversoft bitmap font suffix.</summary>
    public static bool HasFileName(string fileName) =>
        fileName.EndsWith(".fnt", StringComparison.OrdinalIgnoreCase)
        || HasIndexedAtlasFileName(fileName);

    internal static bool HasIndexedAtlasFileName(string fileName) => IndexedLayout(fileName) is not null;

    /// <summary>Probes the input layout selected by its file name without decoding pixels.</summary>
    public static bool IsFnt(ReadOnlySpan<byte> data, string fileName) =>
        HasIndexedAtlasFileName(fileName) ? FntIndexedAtlasReader.IsFont(data) : IsFnt(data);

    /// <summary>Reads a named font, using the platform suffix for indexed atlas alpha.</summary>
    public static bool TryParse(ReadOnlySpan<byte> data, string fileName, out FntFile font) =>
        IndexedLayout(fileName) is { } layout
            ? FntIndexedAtlasReader.TryRead(data, layout, out font)
            : TryParse(data, out font);

    internal static int CountGlyphs(ReadOnlySpan<byte> data, string fileName)
    {
        if (HasIndexedAtlasFileName(fileName))
        {
            return FntIndexedAtlasReader.CountGlyphs(data);
        }

        return Measure(data, FntLayout.PalettedWithAdvance, out var records)
               || Measure(data, FntLayout.CompactWithoutPalette, out records) ? records.Length : 0;
    }

    /// <summary>Keeps the platform in outputs when same-named fonts coexist.</summary>
    public static string GetOutputStem(string path)
    {
        var fileName = Path.GetFileName(path);
        return HasIndexedAtlasFileName(fileName)
            ? fileName
            : Path.GetFileNameWithoutExtension(fileName);
    }

    private static FntLayout? IndexedLayout(string fileName)
    {
        if (fileName.EndsWith(".fnt.ps2", StringComparison.OrdinalIgnoreCase))
        {
            return FntLayout.Ps2IndexedAtlas;
        }

        return fileName.EndsWith(".fnt.psp", StringComparison.OrdinalIgnoreCase)
            ? FntLayout.PspIndexedAtlas
            : null;
    }

    private static bool TryParseLayout(ReadOnlySpan<byte> data, FntLayout layout, out FntFile font)
    {
        font = null!;
        if (!Measure(data, layout, out var records))
        {
            return false;
        }

        var recordSize = RecordSize(layout);
        var glyphCount = records.Length;
        var pixelOffset = 4 + recordSize * glyphCount
                            + (layout == FntLayout.PalettedWithAdvance ? PaletteByteCount : 0);

        var palette = new ushort[layout == FntLayout.PalettedWithAdvance ? PaletteEntryCount : 0];
        for (var i = 0; i < palette.Length; i++)
        {
            palette[i] = BinaryPrimitives.ReadUInt16LittleEndian(
                data.Slice(4 + recordSize * glyphCount + i * 2, 2));
        }

        var glyphs = new FntGlyph[glyphCount];
        var offset = pixelOffset;
        for (var i = 0; i < glyphCount; i++)
        {
            var record = records[i];
            var length = GlyphByteLength(record.WidthUnits, record.Height);
            glyphs[i] = new FntGlyph
            {
                Index = i,
                Width = record.WidthUnits * 4,
                Height = record.Height,
                Baseline = record.Baseline,
                AdvanceWidth = layout == FntLayout.PalettedWithAdvance ? record.AdvanceWidth : null,
                WidthUnits = record.WidthUnits,
                PixelDataOffset = offset,
                PixelDataLength = length,
                Pixels = DecodePixels(data.Slice(offset, length), record.WidthUnits, record.Height, layout)
            };
            offset += length;
        }

        font = new FntFile
        {
            Layout = layout,
            Glyphs = glyphs,
            Palette = palette,
            SerializedSize = data.Length,
            SerializedSha256 = Convert.ToHexString(SHA256.HashData(data))
        };
        return true;
    }

    /// <summary>
    ///     Validates the header and metric table against <paramref name="layout" /> and requires
    ///     the resulting pixel run to end exactly at EOF.
    /// </summary>
    private static bool Measure(ReadOnlySpan<byte> data, FntLayout layout, out GlyphRecord[] records)
    {
        records = [];
        if (data.Length < 4)
        {
            return false;
        }

        var glyphCount = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (glyphCount == 0 || glyphCount > MaxGlyphCount)
        {
            return false;
        }

        var recordSize = RecordSize(layout);
        var count = (int)glyphCount;
        var tableEnd = 4L + (long)recordSize * count;
        var pixelStart = tableEnd + (layout == FntLayout.PalettedWithAdvance ? PaletteByteCount : 0);
        if (pixelStart > data.Length)
        {
            return false;
        }

        var parsed = new GlyphRecord[count];
        var total = pixelStart;
        for (var i = 0; i < count; i++)
        {
            var record = data.Slice(4 + recordSize * i, recordSize);
            var widthUnits = BinaryPrimitives.ReadUInt32LittleEndian(record);
            var height = BinaryPrimitives.ReadInt32LittleEndian(record[4..]);
            var baseline = BinaryPrimitives.ReadInt32LittleEndian(record[8..]);
            var advance = layout == FntLayout.PalettedWithAdvance
                ? BinaryPrimitives.ReadInt32LittleEndian(record[12..])
                : 0;

            if (widthUnits == 0 || widthUnits > MaxDimensionUnits)
            {
                return false;
            }

            if (height <= 0 || height > MaxDimensionUnits)
            {
                return false;
            }

            parsed[i] = new GlyphRecord((int)widthUnits, height, baseline, advance);
            total += GlyphByteLength((int)widthUnits, height);
            if (total > data.Length)
            {
                return false;
            }
        }

        if (total != data.Length)
        {
            return false;
        }

        records = parsed;
        return true;
    }

    private static int RecordSize(FntLayout layout)
    {
        return layout == FntLayout.PalettedWithAdvance ? PalettedRecordSize : IntensityRecordSize;
    }

    /// <summary>
    ///     Bytes one glyph occupies, reproducing the loader's <c>oddPixelPadding</c> tail
    ///     (<c>FONTTOOLS.cpp:281-285</c>). The parity is taken from the pixel count
    ///     <i>before</i> it is doubled — <c>oddPixelPadding = (pixelCount &amp; 1) &lt;&lt; 1</c>
    ///     then <c>pixelCount = (pixelCount &lt;&lt; 1) + oddPixelPadding</c> — so reading the
    ///     parity after the shift would never pad at all.
    /// </summary>
    private static int GlyphByteLength(int widthUnits, int height)
    {
        var pixels = widthUnits * height;
        return (pixels << 1) + ((pixels & 1) << 1);
    }

    /// <summary>
    ///     Unpacks 4bpp pixels into one byte per pixel, in the nibble order the layout uses.
    /// </summary>
    /// <remarks>
    ///     The two layouts disagree, and the order is measured for each rather than shared:
    ///     <see cref="FntLayout.PalettedWithAdvance" /> is low-nibble-first, the PS1 4bpp
    ///     convention this codebase already applies to PSX textures, and all 382 paletted corpus
    ///     files agree; <see cref="FntLayout.CompactWithoutPalette" /> is high-nibble-first.
    ///     Getting this wrong is quiet — swapping horizontal pixel PAIRS leaves a glyph
    ///     recognisable as its letter while riddling every stroke with holes — so both
    ///     directions are pinned by atlas hashes rather than by eye.
    /// </remarks>
    private static byte[] DecodePixels(
        ReadOnlySpan<byte> source,
        int widthUnits,
        int height,
        FntLayout layout)
    {
        var lowNibbleFirst = layout == FntLayout.PalettedWithAdvance;
        var width = widthUnits * 4;
        var stride = widthUnits * 2;
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            var rowStart = y * stride;
            var destRow = y * width;
            for (var x = 0; x < width; x++)
            {
                var value = source[rowStart + (x >> 1)];
                var takeLow = (x & 1) == 0 == lowNibbleFirst;
                pixels[destRow + x] = (byte)(takeLow ? value & 0x0F : value >> 4);
            }
        }

        return pixels;
    }

    private readonly record struct GlyphRecord(int WidthUnits, int Height, int Baseline, int AdvanceWidth);
}
