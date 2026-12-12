using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Texture.Gba;

/// <summary>
///     The front-end art of the later Vicarious Visions carts — THPS3 through
///     American Sk8land — as menu backdrops and title screens.
///
///     <para>THPS2 packs its front-end art as BIOS-LZ77 full-screen streams
///     (<see cref="GbaRomImages" />) and its successors do not, which is why a
///     stream sweep finds nothing in them. They pack it the way they pack a
///     <b>level</b>: the same parent record of a tile pool, a 2x2 metatile table,
///     row-RLE metatile map planes and a 256-colour palette that
///     <see cref="GbaLaterLevelArt" /> already composites. Nothing else changes —
///     a menu backdrop is a very small level.</para>
///
///     <para><b>Located by that record, gated by the hardware.</b> A candidate is
///     a record whose tile dimensions are sane, whose tile counts are consistent,
///     and whose four asset pointers land inside the ROM; the compositor is then
///     the real gate, since it returns null on any inconsistency between the map,
///     the metatile table and the tile pool. What separates a screen from a level
///     is the GBA's own screen height: front-end art is exactly
///     <see cref="ScreenHeight" /> pixels tall and may be wider than the screen
///     when it scrolls (THUG's 1200-pixel skyline, Sk8land's 1856-pixel street).
///     A front-end asset authored taller than the screen would be missed by that
///     gate, and THPS4 yields none.</para>
///
///     <para>The results are self-evidencing: Sk8land's street carries legible
///     shop signage, THPS3's skate shop carries legible brand logos.</para>
/// </summary>
public static class GbaLaterScreenArt
{
    /// <summary>The GBA's visible screen height, and a front-end record's.</summary>
    public const int ScreenHeight = 160;

    private const uint RomBase = 0x08000000;
    private const int RecordBytes = 0x24;
    private const int MaxTileDimension = 512;
    private const int TilePixels = 8;

    /// <summary>One decoded screen.</summary>
    public readonly record struct Screen(int RecordOffset, int Width, int Height, byte[] Rgba)
    {
        /// <summary>A stable, offset-derived name; the records are anonymous.</summary>
        public string Name => $"gba_art_{RecordOffset:X6}";
    }

    /// <summary>Every front-end screen this ROM's art records describe.</summary>
    public static List<Screen> Read(ReadOnlySpan<byte> rom)
    {
        var screens = new List<Screen>();
        for (var offset = 0; offset + RecordBytes <= rom.Length; offset += 4)
        {
            var widthTiles = BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(offset, 2));
            var heightTiles = BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(offset + 2, 2));
            if (widthTiles is 0 or > MaxTileDimension || heightTiles * TilePixels != ScreenHeight)
                continue;

            var tileCount = BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(offset + 4, 2));
            var fourBppCount = BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(offset + 6, 2));
            if (tileCount == 0 || fourBppCount > tileCount)
                continue;

            if (!IsRomPointer(rom, offset + 0x08) || !IsRomPointer(rom, offset + 0x0C)
                || !IsRomPointer(rom, offset + 0x10) || !IsRomPointer(rom, offset + 0x20))
            {
                continue;
            }

            var render = GbaLaterLevelArt.RenderColourRecord(
                rom, offset, widthTiles * TilePixels, ScreenHeight);
            if (render == null)
                continue;

            screens.Add(new Screen(offset, render.Value.Width, render.Value.Height, render.Value.Rgba));
        }

        return screens;
    }

    private static bool IsRomPointer(ReadOnlySpan<byte> rom, int offset)
    {
        var address = BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(offset, 4));
        return address >= RomBase && address - RomBase < (uint)rom.Length;
    }
}
