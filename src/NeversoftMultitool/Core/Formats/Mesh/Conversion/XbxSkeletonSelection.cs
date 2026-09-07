using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal enum XbxMeshSkeletonDomain
{
    Legacy,
    Psp,
    ThawXen,
    LaterXen,
    LaterPs3
}

/// <summary>
///     Display-format projection shared by the WinUI row and its conversion
///     route. Keeping the complete platform set in Core makes a scanner label
///     incapable of silently falling through to the DDM parser.
/// </summary>
internal static class XbxSceneFormatPolicy
{
    public static bool IsSceneFormat(string? format) =>
        format?.StartsWith("Xbox (", StringComparison.Ordinal) == true
        || format?.StartsWith("Xbox 360 (", StringComparison.Ordinal) == true
        || format?.StartsWith("PS3 (", StringComparison.Ordinal) == true
        || format?.StartsWith("PC (", StringComparison.Ordinal) == true
        || format?.StartsWith("GameCube (", StringComparison.Ordinal) == true
        || format?.StartsWith("PSP (", StringComparison.Ordinal) == true
        || format?.StartsWith("PSP Level (", StringComparison.Ordinal) == true;
}

/// <summary>
///     One caller-selected skeleton for an Xbox/PC/GameCube/X360/PS3 mesh entry. The
///     source is fully parsed before publication so preview and batch workers
///     never retain a file/archive handle.
/// </summary>
internal sealed record XbxSkeletonSelection(
    string DisplayLabel,
    Ps2Skeleton Skeleton,
    string SourceEntryName,
    bool IsExactThawXen,
    bool IsExactLaterXen = false,
    bool IsExactLaterPs3 = false,
    bool IsAuthoredPspCut = false);

/// <summary>
///     Immutable projection used when a GUI operation captures a manual rig.
///     All three request fields come from that same click-time selection; callers
///     must never reconstruct provenance from the entry after background work starts.
/// </summary>
internal readonly record struct XbxPreparedSkeletonRequest(
    Ps2Skeleton? Skeleton,
    string? SourceEntryName,
    bool IsExactThawXen,
    bool IsExactLaterXen,
    bool IsExactLaterPs3)
{
    public static XbxPreparedSkeletonRequest Create(
        bool supportsExplicitXbxSkeleton,
        XbxSkeletonSelection? selection) =>
        supportsExplicitXbxSkeleton && selection is not null
            ? new XbxPreparedSkeletonRequest(
                selection.Skeleton,
                selection.SourceEntryName,
                selection.IsExactThawXen,
                selection.IsExactLaterXen,
                selection.IsExactLaterPs3)
            : default;
}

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
        bool isLaterPs3Skin = false) =>
        hasSkinnedSectors
        && (format?.StartsWith("Xbox (", StringComparison.Ordinal) == true
            || format?.StartsWith("PC (", StringComparison.Ordinal) == true
            || format?.StartsWith("GameCube (", StringComparison.Ordinal) == true
            || format?.StartsWith("PSP (", StringComparison.Ordinal) == true
            || (isThawXenSkin && format == "Xbox 360 (THAW)")
            || (isLaterXenSkin && format == "Xbox 360 (Project 8/Proving Ground)")
            || (isLaterPs3Skin && format == "PS3 (Project 8)"));
}

/// <summary>
///     Pure projection for the WinUI mesh-skeleton controls. Keeping the state
///     rule outside WinUI makes supersession/visibility behavior testable on the
///     cross-platform test target.
/// </summary>
internal readonly record struct XbxSkeletonControlState(
    bool Visible,
    bool ChooseEnabled,
    bool ClearEnabled)
{
    public static XbxSkeletonControlState Create(
        bool eligibleEntrySelected,
        bool skeletonSelected,
        bool operationActive)
    {
        var idleEligible = eligibleEntrySelected && !operationActive;
        return new XbxSkeletonControlState(
            eligibleEntrySelected,
            idleEligible,
            idleEligible && skeletonSelected);
    }
}

/// <summary>
///     GUI conversion policy: the scale textbox belongs only to PS2
///     worldzones. It must not leak into another checked entry and silently
///     disable that entry's explicit Xbox/PC/GameCube skin.
/// </summary>
internal static class MeshGuiCoordinateScalePolicy
{
    public static float Resolve(bool isPakWorldzone, float requestedScale) =>
        isPakWorldzone ? requestedScale : 1f;
}

internal static class MeshGuiRenderPolicy
{
    public static bool IsSkeletonPreviewPending(
        bool hasPreviewEntry,
        bool isSameEntry,
        bool isSameSelection) =>
        hasPreviewEntry && isSameEntry && isSameSelection;

    public static bool RequiresEntryRebuild(
        bool isPakWorldzone,
        bool hasSupportedLevelObjectCompanion,
        bool supportsExplicitXbxSkeleton,
        bool hasSupportedCollisionOverlayCompanion = false) =>
        isPakWorldzone
        || hasSupportedLevelObjectCompanion
        || supportsExplicitXbxSkeleton
        || hasSupportedCollisionOverlayCompanion;
}
