namespace NeversoftMultitool.Core.Formats.Texture.Gba;

/// <summary>
///     Every full-screen image a GBA Tony Hawk cartridge holds, whichever way it
///     packs them.
///     <para>
///         The two engines in the line disagree about packaging and about
///         nothing else: a screen is 240x160 8bpp with a 15-bit palette either way.
///         The six Vicarious Visions carts store theirs as BIOS-LZ77 streams a raw
///         sweep can find (<see cref="GbaRomImages" />) - and only THPS2 actually
///         ships any - while Downhill Jam's Visual Impact engine numbers its art
///         inside the cartridge's resource table (<see cref="GbaDhjImages" />).
///         Callers that just want the pictures should come here rather than pick a
///         scanner, so a cart is never silently reported as having no art because the
///         wrong one was asked.
///     </para>
/// </summary>
public static class GbaScreenArt
{
    public const int Width = GbaRomImages.ScreenWidth;
    public const int Height = GbaRomImages.ScreenHeight;

    /// <summary>All of them, in the order the cart's own structure gives.</summary>
    public static List<Screen> Read(ReadOnlySpan<byte> rom)
    {
        var screens = GbaRomImages.ScanFullScreenImages(rom)
            .Select(static image => new Screen(image.Name, image.Rgba))
            .ToList();
        screens.AddRange(GbaDhjImages.Read(rom).Select(static image => new Screen(image.Name, image.ToRgba())));
        return screens;
    }

    /// <summary>One decoded screen, named stably for export.</summary>
    public readonly record struct Screen(string Name, byte[] Rgba);
}
