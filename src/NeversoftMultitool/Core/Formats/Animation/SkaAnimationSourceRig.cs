using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     Explicit skeleton that authored selected SKA tracks. The source is fully
///     consumed at selection time so GUI state does not retain an archive handle.
/// </summary>
internal sealed record SkaAnimationSourceRig(
    string SourceDisplayName,
    Ps2Skeleton Skeleton,
    string? SourceEntryName = null,
    bool IsExactLaterXen = false,
    bool IsExactLaterPs3 = false)
{
    public int BoneCount => Skeleton.Bones.Length;

    public static SkaAnimationSourceRig Load(AssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var data = source.ReadBytes();
        return new SkaAnimationSourceRig(
            source.DisplayName,
            SkeletonAssetLoader.Parse(source.EntryName, data),
            source.EntryName,
            SkeletonAssetLoader.IsExactLaterXenMeshSkeleton(source.EntryName, data),
            SkeletonAssetLoader.IsExactLaterPs3MeshSkeleton(source.EntryName, data));
    }
}
