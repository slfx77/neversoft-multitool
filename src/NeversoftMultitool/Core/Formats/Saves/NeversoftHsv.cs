// SPDX-License-Identifier: 0BSD

using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Saves;

/// <summary>The colour arithmetic of Underground's editors (Gfx::HSVtoRGB in gfxutils.cpp).</summary>
internal static class NeversoftHsv
{
    /// <summary>Converts a colour.</summary>
    /// <param name="hue">The hue in degrees, from 0 to 360.</param>
    /// <param name="saturation">The saturation, from 0 to 1.</param>
    /// <param name="value">The value, from 0 to 1.</param>
    /// <returns>Red, green and blue, from 0 to 1.</returns>
    internal static Vector3 ToRgb(float hue, float saturation, float value)
    {
        if (saturation == 0)
        {
            return new Vector3(value);
        }

        var sixth = hue / 60;
        var sector = (int)sixth;
        var part = sixth - sector;
        var low = value * (1 - saturation);
        var falling = value * (1 - saturation * part);
        var rising = value * (1 - saturation * (1 - part));
        return sector switch
        {
            0 => new Vector3(value, rising, low),
            1 => new Vector3(falling, value, low),
            2 => new Vector3(low, value, rising),
            3 => new Vector3(low, falling, value),
            4 => new Vector3(rising, low, value),
            _ => new Vector3(value, low, falling)
        };
    }
}
