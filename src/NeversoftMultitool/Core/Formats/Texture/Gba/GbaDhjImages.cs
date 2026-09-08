using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Texture.Gba;

/// <summary>
///     Downhill Jam's front-end art: full-screen 240x160 8bpp images held in the
///     cartridge's own resource table.
///     <para>
///         The other six carts pack front-end art as BIOS-LZ77 streams a scan
///         can find in the raw ROM (see <see cref="GbaRomImages" />). Downhill Jam's
///         Visual Impact engine does not — its art is numbered content inside
///         <see cref="GbaDhjResources" />, so it is reached by expanding the table
///         rather than by sweeping the image.
///     </para>
///     <para>
///         <b>The layout.</b> An image resource expands to a 512-byte BGR555
///         palette followed immediately by <see cref="Width" />x<see cref="Height" />
///         palette indices. Most land on exactly 38,912 bytes; 24 carry 16 further
///         bytes and six carry one, and those are <b>trailing</b> pad. That was not
///         obvious by eye - one such file read convincingly enough with the extra
///         bytes taken as a header that it was briefly believed - so it was settled
///         by the horizontal-continuity test this codebase already uses to choose a
///         pixel order: over the 30 files where the two readings differ measurably,
///         reading forward from zero is the smoother one in 28, and the two
///         exceptions are sparse portraits where the measure is noisy. Rendered, the
///         forward reading is clean on all 68 and the other visibly shears a strip
///         off the right edge of every padded file.
///     </para>
///     <para>
///         <b>Index 0 is the transparency key</b>, as it is in the rider skins:
///         the portraits are three-quarters index 0 and its stored colour varies from
///         file to file (magenta, green, white), so it is exported transparent rather
///         than painted. Resources whose expansion overshoots the image by more than
///         <see cref="MaxTrailingBytes" /> are a different, undecoded class and are
///         not claimed here.
///     </para>
/// </summary>
public static class GbaDhjImages
{
    public const int Width = 240;
    public const int Height = 160;
    public const int PaletteBytes = 512;

    /// <summary>How much pad a shipped image may carry after its pixels.</summary>
    public const int MaxTrailingBytes = 16;

    private const int Pixels = Width * Height;

    /// <summary>True for a Downhill Jam ROM, which alone carries this table.</summary>
    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return GbaDhjResources.Read(rom).Count > 0;
    }

    /// <summary>Every full-screen image the resource table holds, in table order.</summary>
    public static List<Screen> Read(ReadOnlySpan<byte> rom)
    {
        var screens = new List<Screen>();
        foreach (var resource in GbaDhjResources.Read(rom))
        {
            if (!resource.IsCompressed)
            {
                continue;
            }

            var expanded = GbaDhjResources.TryExpand(rom, resource);
            if (expanded == null)
            {
                continue;
            }

            var trailing = expanded.Length - Pixels - PaletteBytes;
            if (trailing < 0 || trailing > MaxTrailingBytes)
            {
                continue;
            }

            var palette = new ushort[PaletteBytes / 2];
            for (var i = 0; i < palette.Length; i++)
            {
                palette[i] = BinaryPrimitives.ReadUInt16LittleEndian(expanded.AsSpan(i * 2, 2));
            }

            screens.Add(new Screen(
                resource.Index, trailing, palette, expanded.AsSpan(PaletteBytes, Pixels).ToArray()));
        }

        return screens;
    }

    /// <summary>One decoded screen.</summary>
    public readonly record struct Screen(int ResourceIndex, int TrailingBytes, ushort[] Palette, byte[] Indices)
    {
        /// <summary>A stable name; the cart's assets are anonymous but numbered.</summary>
        public string Name => $"dhj_image_{ResourceIndex:X3}";

        /// <summary>RGBA with palette index 0 transparent.</summary>
        public byte[] ToRgba()
        {
            var rgba = new byte[Pixels * 4];
            for (var i = 0; i < Pixels; i++)
            {
                var index = Indices[i];
                if (index == 0)
                {
                    continue;
                }

                var colour = Palette[index];
                var r = (colour & 0x1F) << 3;
                var g = ((colour >> 5) & 0x1F) << 3;
                var b = ((colour >> 10) & 0x1F) << 3;
                rgba[i * 4] = (byte)(r | (r >> 5));
                rgba[i * 4 + 1] = (byte)(g | (g >> 5));
                rgba[i * 4 + 2] = (byte)(b | (b >> 5));
                rgba[i * 4 + 3] = 255;
            }

            return rgba;
        }
    }
}
