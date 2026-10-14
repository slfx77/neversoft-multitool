using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Texture.Ps2;

/// <summary>Keeps application upload eligibility while delegating indexed-to-32-bit permutations to Shared.</summary>
internal static class Ps2TexSwizzlePageMappingBuilder
{
    /// <summary>The unchanged application eligibility matrix for 4-bit texture uploads through 32-bit storage.</summary>
    private static readonly bool[,] CanConv4To32Table =
    {
        { false, false, false, false, false, false, false, false, false, false },
        { false, false, false, false, false, false, false, false, false, false },
        { false, false, false, false, false, false, false, false, false, false },
        { false, false, false, false, false, false, false, false, false, false },
        { false, false, false, false, false, false, false, false, false, false },
        { false, false, false, false, false, true, false, false, false, false },
        { false, false, false, false, false, false, true, false, false, false },
        { false, false, false, false, false, false, false, true, true, true },
        { false, false, false, false, false, false, false, true, true, true },
        { false, false, false, false, false, false, false, true, true, true }
    };

    // Decompiled from DAT_0049a968 / FUN_001c8ac8. THAW PS2 does not use the same
    // sparse eligibility gate for the 8-bit family as the 4-bit Conv4-to-32 path.
    /// <summary>The unchanged application eligibility matrix for 8-bit texture uploads through 32-bit storage.</summary>
    private static readonly bool[,] CanConv8To32Table =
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

    /// <summary>Applies the retained application 4-bit-to-32-bit upload eligibility table by dimension bit length.</summary>
    /// <param name="width">The source texture width, retaining the existing non-power-of-two lookup behavior.</param>
    /// <param name="height">The source texture height, retaining the existing non-power-of-two lookup behavior.</param>
    /// <returns>Whether the original dimension-table entry admits this upload conversion.</returns>
    internal static bool CanConv4To32(int width, int height)
    {
        var tw = NumBits(width) - 1;
        var th = NumBits(height) - 1;
        return tw is >= 0 and < 10 && th is >= 0 and < 10 && CanConv4To32Table[th, tw];
    }

    /// <summary>Applies the retained application 8-bit-to-32-bit upload eligibility table by dimension bit length.</summary>
    /// <param name="width">The source texture width, retaining the existing non-power-of-two lookup behavior.</param>
    /// <param name="height">The source texture height, retaining the existing non-power-of-two lookup behavior.</param>
    /// <returns>Whether the original dimension-table entry admits this upload conversion.</returns>
    internal static bool CanConv8To32(int width, int height)
    {
        var tw = NumBits(width) - 1;
        var th = NumBits(height) - 1;
        return tw is >= 0 and < 10 && th is >= 0 and < 10 && CanConv8To32Table[th, tw];
    }

    /// <summary>Builds the PSMT8-to-PSMCT32 upload permutation through the shared mapping implementation.</summary>
    /// <param name="width">The original texture width, with upload eligibility determined by the caller.</param>
    /// <param name="height">The original texture height, with upload eligibility determined by the caller.</param>
    /// <returns>A new stored-byte-position to linear-pixel mapping, preserving partial-page zero slots.</returns>
    internal static int[] BuildConv8To32Mapping(int width, int height) =>
        Ps2GsUploadMapping.BuildConv8To32Mapping(width, height);

    /// <summary>Builds the PSMT4-to-PSMCT32 upload permutation through the shared mapping implementation.</summary>
    /// <param name="width">The original texture width, with upload eligibility determined by the caller.</param>
    /// <param name="height">The original texture height, with upload eligibility determined by the caller.</param>
    /// <returns>A new stored-nibble-position to linear-pixel mapping, preserving partial-page zero slots.</returns>
    internal static int[] BuildConv4To32Mapping(int width, int height) =>
        Ps2GsUploadMapping.BuildConv4To32Mapping(width, height);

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
