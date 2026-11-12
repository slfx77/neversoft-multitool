using Slfx77.Multitool.Core.Media;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Source fonts and original two-line runtime text composition for THPS3 group6.</summary>
public sealed class GbcThps3TextCatalog
{
    public const string SupportedSha256 = GbcThps3SpriteCatalog.SupportedSha256;
    public const int FirstCodepoint = 32;
    public const int GlyphCount = 64;
    public const int MaximumLineBytes = 31;

    public const string InputPolicy =
        "Two explicit ASCII20..5F lines, at most31 bytes each, no NUL and not both empty. Native vowel replacement and trailing truncation reduce each line to64 pixels";

    public const string RuntimePolicy =
        "Source font sheets and an explicit runtime composition; no finite authored group6 frame, world placement, pending VRAM upload, controller state or timing inferred";

    private readonly byte[] _rom;
    private readonly HashSet<Source> _sources = [];

    private GbcThps3TextCatalog(byte[] rom)
    {
        _rom = rom;
        WidthTable = Register(0, 0x3A55, GlyphCount);
        Template = Register(2, 0x7463, 32);
        FontSheets = Array.AsReadOnly(Enumerable.Range(0, 2).Select(sheet => new FontSheet(sheet,
            Register(0x2D, 0x6A5F + sheet * 1024, 1024),
            Array.AsReadOnly(Enumerable.Range(FirstCodepoint, GlyphCount).Select(code => new Glyph(code, Width(code),
                Register(0x2D, 0x6A5F + sheet * 1024 + (code - FirstCodepoint) * 16, 16))).ToArray()))).ToArray());
        Styles = Array.AsReadOnly(Enumerable.Range(0, 4).Select(style => new PaletteStyle(style,
            Register(2, 0x76E2 + style * 6, 6))).ToArray());
        SourceEvidence = Array.AsReadOnly<Evidence>(
        [
            new Evidence("Glyph width-table end is the independently referenced TOTAL string", Register(0, 0x3A95, 6)),
            new Evidence("Native width and glyph compositor", Register(0, 0x3903, 0x152)),
            new Evidence("Two-line shortening, template construction, upload and palette selection",
                Register(2, 0x75D5, 0x12D))
        ]);
        Sources = Array.AsReadOnly(
            _sources.OrderBy(source => source.RomOffset).ThenBy(source => source.Bytes).ToArray());
    }

