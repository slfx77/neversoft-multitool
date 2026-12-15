// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Saves;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The colour of a part.</summary>
/// <param name="Hue">The hue in degrees.</param>
/// <param name="Saturation">The saturation in percent.</param>
/// <param name="Value">The value in percent.</param>
/// <param name="IsPlayers">Whether the player set it. Otherwise it comes with the choice.</param>
internal sealed record ThugSkaterColour(int Hue, int Saturation, int Value, bool IsPlayers)
{
    /// <summary>Red, green and blue as bytes. 128 leaves a picture as it is, so a colour can also brighten.</summary>
    internal (byte Red, byte Green, byte Blue) Rgb
    {
        get
        {
            var rgb = NeversoftHsv.ToRgb(Hue, Saturation / 100f, Value / 100f);
            return (Byte(rgb.X), Byte(rgb.Y), Byte(rgb.Z));
        }
    }

    /// <summary>What the console multiplies a picture with.</summary>
    internal Vector3 Factors => new Vector3(Rgb.Red, Rgb.Green, Rgb.Blue) / 128;

    /// <summary>Whether the player has turned the choice's own colour off.</summary>
    internal static bool IsSetBy(QbScriptParameters choice) => choice.Value("use_default_hsv") is 0;

    /// <summary>The colour of a choice, or null when it has none.</summary>
    /// <param name="choice">What the player set.</param>
    /// <param name="option">What was chosen, or null.</param>
    internal static ThugSkaterColour? Of(QbScriptParameters choice, ThugSkaterOption? option)
    {
        var own = IsSetBy(choice);
        var hsv = own
            ? (choice.Value("h") as int?, choice.Value("s") as int?, choice.Value("v") as int?)
            : (option?.Integer("default_h"), option?.Integer("default_s"), option?.Integer("default_v"));
        return hsv is ({ } hue, { } saturation, { } value) ? new ThugSkaterColour(hue, saturation, value, own) : null;
    }

    private static byte Byte(float channel) => (byte)(channel * 255 + 0.5f);
}
