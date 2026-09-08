using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     Immutable binding decision shared by discovery filtering and final model
///     construction. Null source rig preserves the historical same-rig index path.
/// </summary>
internal sealed record SkaAnimationBindingPlan(
    int ExpectedTrackCount,
    SkaQbKeyBoneMap? BoneMap)
{
    public static SkaAnimationBindingPlan Create(
        Ps2Skeleton target,
        SkaAnimationSourceRig? sourceRig)
    {
        ArgumentNullException.ThrowIfNull(target);

        return sourceRig == null
            ? new SkaAnimationBindingPlan(target.Bones.Length, null)
            : new SkaAnimationBindingPlan(
                sourceRig.BoneCount,
                SkaQbKeyBoneMap.Create(sourceRig.Skeleton, target));
    }

    public bool MatchesTrackCount(int? trackCount)
    {
        return !trackCount.HasValue || trackCount.Value == ExpectedTrackCount;
    }
}
