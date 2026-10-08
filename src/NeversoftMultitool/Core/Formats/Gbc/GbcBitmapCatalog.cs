using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Common bitmap selection for the source-proven THPS1, THPS2 and THPS3 image owners.</summary>
public sealed class GbcBitmapCatalog
{
    private GbcBitmapCatalog(GbcThps1ScreenCatalog? thps1, GbcThps2ScreenCatalog? thps2,
        GbcThps3BitmapCatalog? thps3, GbcThps2HighColorCatalog? highColor = null,
        GbcThps3HighColorCatalog? thps3HighColor = null, GbcThps1ExtraScrollingCatalog? thps1ExtraScrolling = null)
    {
        Thps1 = thps1;
        Thps2 = thps2;
        Thps3 = thps3;
        Thps2HighColor = highColor;
        Thps3HighColor = thps3HighColor;
        Thps1ExtraScrolling = thps1ExtraScrolling;
        Entry[] entries;
        if (thps1 != null)
        {
            entries = thps1.Screens.Select((screen, index) =>
            {
                var map = thps1.Maps[screen.MapIndex];
                return new Entry(index, screen.MapIndex, screen.Name, map.WidthTiles * 8, map.HeightTiles * 8,
                    map.XTiles, map.YTiles);
            }).ToArray();
        }
        else if (thps2 != null)
        {
            entries = thps2.Screens.Select((screen, index) =>
                {
                    var map = thps2.Maps[screen.MapIndex];
                    return new Entry(index, screen.MapIndex, screen.Name, map.WidthTiles * 8, map.HeightTiles * 8,
                        map.XTiles, map.YTiles);
                }).ToArray();
        }
        else
        {
            entries = thps3!.Bitmaps.Select(bitmap =>
                    new Entry(bitmap.Index, bitmap.Index, bitmap.Name, 160, 144, 0, 0, "bitmap")).ToArray();
        }
        if (highColor != null)
        {
            entries =
            [
                .. entries, new Entry(entries.Length, 0, "highcolor_title", GbcThps2HighColorCatalog.Width,
                    GbcThps2HighColorCatalog.Height, 0, 0, "high-color")
            ];
        }

        if (thps3HighColor != null)
        {
            var start = entries.Length;
            entries =
            [
                .. entries, .. thps3HighColor.Pictures.Select(picture => new Entry(start + picture.Index,
                    picture.Index, picture.Name, GbcThps3HighColorCatalog.Width, GbcThps3HighColorCatalog.Height, 0, 0,
                    "high-color"))
            ];
        }

        if (thps1ExtraScrolling != null)
        {
            var start = entries.Length;
            entries =
            [
                .. entries, .. thps1ExtraScrolling.Backgrounds.Select(background => new Entry(start + background.Index,
                    background.MapIndex, background.Name, background.PixelWidth, background.PixelHeight, 0, 0,
                    "extra-scrolling"))
            ];
        }

        Entries = Array.AsReadOnly(entries);
    }

    public GbcThps1ScreenCatalog? Thps1 { get; }
    public GbcThps1ExtraScrollingCatalog? Thps1ExtraScrolling { get; }
    public GbcThps2ScreenCatalog? Thps2 { get; }
    public GbcThps2HighColorCatalog? Thps2HighColor { get; }
    public GbcThps3BitmapCatalog? Thps3 { get; }
    public GbcThps3HighColorCatalog? Thps3HighColor { get; }
    public IReadOnlyList<Entry> Entries { get; }
    public string TitleId => Which("thps-gbc", "thps2-gbc", "thps3-gbc");
    public string TitleLabel => Which("THPS1", "THPS2", "THPS3");
    public string RomSha256 => Thps1?.RomSha256 ?? Thps2?.RomSha256 ?? Thps3!.RomSha256;

    public string RasterPolicy => Which(
        GbcThps1ScreenCatalog.RasterPolicy + " Additional source-owned scrolling backgrounds retain their complete authored 512x512 maps before live camera placement, sprites or overlays.",
        "Source-owned ordinary CGB map layers plus one high-color title with its ROM scanline palette-half schedule; authored pixels before live fades, sprites or scene overlays",
        "Source-owned ordinary CGB bitmaps plus three high-color backgrounds with native scanline palette halves; authored backgrounds before scene overlays, with separate title-prompt source metadata");

    /// <summary>
    ///     Exactly one of the three catalogs is loaded, so every per-title value is
    ///     selected the same way. Stated once here rather than repeated as a chain
    ///     of conditionals at each property.
    /// </summary>
    internal T Which<T>(T thps1, T thps2, T thps3)
    {
        if (Thps1 != null)
        {
            return thps1;
        }

        return Thps2 != null ? thps2 : thps3;
    }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return GbcThps1ScreenCatalog.IsSupported(rom) || GbcThps2ScreenCatalog.IsSupported(rom) ||
               GbcThps3BitmapCatalog.IsSupported(rom);
    }

    public static GbcBitmapCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (GbcThps1ScreenCatalog.IsSupported(rom))
        {
            return new GbcBitmapCatalog(GbcThps1ScreenCatalog.Load(rom, token), null, null,
                thps1ExtraScrolling: GbcThps1ExtraScrollingCatalog.Load(rom, token));
        }

        if (GbcThps2ScreenCatalog.IsSupported(rom))
        {
            return new GbcBitmapCatalog(null, GbcThps2ScreenCatalog.Load(rom, token), null,
                GbcThps2HighColorCatalog.Load(rom, token));
        }

        if (GbcThps3BitmapCatalog.IsSupported(rom))
        {
            return new GbcBitmapCatalog(null, null, GbcThps3BitmapCatalog.Load(rom, token), null,
                GbcThps3HighColorCatalog.Load(rom, token));
        }

        throw new InvalidDataException("Unverified GBC bitmap cartridge identity");
    }

    public Image<Rgba32> Render(int index, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if ((uint)index >= (uint)Entries.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        if (Entries[index].SourceKind == "extra-scrolling")
        {
            var background = Thps1ExtraScrolling!.Backgrounds.Single(value => value.MapIndex == Entries[index].SourceIndex);
            return Thps1ExtraScrolling.RenderBackground(background.Index, token);
        }

        if (Entries[index].SourceKind == "high-color")
        {
            return Thps2HighColor != null
                ? Thps2HighColor.RenderBackground(token)
                : Thps3HighColor!.RenderBackground(Entries[index].SourceIndex, token);
        }

        var sourceIndex = Entries[index].SourceIndex;
        if (Thps1 != null)
        {
            return Thps1.Render(sourceIndex, token);
        }

        return Thps2 != null ? Thps2.Render(sourceIndex, token) : Thps3!.Render(sourceIndex, token);
    }

    public sealed record Entry(
        int Index,
        int SourceIndex,
        string Name,
        int Width,
        int Height,
        int TilemapX,
        int TilemapY,
        string SourceKind = "static-map");
}
