namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Content-and-format gate for the manual mesh skeleton picker. The parsed
///     sector flag proves that the scene carries joint records; the display
///     format and exact native-skin provenance keep the control scoped to scene
///     readers that retain those records for <see cref="XbxGeometryWriter" />.
/// </summary>
internal static class XbxSkeletonEligibility
{
    public static bool Supports(
        string? format,
        bool hasSkinnedSectors,
        bool isThawXenSkin = false,
        bool isLaterXenSkin = false,
        bool isLaterPs3Skin = false)
    {
        return hasSkinnedSectors
               && (format?.StartsWith("Xbox (", StringComparison.Ordinal) == true
                   || format?.StartsWith("PC (", StringComparison.Ordinal) == true
                   || format?.StartsWith("GameCube (", StringComparison.Ordinal) == true
                   || format?.StartsWith("PSP (", StringComparison.Ordinal) == true
                   || (isThawXenSkin && format == "Xbox 360 (THAW)")
                   || (isLaterXenSkin && format == "Xbox 360 (Project 8/Proving Ground)")
                   || (isLaterPs3Skin && format is "PS3 (Project 8)" or "PS3 (Proving Ground)"));
    }
}
