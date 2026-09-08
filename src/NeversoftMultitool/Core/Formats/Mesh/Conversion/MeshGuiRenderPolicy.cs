namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal static class MeshGuiRenderPolicy
{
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
