using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Texture.Ps2;

/// <summary>Keeps application upload eligibility while delegating indexed-to-32-bit permutations to Shared.</summary>
internal static class Ps2TexSwizzlePageMappingBuilder
{
    /// <summary>Checks the application dimension ranges for 4-bit-to-32-bit uploads.</summary>
    /// <param name="width">The source texture width, retaining the existing non-power-of-two lookup behavior.</param>
    /// <param name="height">The source texture height, retaining the existing non-power-of-two lookup behavior.</param>
    /// <returns>Whether the retained application contract admits this upload conversion.</returns>
    /// <remarks>The prior THUG-attributed table selected positive dimension bit lengths. These ranges
    /// preserve its entire buckets, not just power-of-two dimensions; they are not hardware-map eligibility.</remarks>
    internal static bool CanConv4To32(int width, int height)
    {
        return (width is >= 32 and <= 63 && height is >= 32 and <= 63) ||
               (width is >= 64 and <= 127 && height is >= 64 and <= 127) ||
               (width is >= 128 and <= 1023 && height is >= 128 and <= 1023);
    }

    /// <summary>Checks the distinct application dimension ranges for 8-bit-to-32-bit uploads.</summary>
    /// <param name="width">The source texture width, retaining the existing non-power-of-two lookup behavior.</param>
    /// <param name="height">The source texture height, retaining the existing non-power-of-two lookup behavior.</param>
    /// <returns>Whether the retained application contract admits this upload conversion.</returns>
    /// <remarks>Historical gate evidence is THAW PS2 DAT_0049a968 / FUN_001c8ac8. It differs from
    /// the sparse four-bit gate; this predicate preserves those observed dimension buckets.</remarks>
    internal static bool CanConv8To32(int width, int height)
    {
        return (width is >= 16 and <= 511 && height is >= 8 and <= 127) ||
               (width is >= 16 and <= 1023 && height is >= 128 and <= 255) ||
               (width is >= 128 and <= 1023 && height is >= 256 and <= 1023);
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
}
