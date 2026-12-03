// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>
///     The blend of ALPHA for one pixel and the conversion of a float channel to a stored byte. Pure functions;
///     the pixel pipeline calls them.
/// </summary>
internal static class GsAlphaBlend
{
    /// <summary>
    ///     ALPHA's blend ((A - B) x C + D) per colour channel in float. A, B and D pick 0 the source, 1 the
    ///     destination, 2 and 3 zero; C picks source alpha / 128, destination alpha / 128, FIX / 128 or 1, unclamped.
    ///     The signed RGB offset is added before flooring and COLCLAMP. Alpha is the floored source alpha.
    /// </summary>
    internal static (byte R, byte G, byte B, byte A) Blend(
        GsAlpha alpha,
        (float R, float G, float B, float A) source,
        (byte R, byte G, byte B, byte A) destination,
        int rgbOffset = 0,
        bool colorClamp = true)
    {
        var factor = alpha.C switch
        {
            0 => source.A / 128f,
            1 => destination.A / 128f,
            2 => alpha.Fix / 128f,
            _ => 1f
        };

        return (
            BlendChannel(alpha, factor, source.R, destination.R, rgbOffset, colorClamp),
            BlendChannel(alpha, factor, source.G, destination.G, rgbOffset, colorClamp),
            BlendChannel(alpha, factor, source.B, destination.B, rgbOffset, colorClamp),
            FloorClampByte(source.A));
    }

    /// <summary>One channel of the blend: (A - B) x factor + D, floored and converted by COLCLAMP.</summary>
    private static byte BlendChannel(GsAlpha alpha, float factor, float source, float destination, int rgbOffset,
        bool colorClamp)
    {
        var first = BlendOperand(alpha.A, source, destination);
        var second = BlendOperand(alpha.B, source, destination);
        var added = BlendOperand(alpha.D, source, destination);
        return FinishColorChannel((first - second) * factor + added + rgbOffset, colorClamp);
    }

    /// <summary>Stores a signed RGB result with saturation or with only the low eight bits.</summary>
    internal static byte FinishColorChannel(float value, bool colorClamp)
        => colorClamp ? FloorClampByte(value) : unchecked((byte)(int)MathF.Floor(value));

    /// <summary>An ALPHA colour selector: 0 the source, 1 the destination, 2 or 3 zero.</summary>
    private static float BlendOperand(uint selector, float source, float destination)
    {
        return selector switch
        {
            0 => source,
            1 => destination,
            _ => 0f
        };
    }

    /// <summary>
    ///     A float channel as a byte: floored toward minus infinity, then saturated to 0 .. 255. Rounding is never
    ///     used, kept from the earlier interpreter because it brightened stacked translucent layers.
    /// </summary>
    internal static byte FloorClampByte(float value)
    {
        var floored = MathF.Floor(value);
        if (!(floored > 0f))
        {
            return 0;
        }

        return floored >= 255f ? (byte)255 : (byte)floored;
    }
}
