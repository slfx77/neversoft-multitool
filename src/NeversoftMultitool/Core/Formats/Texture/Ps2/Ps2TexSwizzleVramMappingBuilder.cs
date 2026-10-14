using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Texture.Ps2;

/// <summary>Keeps application upload eligibility while delegating the indexed-to-16-bit permutation to Shared.</summary>
internal static class Ps2TexSwizzleVramMappingBuilder
{
    /// <summary>The unchanged application eligibility matrix for four-bit texture uploads through 16-bit storage.</summary>
    private static readonly bool[,] CanConv4To16Table =
    {
        { false, false, false, false, false, false, false, false, false, false },
        { false, false, false, false, false, false, false, false, false, false },
        { false, false, false, false, false, false, false, false, false, false },
        { false, false, false, false, true, true, true, true, true, false },
        { false, false, false, false, true, true, true, true, true, false },
        { false, false, false, false, true, true, true, true, true, false },
        { false, false, false, false, true, true, true, true, true, false },
        { false, false, false, false, true, true, true, true, true, true },
        { false, false, false, false, false, false, false, true, true, true },
        { false, false, false, false, false, false, false, true, true, true }
    };

    /// <summary>Applies the retained application 4-bit-to-16-bit upload eligibility table by dimension bit length.</summary>
    /// <param name="width">The source texture width, retaining the existing non-power-of-two lookup behavior.</param>
    /// <param name="height">The source texture height, retaining the existing non-power-of-two lookup behavior.</param>
    /// <returns>Whether the original dimension-table entry admits this upload conversion.</returns>
    internal static bool CanConv4To16(int width, int height)
    {
        var tw = NumBits(width) - 1;
        var th = NumBits(height) - 1;
        return tw is >= 0 and < 10 && th is >= 0 and < 10 && CanConv4To16Table[th, tw];
    }

    /// <summary>Builds the PSMT4-to-PSMCT16 upload permutation through the shared mapping implementation.</summary>
    /// <param name="width">The original texture width, with upload eligibility determined by the caller.</param>
    /// <param name="height">The original texture height, with upload eligibility determined by the caller.</param>
    /// <returns>A new stored-nibble-position to linear-pixel mapping, preserving unassigned -1 entries.</returns>
    internal static int[] BuildConv4To16Mapping(int width, int height) =>
        Ps2GsUploadMapping.BuildConv4To16Mapping(width, height);

    /// <summary>Counts positive dimension bits without adding power-of-two or format validation.</summary>
    /// <param name="size">The original signed dimension.</param>
    /// <returns>Its positive binary width, or zero when the dimension is not positive.</returns>
    private static int NumBits(int size)
    {
        var bits = 0;
        while (size > 0)
        {
            size >>= 1;
            bits++;
        }

        return bits;
    }
}
