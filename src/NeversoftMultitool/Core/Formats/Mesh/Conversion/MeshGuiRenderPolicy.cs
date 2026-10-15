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
}
