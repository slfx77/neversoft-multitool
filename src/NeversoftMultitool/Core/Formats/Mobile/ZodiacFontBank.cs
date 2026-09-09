using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Physical glyphs and icons from the six exact Zodiac THSL font members.</summary>
public sealed class ZodiacFontBank
{
    public const int PaletteOffset = 0x92198;
    public const int MaximumMemberBytes = 65536;
    private static readonly int[] IconFamilies = [0, 2];

    public const string RasterPolicy =
        "Physical 16x16 source cells; five explicit native text palettes, index-zero transparency and RGB555-to-RGB565 green low bit zero. Icons are original RGB565 keyed by F81F. Atlas placement is an export convention, not text layout.";

    private static readonly (string Name, int Size, string Sha256)[] Expected =
    [
        ("licensefont.fnt", 6687, "20b1ea1dd1dda308f0f44aa0ff1ca35af121af31c3eccc91fb063d6aaf4ae39a"),
        ("monofont.fnt", 7102, "cecb64f40788ff63f1bf4597c7e5b1c50c131848b394a47710c63d928422465c"),
        ("smallfont.fnt", 7211, "81d0bcb74401f0a006209e2f6fe66328f99d80dc15ba8f0166b92a344a67a60f"),
        ("tinyfont.fnt", 5019, "c3cb4a878008019e8457404a3a9a3ab7fc36922fd0306c7f6b00a278482214a6"),
        ("uifont.fnt", 7364, "43ee35f8933e08895a9611f689e2dd35ed014d71d767ebefd220de7e75fc9a45"),
        ("icons.fnt", 9216, "b2825f17d089fb0c734c3cd2d13a96f920565accb33cd3d32f2b7476b944c896")
    ];

    private readonly ushort[][] _paletteWords;

    private ZodiacFontBank(byte[] arm, Dictionary<string, byte[]> members, int armOffset, int armSize,
        CancellationToken token)
    {
        ArmResourceOffset = armOffset;
        ArmResourceSize = armSize;
        Fonts = ReadOnly(Expected.Take(5).Select(row => ParseFont(row.Name, members[row.Name], token)).ToArray());
        var icons = members["icons.fnt"];
        IconSource = new SourceBytes(icons, 0, icons.Length);
        Icons = ReadOnly(Enumerable.Range(0, 18).Select(i => new Icon(i, new SourceBytes(icons, i * 512, 512), 16, 16))
            .ToArray());
        _paletteWords = new ushort[5][];
        var palettes = new Palette[5];
        for (var p = 0; p < 5; p++)
        {
            token.ThrowIfCancellationRequested();
            _paletteWords[p] = Enumerable.Range(0, 16).Select(i => U16(arm, PaletteOffset + p * 32 + i * 2)).ToArray();
            var colors = _paletteWords[p].Select((v, i) => ConvertPaletteColor(v, i == 0)).ToArray();
            palettes[p] = new Palette(p, new SourceBytes(arm, PaletteOffset + p * 32, 32), ReadOnly(colors));
        }

        Palettes = ReadOnly(palettes);
        var selectors = new FontSelector[10];
        for (var i = 0; i < selectors.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var at = checked((int)U32(arm, 0x186ED4 + i * 4));
            var end = Array.IndexOf(arm, (byte)0, at, Math.Min(256, arm.Length - at));
            if (end < at)
            {
                throw new InvalidDataException("Unterminated native font path");
            }

            var path = Encoding.ASCII.GetString(arm, at, end - at);
            var name = path[(path.LastIndexOf('\\') + 1)..].ToLowerInvariant();
            var fontIndex = Array.FindIndex(Expected, row => row.Name == name);
            var family = checked((int)U32(arm, 0x186E84 + i * 4));
            if (fontIndex is < 0 or > 4 || family is not (0 or 2))
            {
                throw new InvalidDataException("Unverified font selector");
            }

            selectors[i] = new FontSelector(i, fontIndex, name, path, new SourceBytes(arm, 0x186ED4 + i * 4, 4),
                new SourceBytes(arm, at, end - at + 1), new SourceBytes(arm, 0x186E84 + i * 4, 4), family);
        }

        FontSelectors = ReadOnly(selectors);
        IconMappings = ReadOnly(IconFamilies.Select(family =>
        {
            var at = 0x186EFC + family * 60;
            var codes = Enumerable.Range(0, 15)
                .Select(i => new IconCode(U32(arm, at + i * 4), checked((int)U32(arm, at + 60 + i * 4)))).ToArray();
            if (codes.Any(code => (uint)code.IconIndex >= 18))
            {
                throw new InvalidDataException("Unverified icon reference");
            }

            return new IconMapping(family, new SourceBytes(arm, at, 120), ReadOnly(codes));
        }).ToArray());
        (string Name, int Offset, int Size)[] ranges =
        [
            ("font-constructor", 0x85654, 0x44), ("glyph-and-icon-draw", 0x85B38, 0x17C),
            ("font-loader", 0x863D4, 0x208), ("icon-map-and-loader", 0x865DC, 0xEC),
            ("font-style-markup", 0x861E0, 0xB4), ("decompression-dispatch", 0x8E4C8, 0x166),
            ("rle40", 0x14F0, 0x10C), ("icon-and-glyph-submit", 0x7848C, 0x18C),
            ("queue-and-palette", 0x78640, 0x850), ("indexed-and-direct-pixels", 0x7AAF8, 0x764),
            ("palette-convert", 0x7CC10, 0x24), ("level-palette-load", 0x55A4, 0x44),
            ("palette-copy", 0x2E14, 0x7C), ("rle-veneer", 0x8E660, 4),
            ("level-descriptors", 0xA39D0, 540)
        ];
        ArmSources = ReadOnly(ranges.Select(row => new ArmSource(row.Name, new SourceBytes(arm, row.Offset, row.Size)))
            .ToArray());
    }

