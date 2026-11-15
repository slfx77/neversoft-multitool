using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Texture.Ps2;

/// <summary>Keeps application upload eligibility while delegating the indexed-to-16-bit permutation to Shared.</summary>
internal static class Ps2TexSwizzleVramMappingBuilder
{
    /// <summary>Checks the application dimension ranges for four-bit uploads through 16-bit storage.</summary>
    /// <param name="width">The source texture width, retaining the existing non-power-of-two lookup behavior.</param>
    /// <param name="height">The source texture height, retaining the existing non-power-of-two lookup behavior.</param>
    /// <returns>Whether the retained application contract admits this upload conversion.</returns>
    /// <remarks>The prior THUG-attributed eligibility table selected dimension bit lengths. Whole
    /// bucket ranges preserve non-power-of-two behavior without retaining that table implementation.</remarks>
    internal static bool CanConv4To16(int width, int height)
    {
        return (width is >= 16 and <= 511 && height is >= 8 and <= 127) ||
               (width is >= 16 and <= 1023 && height is >= 128 and <= 255) ||
               (width is >= 128 and <= 1023 && height is >= 256 and <= 1023);
    }

    /// <summary>Builds the PSMT4-to-PSMCT16 upload permutation through the shared mapping implementation.</summary>
    /// <param name="width">The original texture width, with upload eligibility determined by the caller.</param>
    /// <param name="height">The original texture height, with upload eligibility determined by the caller.</param>
    /// <returns>A new stored-nibble-position to linear-pixel mapping, preserving unassigned -1 entries.</returns>
    internal static int[] BuildConv4To16Mapping(int width, int height) =>
        Ps2GsUploadMapping.BuildConv4To16Mapping(width, height);
}
