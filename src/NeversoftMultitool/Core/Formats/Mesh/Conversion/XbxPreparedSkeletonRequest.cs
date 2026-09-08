using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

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
        XbxSkeletonSelection? selection)
    {
        return supportsExplicitXbxSkeleton && selection is not null
            ? new XbxPreparedSkeletonRequest(
                selection.Skeleton,
                selection.SourceEntryName,
                selection.IsExactThawXen,
                selection.IsExactLaterXen,
                selection.IsExactLaterPs3)
            : default;
    }
}