    public string ArmSha256 => ZodiacNativeData.SupportedArmSha256;
    public int ArmResourceOffset { get; }
    public int ArmResourceSize { get; }
    public IReadOnlyList<Font> Fonts { get; }
    public SourceBytes IconSource { get; }
    public IReadOnlyList<Icon> Icons { get; }
    public IReadOnlyList<Palette> Palettes { get; }
    public IReadOnlyList<FontSelector> FontSelectors { get; }
    public IReadOnlyList<IconMapping> IconMappings { get; }
    public IReadOnlyList<ArmSource> ArmSources { get; }

    /// <summary>Requires exactly six basename keys, the verified ARMZ image and all six original member hashes.</summary>
    public static ZodiacFontBank Load(byte[] prc, IReadOnlyDictionary<string, byte[]> members,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(prc);
        ArgumentNullException.ThrowIfNull(members);
        token.ThrowIfCancellationRequested();
        if (prc.Length > 16 * 1024 * 1024 || members.Count != 6)
        {
            throw new InvalidDataException("Expected one bounded PRC and exactly six Zodiac font members");
        }

        var owned = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in members)
        {
            token.ThrowIfCancellationRequested();
            if (owned.Count >= 6 || string.IsNullOrEmpty(pair.Key) || pair.Value is null ||
                pair.Value.Length > MaximumMemberBytes
                || !Expected.Any(row => row.Name.Equals(pair.Key, StringComparison.OrdinalIgnoreCase)) ||
                owned.ContainsKey(pair.Key))
            {
                throw new InvalidDataException("Invalid, duplicated or oversized Zodiac font member");
            }

            owned.Add(pair.Key, pair.Value.ToArray());
        }

        if (owned.Count != 6)
        {
            throw new InvalidDataException("Missing Zodiac font member");
        }

        foreach (var row in Expected)
        {
            if (!owned.TryGetValue(row.Name, out var bytes) || bytes.Length != row.Size)
            {
                throw new InvalidDataException("Missing or truncated Zodiac font member");
            }

            if (Hash(bytes) != row.Sha256)
            {
                throw new NotSupportedException("Unverified Zodiac font member revision");
            }
        }

        var (arm, offset, size) = ZodiacNativeData.ReadArmResource(prc.ToArray(), token);
        if (Hash(arm) != ZodiacNativeData.SupportedArmSha256)
        {
            throw new NotSupportedException("Unverified Zodiac font native revision");
        }

