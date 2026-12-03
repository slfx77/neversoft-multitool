namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Display-format projection shared by the WinUI row and its conversion
///     route. Keeping the complete platform set in Core makes a scanner label
///     incapable of silently falling through to the DDM parser.
/// </summary>
internal static class XbxSceneFormatPolicy
{
    internal const string PspLevelFormat = "PSP Level";
    internal const string WiiGxFormat = "Wii (GX)";

    internal static bool IsPspLevel(string? format) => format == PspLevelFormat
        || format?.StartsWith("PSP Level (", StringComparison.Ordinal) == true;

    public static bool IsSceneFormat(string? format)
    {
        return format?.StartsWith("Xbox (", StringComparison.Ordinal) == true
               || format?.StartsWith("Xbox 360 (", StringComparison.Ordinal) == true
               || format?.StartsWith("PS3 (", StringComparison.Ordinal) == true
               || format?.StartsWith("PC (", StringComparison.Ordinal) == true
               || format?.StartsWith("GameCube (", StringComparison.Ordinal) == true
               || format == WiiGxFormat
               || format?.StartsWith("PSP (", StringComparison.Ordinal) == true
               || IsPspLevel(format);
    }
}
