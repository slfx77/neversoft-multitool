using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal static class MeshGuiRenderPolicy
{
    /// <summary>Resolves the original ordered PNG view set without changing preset suffixes or camera angles.</summary>
    /// <param name="azimuth">The captured single-view azimuth.</param>
    /// <param name="elevation">The captured single-view elevation.</param>
    /// <param name="objectReview">Whether to reuse the existing five object-review views.</param>
    /// <returns>The existing preset collection or one unnamed view, preserving current filename policy.</returns>
    internal static IReadOnlyList<RenderView> ResolvePngViews(bool objectReview, float azimuth, float elevation) => objectReview
        ? GlbRenderPresets.ObjectReview
        : [new RenderView("", azimuth, elevation)];

    public static bool IsSkeletonPreviewPending(
        bool hasPreviewEntry,
        bool isSameEntry,
        bool isSameSelection)
    {
        return hasPreviewEntry && isSameEntry && isSameSelection;
    }

    public static bool RequiresEntryRebuild(
        bool isPakWorldzone,
        bool hasSupportedLevelObjectCompanion,
        bool supportsExplicitXbxSkeleton,
        bool hasSupportedCollisionOverlayCompanion = false)
    {
        return isPakWorldzone
               || hasSupportedLevelObjectCompanion
               || supportsExplicitXbxSkeleton
               || hasSupportedCollisionOverlayCompanion;
    }

    /// <summary>Identifies rebuilt presentations not reproduced by native PNG preparation.</summary>
    /// <param name="isPlacedDdm">Whether the selected DDM has its required authored PSX placement companion.</param>
    /// <param name="isPakWorldzone">Whether preparation requires a worldzone rebuild.</param>
    /// <param name="hasSupportedLevelObjectCompanion">Whether separate level-object preparation is required.</param>
    /// <param name="supportsExplicitXbxSkeleton">Whether explicit skeleton selection can change preparation.</param>
    /// <param name="hasSupportedCollisionOverlayCompanion">Whether an optional collision overlay is available.</param>
    /// <returns>True when the native command cannot reproduce the required presentation.</returns>
    /// <remarks>Placed DDM parses its authored placements and object bank normally. Native capture requests no
    /// collision overlay, so availability of that additional diagnostic surface does not require a rebuild.</remarks>
    internal static bool RequiresNativeCaptureRebuild(bool isPlacedDdm, bool isPakWorldzone,
        bool hasSupportedLevelObjectCompanion, bool supportsExplicitXbxSkeleton,
        bool hasSupportedCollisionOverlayCompanion) => RequiresEntryRebuild(isPakWorldzone,
        hasSupportedLevelObjectCompanion, supportsExplicitXbxSkeleton,
        !isPlacedDdm && hasSupportedCollisionOverlayCompanion);
}
