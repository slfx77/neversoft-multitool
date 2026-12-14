// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>One remembered palette entry: hue in degrees·2^20, saturation and value in 2^20 units, and its STP bit.</summary>
internal readonly record struct ThpsCreateHsv(int Hue, int Saturation, int Value, int Stp);

/// <summary>The fixed-point hue arithmetic THPS2's Create-A-Skater recolours palettes with (retail SLUS_010.66).</summary>
/// <remarks>
///     <para>
///         Remembering a palette (0x800712AC) converts each 15-bit entry to 8-bit channels (red = (c &amp; 31)·8,
///         green = (c &gt;&gt; 2) &amp; 0xF8, blue = (c &gt;&gt; 7) &amp; 0xF8) and then to hue, saturation and value
///         (0x80070FB0), keeping the STP bit. Recolouring (0x80071460) rebuilds every entry from that memory: an
///         entry below the count takes the hue shift and the saturation and value factors, the rest are only
///         converted back, and every red channel is raised to at least 1, so a transparent 0x0000 becomes 0x0001.
///     </para>
///     <para>
///         The base hue a shift starts from (0x800739E4) averages the remembered hues; it reads entry i − 1 for entry
///         i (0x800713C4 returns the last of the first i entries), so entry 0 counts twice and the last never. When
///         more than 32 hues lie below 90 and more than 32 between 270 and 359, the average is taken again with hues
///         above 180 counted as negative.
///     </para>
/// </remarks>
internal static class ThpsCreateColour
{
    private const int Unit = 1 << 20;
    private const int FullCircle = 360 << 20;
    private const int Clamp = 0xFFFFF;

    /// <summary>Remembers a palette (RememberPalette).</summary>
    internal static ThpsCreateHsv[] Remember(ReadOnlySpan<ushort> palette)
    {
        var saved = new ThpsCreateHsv[palette.Length];
        for (var i = 0; i < saved.Length; i++)
        {
            var colour = palette[i];
            saved[i] = FromRgb((colour & 0x1F) << 3, (colour >> 2) & 0xF8, (colour >> 7) & 0xF8) with
            {
                Stp = colour & 0x8000
            };
        }

        return saved;
    }

    /// <summary>The average hue of the first <paramref name="count" /> remembered entries, in degrees.</summary>
    internal static int BaseHue(ReadOnlySpan<ThpsCreateHsv> saved, int count)
    {
        int sum = 0, low = 0, high = 0;
        for (var i = 0; i < count; i++)
        {
            var hue = Entry(saved, i).Hue >> 20;
            if (hue < 90)
            {
                low++;
            }
            else if ((uint)(hue - 270) < 90)
            {
                high++;
            }

            sum += hue;
        }

        if (low <= 32 || high <= 32)
        {
            return sum / count;
        }

        sum = 0;
        for (var i = 0; i < count; i++)
        {
            var hue = Entry(saved, i).Hue >> 20;
            sum += hue > 180 ? hue - 360 : hue;
        }

        var average = sum / count;
        return average switch
        {
            >= 361 => average - 360,
            < 0 => average + 360,
            _ => average
        };
    }

    /// <summary>Rebuilds <paramref name="palette" /> from <paramref name="saved" /> (the recolour).</summary>
    /// <param name="palette">The palette to write; as many entries as were remembered.</param>
    /// <param name="saved">The remembered entries.</param>
    /// <param name="shift">The hue shift in degrees, already reduced modulo 360.</param>
    /// <param name="saturation">The saturation factor; 0x80 keeps it.</param>
    /// <param name="value">The value factor; 0x80 keeps it.</param>
    /// <param name="count">How many leading entries take the shift and factors.</param>
    internal static void Apply(Span<ushort> palette, ReadOnlySpan<ThpsCreateHsv> saved, int shift, int saturation,
        int value, int count)
    {
        for (var i = 0; i < palette.Length; i++)
        {
            var entry = saved[i];
            int hue = entry.Hue, s = entry.Saturation, v = entry.Value;
            if (i < count)
            {
                hue += shift * Unit;
                s = (s >> 10) * (saturation << 3);
                v = (v >> 10) * (value << 3);
            }

            var (r, g, b) = ToRgb(hue, s, v);
            palette[i] = (ushort)(Math.Max(r >> 3, 1) + entry.Stp + ((b >> 3) << 10) + ((g >> 3) << 5));
        }
    }

    /// <summary>RGB to hue, saturation and value (0x80070FB0).</summary>
    internal static ThpsCreateHsv FromRgb(int r, int g, int b)
    {
        var max = Math.Max(Math.Max(r, g), b);
        var delta = max - Math.Min(Math.Min(r, g), b);
        if (max == 0)
        {
            return new ThpsCreateHsv(0, 0, 0, 0);
        }

        var saturation = (delta * Unit) / max;
        var (sector, numerator) = (r == max, g == max) switch
        {
            (true, _) => (0, g - b),
            (_, true) => (2, b - r),
            _ => (4, r - g)
        };
        var hue = delta == 0 ? 0 : (sector * Unit) + ((numerator << 20) / delta);
        hue *= 60;
        return new ThpsCreateHsv(hue < 0 ? hue + FullCircle : hue, saturation, max << 12, 0);
    }

    /// <summary>Hue, saturation and value back to 8-bit channels (0x800710E8).</summary>
    internal static (int R, int G, int B) ToRgb(int hue, int saturation, int value)
    {
        if (hue < 0)
        {
            hue += FullCircle;
        }

        if (hue > FullCircle - 1)
        {
            hue -= hue - FullCircle > FullCircle - 1 ? 2 * FullCircle : FullCircle;
        }

        value = Math.Clamp(value, 0, Clamp);
        saturation = Math.Clamp(saturation, 0, Clamp);
        var whole = (byte)(value >> 12);
        if (saturation == 0)
        {
            return (whole, whole, whole);
        }

        var v = value >> 10;
        var fraction = (hue / 60) & Clamp;
        var t = (byte)((v * ((Unit - ((saturation >> 10) * ((Unit - fraction) >> 10))) >> 10)) >> 12);
        var p = (byte)((v * ((Unit - saturation) >> 10)) >> 12);
        var q = (byte)((v * ((Unit - ((saturation >> 10) * (fraction >> 10))) >> 10)) >> 12);
        return ((uint)(hue / 60) >> 20) switch
        {
            0 => (whole, t, p),
            1 => (q, whole, p),
            2 => (p, whole, t),
            3 => (p, q, whole),
            4 => (t, p, whole),
            5 => (whole, p, q),
            _ => throw new ThpsCreateAssemblyException("A recoloured hue left the colour wheel.")
        };
    }

    private static ThpsCreateHsv Entry(ReadOnlySpan<ThpsCreateHsv> saved, int i) => saved[Math.Max(i - 1, 0)];
}