    public string RomSha256 => SupportedSha256;
    public Source WidthTable { get; }
    public Source Template { get; }
    public IReadOnlyList<FontSheet> FontSheets { get; }
    public IReadOnlyList<PaletteStyle> Styles { get; }
    public IReadOnlyList<Evidence> SourceEvidence { get; }
    public IReadOnlyList<Source> Sources { get; }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return GbcThps3SpriteCatalog.IsSupported(rom);
    }

    public static GbcThps3TextCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != GbcThps3SpriteCatalog.SupportedRomBytes)
        {
            throw new InvalidDataException("Unsupported THPS3 font cartridge size");
        }

        var snapshot = rom.ToArray();
        if (!IsSupported(snapshot))
        {
            throw new InvalidDataException("Unverified THPS3 font cartridge");
        }

        GbcCartridgeHeader.Read(snapshot);
        var catalog = new GbcThps3TextCatalog(snapshot);
        token.ThrowIfCancellationRequested();
        return catalog;
    }

    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!_sources.Contains(source))
        {
            throw new ArgumentException("Unregistered THPS3 font source", nameof(source));
        }

        return _rom.AsSpan(source.RomOffset, source.Bytes).ToArray();
    }

    public byte[] ReadGlyphSource(int sheet, int codepoint)
    {
        return ReadSource(GetGlyph(sheet, codepoint).Source);
    }

    public byte[] ReadFontSource(int sheet)
    {
        return ReadSource(GetSheet(sheet).Source);
    }

    public byte[] ReadStyleSource(int style)
    {
        return ReadSource(GetStyle(style).Source);
    }

    public byte[] ReadNativePalette(int style)
    {
        var source = ReadStyleSource(style);
        var palette = new byte[10];
        palette[0] = 1;
        source.CopyTo(palette, 4);
        return palette;
    }

    public Composition ComposeText(string firstLine, string secondLine, int style = 0,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        GetStyle(style);
        ValidateLine(firstLine);
        ValidateLine(secondLine);
        if (firstLine.Length + secondLine.Length == 0)
        {
            throw new ArgumentException("Both-empty input has no bounded native text sprite");
        }

        var original = new[] { firstLine, secondLine };
        var effective = new string[2];
        var widths = new int[2];
        var events = new List<Shortening>();
        for (var row = 0; row < 2; row++)
        {
            var line = original[row];
            while (Measure(line) > 64)
            {
                token.ThrowIfCancellationRequested();
                var vowel = line.IndexOfAny(['A', 'E', 'I', 'O', 'U']);
                if (vowel < 0)
                {
                    events.Add(new Shortening(row, "truncate", line.Length - 1, (byte)line[^1], null));
                    line = line[..^1];
                }
                else
                {
                    events.Add(new Shortening(row, "replaceVowel", vowel, (byte)line[vowel], 39));
                    line = line[..vowel] + "'" + line[(vowel + 1)..];
                }
            }

            effective[row] = line;
            widths[row] = Measure(line);
        }

        var pieces = (widths.Max() + 7) / 8;
        var art = new byte[pieces * 32];
        for (var row = 0; row < 2; row++)
        {
            BlitLine(effective[row], widths[row], pieces, row, art, token);
        }

        var template = ReadSource(Template);
        template[1] = (byte)(pieces * 8 - 1);
        template[4] = (byte)pieces;
        return new Composition(original, effective, widths, pieces, style, events, template, art,
            ReadNativePalette(style));
    }

    public DecodedImage RenderGlyph(int sheet, int codepoint, int style = 0, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var glyph = ReadGlyphSource(sheet, codepoint);
        var colors = Colors(ReadNativePalette(style));
        var imagePixels = new byte[checked((8) * (8) * 4)];
        var image = new DecodedImage(8, 8, imagePixels);
        Draw(imagePixels, image.Width, image.Height, glyph, colors, 0, 0);
        return image;
    }

    public DecodedImage RenderAtlas(int sheet, int style = 0, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var source = ReadFontSource(sheet);
        var colors = Colors(ReadNativePalette(style));
        var imagePixels = new byte[checked((64) * (64) * 4)];
        var image = new DecodedImage(64, 64, imagePixels);
        for (var glyph = 0; glyph < 64; glyph++)
        {
            token.ThrowIfCancellationRequested();
            Draw(imagePixels, image.Width, image.Height, source.AsSpan(glyph * 16, 16), colors, glyph % 8 * 8, glyph / 8 * 8);
        }

        return image;
    }

    public DecodedImage RenderText(string firstLine, string secondLine, int style = 0, byte flip = 0,
        CancellationToken token = default)
    {
        return RenderComposition(ComposeText(firstLine, secondLine, style, token), flip, token);
    }

    public DecodedImage RenderComposition(Composition composition, byte flip = 0, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(composition);
        var layout = composition.GetLayout(flip);
        var art = composition.ReadArt();
        var colors = Colors(composition.ReadNativePalette());
        var imagePixels = new byte[checked((layout.PixelWidth) * (layout.PixelHeight) * 4)];
        var image = new DecodedImage(layout.PixelWidth, layout.PixelHeight, imagePixels);
        for (var piece = 0; piece < composition.PieceCount; piece++)
        {
            for (var row = 0; row < 2; row++)
            {
                token.ThrowIfCancellationRequested();
                Draw(imagePixels, image.Width, image.Height, art.AsSpan(piece * 32 + row * 16, 16), colors, piece * 8, row * 8, flip);
            }
        }

        return image;
    }

    private void BlitLine(string line, int width, int pieces, int row, byte[] output, CancellationToken token)
    {
        var x = (pieces * 8 - width) / 2 + row * 64;
        foreach (var character in line)
        {
            token.ThrowIfCancellationRequested();
            var advance = Width(character);
            if (character == ' ' || advance == 0)
            {
                x += 3;
                continue;
            }

            var glyph = ReadGlyphSource(row, character);
            var offset = ((((x * 2) & 0xF0) * 2) & 255) + ((x & 64) != 0 ? 16 : 0);
            var shift = x & 7;
            for (var index = 0; index < 16; index++)
            {
                var value = glyph[index];
                var target = offset + index;
                if (shift == 0)
                {
                    output[target] = (byte)((output[target] & 0x80) | value);
                }
                else if (value != 0)
                {
                    var mask = (255 << (7 - shift)) & 255;
                    output[target] = (byte)((output[target] & mask) | (value >> shift));
                    var spill = (value << (8 - shift)) & 255;
                    if (spill != 0)
                    {
                        output[target + 32] = (byte)spill;
                    }
                }
            }

            x += advance - 1;
        }
    }

    private int Measure(string line)
    {
        var width = 0;
        foreach (var character in line)
        {
            var stored = Width(character);
            width += stored == 0 ? 3 : stored - 1;
        }

        return width == 0 ? 0 : width + 1;
    }

    private byte Width(int codepoint)
    {
        return _rom[0x3A55 + codepoint - 32];
    }

    private static void ValidateLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.Length > MaximumLineBytes || line.Any(value => value is < ' ' or > '_'))
        {
            throw new ArgumentException("THPS3 text requires at most31 ASCII20..5F characters per line", nameof(line));
        }
    }

    private FontSheet GetSheet(int sheet)
    {
        return (uint)sheet < FontSheets.Count
            ? FontSheets[sheet]
            : throw new ArgumentOutOfRangeException(nameof(sheet));
    }

    private Glyph GetGlyph(int sheet, int codepoint)
    {
        return codepoint is >= 32 and < 96
            ? GetSheet(sheet).Glyphs[codepoint - 32]
            : throw new ArgumentOutOfRangeException(nameof(codepoint));
    }

    private PaletteStyle GetStyle(int style)
    {
        return (uint)style < Styles.Count
            ? Styles[style]
            : throw new ArgumentOutOfRangeException(nameof(style));
    }

    private Source Register(int bank, int address, int count)
    {
        var offset = bank == 0 ? address : bank * 16384 + address - 16384;
        var source = new Source((byte)bank, (ushort)address, offset, count,
            Convert.ToHexStringLower(SHA256.HashData(_rom.AsSpan(offset, count))));
        _sources.Add(source);
        return source;
    }

    private static (byte R, byte G, byte B, byte A)[] Colors(byte[] palette)
    {
        var colors = new (byte R, byte G, byte B, byte A)[4];
        for (var color = 1; color < 4; color++)
        {
            var offset = 1 + (color - 1) * 3;
            colors[color] =
                GbcGraphics.DecodeColor((ushort)(palette[offset] | (palette[offset + 1] << 5) |
                                                 (palette[offset + 2] << 10)));
        }

        return colors;
    }

    private static void Draw(Span<byte> imagePixels, int width, int height, ReadOnlySpan<byte> tile,
        (byte R, byte G, byte B, byte A)[] colors, int left, int top,
        byte flip = 0)
    {
        Span<byte> indices = stackalloc byte[64];
        GbcGraphics.DecodeTile(tile, indices);
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var targetX = (flip & 32) != 0 ? width - 1 - left - x : left + x;
                var targetY = (flip & 64) != 0 ? height - 1 - top - y : top + y;
                GbcGraphics.WriteColor(imagePixels.Slice((targetY * width + targetX) * 4, 4), colors[indices[y * 8 + x]]);
            }
        }
    }

    public sealed record Source(byte Bank, ushort Address, int RomOffset, int Bytes, string Sha256);

    public sealed record Glyph(int Codepoint, byte StoredWidth, Source Source)
    {
        public int Advance => StoredWidth == 0 ? 3 : StoredWidth - 1;
    }

    public sealed record FontSheet(int Index, Source Source, IReadOnlyList<Glyph> Glyphs);

    public sealed record PaletteStyle(int Index, Source Source);

    public sealed record Evidence(string Role, Source Source);

    public sealed record Shortening(int Line, string Kind, int Index, byte Original, byte? Replacement);

    public sealed record Layout(int PixelWidth, int PixelHeight, int PixelOriginOffsetX, int PixelOriginOffsetY)
    {
        public int ObjectAnchorX => -PixelOriginOffsetX;
        public int ObjectAnchorY => -PixelOriginOffsetY;
        public int MinimumOamOffsetX => PixelOriginOffsetX + 8;
        public int MinimumOamOffsetY => PixelOriginOffsetY + 16;
    }

    public sealed class Composition
    {
        private readonly byte[] _art;
        private readonly byte[] _palette;
        private readonly byte[] _template;

        internal Composition(string[] original, string[] effective, int[] widths, int pieces, int style,
            List<Shortening> shortening, byte[] template, byte[] art, byte[] palette)
        {
            OriginalLines = Array.AsReadOnly((string[])original.Clone());
            EffectiveLines = Array.AsReadOnly((string[])effective.Clone());
            LineWidths = Array.AsReadOnly((int[])widths.Clone());
            ShorteningEvents = Array.AsReadOnly(shortening.ToArray());
            PieceCount = pieces;
            StyleIndex = style;
            _template = (byte[])template.Clone();
            _art = (byte[])art.Clone();
            _palette = (byte[])palette.Clone();
        }

        public IReadOnlyList<string> OriginalLines { get; }
        public IReadOnlyList<string> EffectiveLines { get; }
        public IReadOnlyList<int> LineWidths { get; }
        public IReadOnlyList<Shortening> ShorteningEvents { get; }
        public int PieceCount { get; }
        public int MeasuredWidth => LineWidths.Max();
        public int StyleIndex { get; }

        public byte[] ReadFullTemplate()
        {
            return (byte[])_template.Clone();
        }

        public byte[] ReadActiveTemplate()
        {
            return _template.AsSpan(0, 8 + PieceCount * 3).ToArray();
        }

        public byte[] ReadArt()
        {
            return (byte[])_art.Clone();
        }

        public byte[] ReadNativePalette()
        {
            return (byte[])_palette.Clone();
        }

        private static void ValidateFlip(byte flip)
        {
            if ((flip & ~0x60) != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(flip));
            }
        }

        public Layout GetLayout(byte flip = 0)
        {
            ValidateFlip(flip);
            var width = PieceCount * 8;
            return new Layout(width, 16, (flip & 32) != 0 ? 32 - width : 0, (flip & 64) != 0 ? 0 : 16);
        }
    }
}
