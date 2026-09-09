using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Texture-facing default images: existing bitmap entries first, followed by
///     verified isolated sprite frames. Inspection-only records stay in title
///     catalogs and the source-preserving CLI, not the texture list.
/// </summary>
public sealed class GbcTextureCatalog
{
    public const int MaximumEntries = 10000;

    public const string Scope =
        "Source-owned bitmap backgrounds, default-appearance isolated sprite frames and bounded font atlases; dynamic text, other cartridge graphics, whole-scene composition and animation scheduling remain outside this image list";

    private GbcTextureCatalog(GbcBitmapCatalog bitmaps, GbcThps1SpriteCatalog? thps1, GbcThps2SpriteCatalog? thps2,
        GbcThps3SpriteCatalog? thps3, GbcThps3TextCatalog? text)
    {
        Bitmaps = bitmaps;
        Thps1Sprites = thps1;
        Thps2Sprites = thps2;
        Thps3Sprites = thps3;
        Thps3Text = text;
        var entries = bitmaps.Entries.Select(bitmap => new Entry(bitmap.Index, "bitmap", $"bitmaps/{bitmap.Name}",
            bitmap.Width, bitmap.Height,
            bitmap.Index, bitmap.SourceKind, bitmap.SourceIndex,
            TilemapX: bitmap.TilemapX, TilemapY: bitmap.TilemapY)).ToList();
        if (thps1 is not null)
        {
            foreach (var context in thps1.Contexts)
            {
                foreach (var frame in context.Frames)
                {
                    entries.Add(new Entry(entries.Count, "sprite", $"sprites/{context.Name}/clothing_0/{frame.Name}",
                    frame.PixelWidth, frame.PixelHeight,
                    SourceKind: "source-bound-sprite", ContextIndex: context.Index, FrameIndex: frame.Index,
                    SourceFrameIndex: frame.SourceFrameIndex, ClothingIndex: 0,
                    MinimumOamOffsetX: frame.MinimumOamOffsetX, MinimumOamOffsetY: frame.MinimumOamOffsetY,
                    PixelOriginOffsetX: frame.PixelOriginOffsetX, PixelOriginOffsetY: frame.PixelOriginOffsetY,
                    ObjectAnchorX: frame.ObjectAnchorX, ObjectAnchorY: frame.ObjectAnchorY));
                }
            }
        }

        if (thps2 is not null)
        {
            foreach (var context in thps2.Contexts)
            {
                foreach (var frame in context.Frames)
                {
                    entries.Add(new Entry(entries.Count, "sprite", $"sprites/{context.Name}/clothing_0/{frame.Name}",
                    frame.PixelWidth, frame.PixelHeight,
                    SourceKind: "source-bound-sprite", ContextIndex: context.Index, FrameIndex: frame.Index,
                    SourceFrameIndex: frame.Index, ClothingIndex: 0,
                    MinimumOamOffsetX: frame.MinimumOamOffsetX, MinimumOamOffsetY: frame.MinimumOamOffsetY,
                    PixelOriginOffsetX: frame.PixelOriginOffsetX, PixelOriginOffsetY: frame.PixelOriginOffsetY,
                    ObjectAnchorX: frame.ObjectAnchorX, ObjectAnchorY: frame.ObjectAnchorY));
                }
            }
        }

        if (thps3 is not null)
        {
            foreach (var context in thps3.Contexts)
            {
                foreach (var frame in context.Frames)
                {
                    entries.Add(new Entry(entries.Count, "sprite", $"sprites/{context.Name}/default_palette/{frame.Name}",
                    frame.PixelWidth, frame.PixelHeight,
                    SourceKind: "source-bound-sprite", ContextIndex: context.Index, FrameIndex: frame.Index,
                    SourceFrameIndex: frame.SourceFrameIndex,
                    MinimumOamOffsetX: frame.MinimumOamOffsetX, MinimumOamOffsetY: frame.MinimumOamOffsetY,
                    PixelOriginOffsetX: frame.PixelOriginOffsetX, PixelOriginOffsetY: frame.PixelOriginOffsetY,
                    ObjectAnchorX: frame.ObjectAnchorX, ObjectAnchorY: frame.ObjectAnchorY));
                }
            }
        }

        if (text is not null)
        {
            foreach (var styleIndex in text.Styles.Select(static style => style.Index))
            {
                foreach (var sheetIndex in text.FontSheets.Select(static sheet => sheet.Index))
                {
                    entries.Add(new Entry(entries.Count, "font", $"fonts/sheet_{sheetIndex}_style_{styleIndex}", 64, 64,
                    SourceKind: $"source-font-sheet-{sheetIndex}-style-{styleIndex}", FontSheetIndex: sheetIndex,
                    PaletteStyleIndex: styleIndex));
                }
            }
        }

        if (entries.Count > MaximumEntries ||
            entries.Select(entry => entry.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Count)
        {
            throw new InvalidDataException("GBC image catalog exceeds its count or unique-name bound");
        }

        Entries = entries.AsReadOnly();
    }

    public GbcBitmapCatalog Bitmaps { get; }
    public GbcThps1SpriteCatalog? Thps1Sprites { get; }
    public GbcThps2SpriteCatalog? Thps2Sprites { get; }
    public GbcThps3SpriteCatalog? Thps3Sprites { get; }
    public GbcThps3TextCatalog? Thps3Text { get; }
    public IReadOnlyList<Entry> Entries { get; }
    public string TitleId => Bitmaps.TitleId;
    public string TitleLabel => Bitmaps.TitleLabel;
    public string RomSha256 => Bitmaps.RomSha256;
    public int BitmapCount => Bitmaps.Entries.Count;
    public int SpriteFrameCount => Entries.Count(entry => entry.Kind == "sprite");
    public int FontAtlasCount => Entries.Count(entry => entry.Kind == "font");
    public string FormatLabel => Label(TitleLabel, BitmapCount, SpriteFrameCount, FontAtlasCount);

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return GbcBitmapCatalog.IsSupported(rom);
    }