        return new ZodiacFontBank(arm, owned, offset, size, token);
    }

    internal static Font ParseFont(string name, ReadOnlySpan<byte> source, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (source.Length is < 14 or > MaximumMemberBytes)
        {
            throw new InvalidDataException("Unbounded Zodiac font member");
        }

        var split = BinaryPrimitives.ReadUInt32LittleEndian(source);
        if (split < 9 || split > source.Length - 5)
        {
            throw new InvalidDataException("Invalid Zodiac font stream offset");
        }

        var raw = source.ToArray();
        var at = (int)split;
        var metadata = DecodeRle40(raw.AsSpan(4, at - 4), 520, token);
        var pixels = DecodeRle40(raw.AsSpan(at), 255 * 128, token);
        if (metadata.Length != 520 || metadata[0] != 128 || metadata[1] == 0 || metadata[2] != 16 || metadata[3] != 16
            || pixels.Length != metadata[1] * 128)
        {
            throw new InvalidDataException("Unsupported Zodiac glyph header or pixel extent");
        }

        var codes = new CharacterCode[256];
        for (var i = 0; i < codes.Length; i++)
        {
            var glyph = metadata[8 + i];
            var advance = metadata[264 + i];
            if (glyph >= metadata[1])
            {
                throw new InvalidDataException("Invalid Zodiac character glyph reference");
            }

            codes[i] = new CharacterCode(i, glyph, advance, (byte)Math.Min((advance >> 1) & 127, 8));
        }

        var glyphs = new Glyph[metadata[1]];
        for (var i = 0; i < glyphs.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var selected = i;
            glyphs[i] = new Glyph(i, new SourceBytes(pixels, i * 128, 128), 16, 16,
                ReadOnly(codes.Where(code => code.GlyphIndex == selected).Select(code => code.Code).ToArray()));
        }

        return new Font(name, new SourceBytes(raw, 0, raw.Length), at,
            new CompressedStream(new SourceBytes(raw, 4, at - 4), new SourceBytes(metadata, 0, metadata.Length)),
            new CompressedStream(new SourceBytes(raw, at, raw.Length - at), new SourceBytes(pixels, 0, pixels.Length)),
            metadata, ReadOnly(codes), ReadOnly(glyphs));
    }

    internal static byte[] DecodeRle40(ReadOnlySpan<byte> source, int maximumDecoded, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (source.Length is < 4 or > MaximumMemberBytes || source[0] != 0x40)
        {
            throw new InvalidDataException("Expected a bounded native type40 stream");
        }

        var size = (int)(BinaryPrimitives.ReadUInt32LittleEndian(source) >> 8);
        if (size <= 0 || size > maximumDecoded || size > 255 * 128)
        {
            throw new InvalidDataException("Native type40 output exceeds its verified bound");
        }

        var result = new byte[size];
        var input = 4;
        var output = 0;
        while (output < size)
        {
            token.ThrowIfCancellationRequested();
            if (input >= source.Length)
            {
                throw new InvalidDataException("Truncated native type40 opcode");
            }

            var opcode = source[input++];
            var count = Math.Min((opcode & 128) != 0 ? opcode & 127 : opcode + 1, size - output);
            if ((opcode & 128) != 0)
            {
                if (input >= source.Length)
                {
                    throw new InvalidDataException("Truncated native type40 repeat");
                }

                result.AsSpan(output, count).Fill(source[input++]);
            }
            else
            {
                if (count > source.Length - input)
                {
                    throw new InvalidDataException("Truncated native type40 literal");
                }

                source.Slice(input, count).CopyTo(result.AsSpan(output));
                input += count;
            }

            output += count;
        }

        if (input != source.Length)
        {
            throw new InvalidDataException("Trailing native type40 bytes");
        }

        return result;
    }

    public Raster RenderGlyph(int fontIndex, int glyphIndex, int paletteIndex, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var font = GetFont(fontIndex);
        ValidatePalette(paletteIndex);
        if ((uint)glyphIndex >= font.GlyphCount)
        {
            throw new ArgumentOutOfRangeException(nameof(glyphIndex));
        }

        return new Raster(16, 16, RenderIndexed(font.Glyphs[glyphIndex].Source.Span, _paletteWords[paletteIndex], token),
            ReadOnly<Rectangle>([new Rectangle(glyphIndex, 0, 0, 16, 16)]));
    }

    public Raster RenderFontAtlas(int fontIndex, int paletteIndex, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var font = GetFont(fontIndex);
        ValidatePalette(paletteIndex);
        return Atlas(font.GlyphCount, 16, i => RenderGlyph(fontIndex, i, paletteIndex, token), token);
    }

    public Raster RenderIcon(int index, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if ((uint)index >= Icons.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        return new Raster(16, 16, RenderDirect(Icons[index].Source.Span, token),
            ReadOnly<Rectangle>([new Rectangle(index, 0, 0, 16, 16)]));
    }

    public Raster RenderIconAtlas(CancellationToken token = default)
    {
        return Atlas(18, 6, i => RenderIcon(i, token), token);
    }

    private static Raster Atlas(int count, int columns, Func<int, Raster> render, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var width = columns * 16;
        var height = (count + columns - 1) / columns * 16;
        var rgba = new byte[width * height * 4];
        var rectangles = new Rectangle[count];
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var cell = render(i);
            var x = i % columns * 16;
            var y = i / columns * 16;
            rectangles[i] = new Rectangle(i, x, y, 16, 16);
            for (var row = 0; row < 16; row++)
            {
                cell.Rgba.AsSpan(row * 64, 64).CopyTo(rgba.AsSpan(((y + row) * width + x) * 4));
            }
        }

        return new Raster(width, height, rgba, ReadOnly(rectangles));
    }

    internal static byte[] RenderIndexed(ReadOnlySpan<byte> pixels, ReadOnlySpan<ushort> palette,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (pixels.Length != 128 || palette.Length != 16)
        {
            throw new InvalidDataException("Expected one 16x16 indexed glyph and sixteen colors");
        }

        var rgba = new byte[1024];
        for (var i = 0; i < 256; i++)
        {
            if ((i & 15) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            var index = (pixels[i / 2] >> (i % 2 * 4)) & 15;
            if (index == 0)
            {
                continue;
            }

            var color = ConvertPaletteColor(palette[index], false);
            rgba[i * 4] = color.R;
            rgba[i * 4 + 1] = color.G;
            rgba[i * 4 + 2] = color.B;
            rgba[i * 4 + 3] = 255;
        }

        return rgba;
    }

    internal static byte[] RenderDirect(ReadOnlySpan<byte> pixels, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (pixels.Length != 512)
        {
            throw new InvalidDataException("Expected one 16x16 direct icon");
        }

        var rgba = new byte[1024];
        for (var i = 0; i < 256; i++)
        {
            if ((i & 15) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            var value = BinaryPrimitives.ReadUInt16LittleEndian(pixels.Slice(i * 2, 2));
            if (value == 0xF81F)
            {
                continue;
            }

            var (r, g, b) = Rgb(value);
            rgba[i * 4] = r;
            rgba[i * 4 + 1] = g;
            rgba[i * 4 + 2] = b;
            rgba[i * 4 + 3] = 255;
        }

        return rgba;
    }

    internal static Color ConvertPaletteColor(ushort raw, bool transparent)
    {
        var native = (ushort)(((raw & 31) << 11) | (((raw >> 5) & 31) << 6) | ((raw >> 10) & 31));
        var (r, g, b) = Rgb(native);
        return new Color(raw, native, transparent ? (byte)0 : r, transparent ? (byte)0 : g, transparent ? (byte)0 : b,
            transparent ? (byte)0 : (byte)255);
    }

    private static (byte R, byte G, byte B) Rgb(ushort value)
    {
        var r = (value >> 11) & 31;
        var g = (value >> 5) & 63;
        var b = value & 31;
        return ((byte)((r << 3) | (r >> 2)), (byte)((g << 2) | (g >> 4)), (byte)((b << 3) | (b >> 2)));
    }

    private Font GetFont(int index)
    {
        return (uint)index < Fonts.Count ? Fonts[index] : throw new ArgumentOutOfRangeException(nameof(index));
    }

    private static void ValidatePalette(int index)
    {
        if ((uint)index >= 5)
        {
            throw new ArgumentOutOfRangeException(nameof(index), "Only explicit text palettes 0..4 are supported");
        }
    }

    private static ReadOnlyCollection<T> ReadOnly<T>(T[] array)
    {
        return Array.AsReadOnly(array);
    }

    private static ushort U16(byte[] data, int at)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at, 2));
    }

    private static uint U32(byte[] data, int at)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at, 4));
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    /// <summary>Offsets are relative to the enclosing member, decoded stream or ARM image. Data returns a fresh copy.</summary>
    public sealed class SourceBytes
    {
        private readonly byte[] _carrier;

        internal SourceBytes(byte[] carrier, int offset, int size)
        {
            _carrier = carrier;
            Offset = offset;
            Size = size;
            Sha256 = Hash(carrier.AsSpan(offset, size));
        }

        public int Offset { get; }
        public int Size { get; }
        public string Sha256 { get; }
        public byte[] Data => _carrier.AsSpan(Offset, Size).ToArray();
        internal ReadOnlySpan<byte> Span => _carrier.AsSpan(Offset, Size);
    }

    public sealed record CompressedStream(SourceBytes Stored, SourceBytes Decoded);

    public readonly record struct CharacterCode(int Code, int GlyphIndex, byte RawAdvance, byte NativeAdvance);

    public sealed record Glyph(int Index, SourceBytes Source, int Width, int Height, IReadOnlyList<int> Codes);

    public sealed record Icon(int Index, SourceBytes Source, int Width, int Height);

    public readonly record struct Color(ushort Rgb555, ushort Rgb565, byte R, byte G, byte B, byte A);

    public sealed record Palette(int Index, SourceBytes Source, IReadOnlyList<Color> Colors);

    public sealed record ArmSource(string Name, SourceBytes Source);

    public sealed record FontSelector(
        int Index,
        int FontIndex,
        string Name,
        string Path,
        SourceBytes Pointer,
        SourceBytes PathSource,
        SourceBytes IconFamilySource,
        int IconMappingFamily);

    public readonly record struct IconCode(uint Code, int IconIndex);

    public sealed record IconMapping(int Family, SourceBytes Source, IReadOnlyList<IconCode> Codes);

    public readonly record struct Rectangle(int Index, int X, int Y, int Width, int Height);

    public sealed record Raster(int Width, int Height, byte[] Rgba, IReadOnlyList<Rectangle> Rectangles);

    public sealed class Font
    {
        internal Font(string name, SourceBytes source, int secondStreamOffset, CompressedStream metadata,
            CompressedStream pixels, byte[] decodedMetadata, IReadOnlyList<CharacterCode> codes,
            IReadOnlyList<Glyph> glyphs)
        {
            Name = name;
            Source = source;
            SecondStreamOffset = secondStreamOffset;
            MetadataStream = metadata;
            PixelStream = pixels;
            Header = new SourceBytes(decodedMetadata, 0, 8);
            OpaqueHeaderTail = new SourceBytes(decodedMetadata, 4, 4);
            GlyphStride = decodedMetadata[0];
            GlyphCount = decodedMetadata[1];
            Width = decodedMetadata[2];
            Height = decodedMetadata[3];
            Codes = codes;
            Glyphs = glyphs;
        }

        public string Name { get; }
        public SourceBytes Source { get; }
        public int SecondStreamOffset { get; }
        public CompressedStream MetadataStream { get; }
        public CompressedStream PixelStream { get; }
        public SourceBytes Header { get; }
        public SourceBytes OpaqueHeaderTail { get; }
        public int GlyphStride { get; }
        public int GlyphCount { get; }
        public int Width { get; }
        public int Height { get; }
        public IReadOnlyList<CharacterCode> Codes { get; }
        public IReadOnlyList<Glyph> Glyphs { get; }
        public int NativeSpaceAdvance => Codes[32].NativeAdvance >> 1;
    }
}
