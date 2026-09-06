namespace NeversoftMultitool.Core.Formats.Texture.Gba;

/// <summary>
///     Every full-screen image a GBA Tony Hawk cartridge holds, whichever way it
///     packs them.
///
///     <para>All three packagings in the line meet here. THPS2 stores full-screen
///     BIOS-LZ77 streams a raw sweep can find (<see cref="GbaRomImages" />);
///     THPS3 through American Sk8land build their menus out of the same tiled art
///     record their levels use (<see cref="GbaLaterScreenArt" />); and Downhill
///     Jam's Visual Impact engine numbers its art inside the cartridge's resource
///     table (<see cref="GbaDhjImages" />). Callers that just want the pictures
///     should come here rather than pick a scanner, so a cart is never silently
///     reported as having no art because the wrong one was asked — which is
///     exactly what had been happening to six of the seven.</para>
/// </summary>
public static class GbaScreenArt
{
    /// <summary>
    ///     One decoded screen. Width varies: a menu backdrop that scrolls is wider
    ///     than the display, so only the height is always the hardware's.
    /// </summary>
    public readonly record struct Screen(string Name, int Width, int Height, byte[] Rgba);

    /// <summary>All of them, in the order each cart's own structure gives.</summary>
    public static List<Screen> Read(ReadOnlySpan<byte> rom)
    {
        var screens = GbaRomImages.ScanFullScreenImages(rom)
            .Select(static image => new Screen(
                image.Name, GbaRomImages.ScreenWidth, GbaRomImages.ScreenHeight, image.Rgba))
            .ToList();
        screens.AddRange(GbaLaterScreenArt.Read(rom)
            .Select(static image => new Screen(image.Name, image.Width, image.Height, image.Rgba)));
        screens.AddRange(GbaDhjImages.Read(rom)
            .Select(static image => new Screen(
                image.Name, GbaDhjImages.Width, GbaDhjImages.Height, image.ToRgba())));
        return screens;
    }
}