    /// <summary>Probe label without decoding thousands of sprite artwork records.</summary>
    public static string Describe(ReadOnlySpan<byte> rom)
    {
        var bitmaps = GbcBitmapCatalog.Load(rom);
        var sprites = bitmaps.Which(
            GbcThps1SpriteCatalog.RenderableFrameCount,
            GbcThps2SpriteCatalog.BodyFrameCount,
            GbcThps3SpriteCatalog.RenderableFrameCount);
        return Label(bitmaps.TitleLabel, bitmaps.Entries.Count, sprites, bitmaps.Thps3 is null ? 0 : 8);
    }

    public static GbcTextureCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var bitmaps = GbcBitmapCatalog.Load(rom, token);
        return new GbcTextureCatalog(bitmaps, bitmaps.Thps1 is not null ? GbcThps1SpriteCatalog.Load(rom, token) : null,
            bitmaps.Thps2 is not null ? GbcThps2SpriteCatalog.Load(rom, token) : null,
            bitmaps.Thps3 is not null ? GbcThps3SpriteCatalog.Load(rom, token) : null,
            bitmaps.Thps3 is not null ? GbcThps3TextCatalog.Load(rom, token) : null);
    }

    public Image<Rgba32> Render(int index, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if ((uint)index >= Entries.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        var entry = Entries[index];
        if (entry.BitmapIndex is { } bitmap)
        {
            return Bitmaps.Render(bitmap, token);
        }

        if (entry.FontSheetIndex is { } sheet)
        {
            return Thps3Text!.RenderAtlas(sheet, entry.PaletteStyleIndex!.Value, token);
        }

        if (Thps1Sprites is not null)
        {
            return Thps1Sprites.RenderFrame(entry.ContextIndex!.Value, entry.FrameIndex!.Value, 0, token);
        }

        return Thps2Sprites is not null
            ? Thps2Sprites.RenderFrame(entry.ContextIndex!.Value, entry.FrameIndex!.Value, 0, token)
            : Thps3Sprites!.RenderFrame(entry.ContextIndex!.Value, entry.FrameIndex!.Value, token);
    }

    private static string Label(string title, int bitmaps, int sprites, int fonts)
    {
        return
            $"{title} GBC images ({bitmaps} backgrounds, {sprites} sprite frames{(fonts == 0 ? "" : $", {fonts} font atlases")})";
    }

    public sealed record Entry(
        int Index,
        string Kind,
        string Name,
        int Width,
        int Height,
        int? BitmapIndex = null,
        string? SourceKind = null,
        int? SourceMapIndex = null,
        int? ContextIndex = null,
        int? FrameIndex = null,
        int? SourceFrameIndex = null,
        int? ClothingIndex = null,
        int? MinimumOamOffsetX = null,
        int? MinimumOamOffsetY = null,
        int? PixelOriginOffsetX = null,
        int? PixelOriginOffsetY = null,
        int? ObjectAnchorX = null,
        int? ObjectAnchorY = null,
        int? TilemapX = null,
        int? TilemapY = null,
        int? FontSheetIndex = null,
        int? PaletteStyleIndex = null)
    {
        public string RelativePngPath => Name + ".png";

        public string CoordinatePolicy => Kind switch
        {
            "sprite" => "Isolated source canvas with original object anchor; no automatic recentering, world position or viewport clipping",
            "font" => "64 source glyph slots in an 8 by 8 atlas grid; no object anchor or dynamic text layout",
            _ => "Authored bitmap rectangle; tilemap origin is retained separately"
        };
    }
}
