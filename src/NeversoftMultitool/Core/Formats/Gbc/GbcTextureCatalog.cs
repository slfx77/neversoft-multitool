using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Texture-facing default images retain existing bitmap/sprite indices;
///     additional source families append after them. Inspection-only records stay in title
///     catalogs and the source-preserving CLI, not the texture list.
/// </summary>
public sealed class GbcTextureCatalog
{
    public const int MaximumEntries = 10000;
    public const int Thps2GenericDefaultFrameCount = 70;
    public const int Thps2GenericMenuContextIndex = 52;
    public const int Thps2GenericHudContextStart = 53;
    public const int Thps1GenericContextIndex = 7;
    public const int Thps2Kind1ContextIndex = 66;
    public const int Thps1Template2ContextIndex = 8;
    public const int Thps2Kind1OptionsContextIndex = 67;
    public const int Thps2Kind1ProgressContextIndex = 68;

    public const string Scope =
        "Source-owned bitmap backgrounds, default-appearance isolated sprite frames and bounded font atlases; dynamic text, other cartridge graphics, whole-scene composition and animation scheduling remain outside this image list";

    private GbcTextureCatalog(GbcBitmapCatalog bitmaps, GbcThps1SpriteCatalog? thps1, GbcThps2SpriteCatalog? thps2,
        GbcThps3SpriteCatalog? thps3, GbcThps3TextCatalog? text, GbcThps2GenericSpriteCatalog? generic,
        GbcThps1GenericSpriteCatalog? thps1Generic, GbcThps2Kind1WidgetCatalog? widgets,
        GbcThps1Template2SpriteCatalog? template2, GbcThps2Kind1MenuCatalog? menus)
    {
        Bitmaps = bitmaps;
        Thps1Sprites = thps1;
        Thps2Sprites = thps2;
        Thps3Sprites = thps3;
        Thps3Text = text;
        Thps2GenericSprites = generic;
        Thps1GenericSprites = thps1Generic;
        Thps2Kind1Widgets = widgets;
        Thps1Template2Sprites = template2;
        Thps2Kind1Menus = menus;
        var entries = bitmaps.Entries.Where(bitmap => bitmap.SourceKind != "extra-scrolling")
            .Select(bitmap => new Entry(bitmap.Index, "bitmap", $"bitmaps/{bitmap.Name}",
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

        foreach (var bitmap in bitmaps.Entries.Where(bitmap => bitmap.SourceKind == "extra-scrolling"))
        {
            entries.Add(new Entry(entries.Count, "bitmap", $"bitmaps/{bitmap.Name}", bitmap.Width, bitmap.Height,
                bitmap.Index, bitmap.SourceKind, bitmap.SourceIndex, TilemapX: bitmap.TilemapX, TilemapY: bitmap.TilemapY));
        }

        if (generic is not null)
        {
            foreach (var frame in generic.Frames.Where(frame => frame.Family == GbcThps2GenericSpriteCatalog.Family.MenuIcons))
            {
                AddGenericFrame(frame, Thps2GenericMenuContextIndex, $"sprites/generic/menu/frame_{frame.FrameIndex:D3}", null);
            }

            for (var character = 0; character < 13; character++)
            {
                foreach (var frame in generic.Frames.Where(frame => frame.Family == GbcThps2GenericSpriteCatalog.Family.GameplayHud))
                {
                    AddGenericFrame(frame, Thps2GenericHudContextStart + character,
                        $"sprites/generic/hud/character_{character:D2}/clothing_0/frame_{frame.FrameIndex:D3}", 0);
                }
            }
        }

        if (thps1Generic is not null)
        {
            foreach (var frame in thps1Generic.Frames)
            {
                AddFixedGenericFrame(frame.FrameIndex, Thps1GenericContextIndex,
                    $"sprites/generic/group_0/template_04/frame_{frame.FrameIndex:D3}", "source-bound-group0-sprite",
                    frame.SourceBounds.Left, frame.SourceBounds.Top, frame.SourceBounds.Width, frame.SourceBounds.Height);
            }
        }

        if (widgets is not null)
        {
            foreach (var frame in widgets.Frames)
            {
                AddFixedGenericFrame(frame.FrameIndex, Thps2Kind1ContextIndex,
                    $"sprites/generic/group_1/frame_{frame.FrameIndex:D3}", "source-bound-kind1-widget",
                    frame.SourceBounds.Left, frame.SourceBounds.Top, frame.SourceBounds.Width, frame.SourceBounds.Height);
            }
        }

        if (template2 is not null)
        {
            foreach (var frame in template2.Frames)
            {
                AddFixedGenericFrame(frame.FrameIndex, Thps1Template2ContextIndex,
                    $"sprites/generic/group_0/template_02/frame_{frame.FrameIndex:D3}", "source-bound-group0-sprite",
                    frame.SourceBounds.Left, frame.SourceBounds.Top, frame.SourceBounds.Width, frame.SourceBounds.Height);
            }
        }

        if (menus is not null)
        {
            foreach (var frame in menus.Frames)
            {
                var options = frame.Family == GbcThps2Kind1MenuCatalog.Family.Options;
                AddFixedGenericFrame(frame.FrameIndex, options ? Thps2Kind1OptionsContextIndex : Thps2Kind1ProgressContextIndex,
                    $"sprites/generic/group_1/{(options ? "options" : "progress")}/frame_{frame.FrameIndex:D3}", "source-bound-kind1-menu",
                    frame.SourceBounds.Left, frame.SourceBounds.Top, frame.SourceBounds.Width, frame.SourceBounds.Height);
            }
        }

        void AddFixedGenericFrame(int frameIndex, int contextIndex, string name, string kind,
            int left, int top, int width, int height)
        {
            entries.Add(new Entry(entries.Count, "sprite", name, width, height,
                SourceKind: kind, ContextIndex: contextIndex, FrameIndex: frameIndex, SourceFrameIndex: frameIndex,
                MinimumOamOffsetX: left, MinimumOamOffsetY: top, PixelOriginOffsetX: left - 8, PixelOriginOffsetY: top - 16,
                ObjectAnchorX: 8 - left, ObjectAnchorY: 16 - top));
        }

        void AddGenericFrame(GbcThps2GenericSpriteCatalog.Frame frame, int contextIndex, string name, int? clothing)
        {
            var bounds = frame.SourceBounds;
            entries.Add(new Entry(entries.Count, "sprite", name, frame.PreviewWidth, frame.PreviewHeight,
                SourceKind: frame.IsEmpty ? "source-bound-empty-generic-sprite" : "source-bound-generic-sprite",
                ContextIndex: contextIndex, FrameIndex: frame.FrameIndex, SourceFrameIndex: frame.FrameIndex, ClothingIndex: clothing,
                MinimumOamOffsetX: frame.IsEmpty ? null : bounds.Left, MinimumOamOffsetY: frame.IsEmpty ? null : bounds.Top,
                PixelOriginOffsetX: frame.IsEmpty ? null : bounds.Left - 8, PixelOriginOffsetY: frame.IsEmpty ? null : bounds.Top - 16,
                ObjectAnchorX: frame.IsEmpty ? null : 8 - bounds.Left, ObjectAnchorY: frame.IsEmpty ? null : 16 - bounds.Top));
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
    public GbcThps2GenericSpriteCatalog? Thps2GenericSprites { get; }
    public GbcThps1GenericSpriteCatalog? Thps1GenericSprites { get; }
    public GbcThps2Kind1WidgetCatalog? Thps2Kind1Widgets { get; }
    public GbcThps1Template2SpriteCatalog? Thps1Template2Sprites { get; }
    public GbcThps2Kind1MenuCatalog? Thps2Kind1Menus { get; }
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
            GbcThps1SpriteCatalog.RenderableFrameCount + 5,
            GbcThps2SpriteCatalog.BodyFrameCount + Thps2GenericDefaultFrameCount + 17,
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
            bitmaps.Thps3 is not null ? GbcThps3TextCatalog.Load(rom, token) : null,
            bitmaps.Thps2 is not null ? GbcThps2GenericSpriteCatalog.Load(rom, token) : null,
            bitmaps.Thps1 is not null ? GbcThps1GenericSpriteCatalog.Load(rom, token) : null,
            bitmaps.Thps2 is not null ? GbcThps2Kind1WidgetCatalog.Load(rom, token) : null,
            bitmaps.Thps1 is not null ? GbcThps1Template2SpriteCatalog.Load(rom, token) : null,
            bitmaps.Thps2 is not null ? GbcThps2Kind1MenuCatalog.Load(rom, token) : null);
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

        if (entry.SourceKind == "source-bound-group0-sprite")
        {
            return entry.ContextIndex == Thps1Template2ContextIndex
                ? Thps1Template2Sprites!.RenderFrame(entry.SourceFrameIndex!.Value, token)
                : Thps1GenericSprites!.RenderFrame(entry.SourceFrameIndex!.Value, token);
        }

        if (entry.SourceKind == "source-bound-kind1-menu")
        {
            return Thps2Kind1Menus!.RenderFrame(entry.SourceFrameIndex!.Value, token);
        }

        if (entry.SourceKind == "source-bound-kind1-widget")
        {
            return Thps2Kind1Widgets!.RenderFrame(entry.SourceFrameIndex!.Value, token);
        }

        if (Thps1Sprites is not null)
        {
            return Thps1Sprites.RenderFrame(entry.ContextIndex!.Value, entry.FrameIndex!.Value, 0, token);
        }

        if (entry.SourceKind is "source-bound-generic-sprite" or "source-bound-empty-generic-sprite")
        {
            var character = entry.ContextIndex == Thps2GenericMenuContextIndex ? 0
                : entry.ContextIndex!.Value - Thps2GenericHudContextStart;
            return Thps2GenericSprites!.RenderFrame(entry.SourceFrameIndex!.Value, character, 0, token);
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

        public string CoordinatePolicy => SourceKind switch
        {
            "source-bound-empty-generic-sprite" => "Empty source geometry; artificial transparent 1x1 preview with no object anchor or placement",
            "source-bound-generic-sprite" or "source-bound-group0-sprite" or "source-bound-kind1-widget" or "source-bound-kind1-menu" =>
                "Complete source piece bounds normalized for preview; original OAM object anchor retained, without game position or controller visibility",
            _ => Kind switch
            {
                "sprite" => "Isolated source canvas with original object anchor; no automatic recentering, world position or viewport clipping",
                "font" => "64 source glyph slots in an 8 by 8 atlas grid; no object anchor or dynamic text layout",
                _ => "Authored bitmap rectangle; tilemap origin is retained separately"
            }
        };
    }
}
