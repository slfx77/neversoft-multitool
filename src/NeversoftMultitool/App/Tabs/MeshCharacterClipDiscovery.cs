// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool;

/// <summary>Finds the clips the Animations panel lists for a character row, with or without the panel.</summary>
internal static class MeshCharacterClipDiscovery
{
    /// <summary>Resolves the character's skeleton and discovers the clips that match it.</summary>
    /// <param name="entry">The selected character row.</param>
    /// <param name="expectedTargetRig">The target rig captured when the selection began.</param>
    /// <param name="token">Cancels discovery.</param>
    /// <returns>The skeleton's bone count where one is read, and the discovered clips.</returns>
    internal static (int? BoneCount, IReadOnlyList<AnimationProbe> Probes) Discover(MeshFileEntry entry,
        XbxSkeletonSelection? expectedTargetRig, CancellationToken token)
    {
        if (entry.HasThps4PcShopClips && entry.Thps4PcSkater is { } actor)
        {
            var shop = Thps4PcShopAnimationSource.Discover(entry, actor, token);
            return ((int?)shop.BoneCount, shop.Probes);
        }
        if (entry.PspRemixPortrait is { Project8PortraitModel: not null } psp)
        {
            return ((int?)PspProject8SkaterPortraitModel.JointCount,
                Project8PspSelectorAnimationSource.Discover(entry, psp, token));
        }

        if (entry.NdsSkater is { IndexedFrameCounts: { Count: > 0 } frameCounts } dsActor)
        {
            IReadOnlyList<AnimationProbe> indexed = NdsSkaterModel.ListIndexedClips(dsActor, token)
                .Select(index =>
                {
                    var frameCount = frameCounts[index];
                    var name = NdsSkaterModel.ActionName(dsActor, index);
                    return new AnimationProbe(new NdsAnimationSource(dsActor.Source, index), name,
                        (frameCount - 1) / NdsAnimatedModelWriter.FramesPerSecond,
                        BoneCount: null, MatchesSkeleton: true, FrameCount: frameCount);
                }).ToArray();
            return ((int?)null, indexed);
        }

        var bc = entry.SkeletonProbed
            ? entry.SkeletonBoneCount
            : CharacterAnimationConverter.GetSkeletonBoneCount(entry, expectedTargetRig);
        // Discovery of PSP clips requires the same scan-owned CUT rig
        // captured before this worker began. A replacement manual rig
        // must never acquire authored animation ownership by suffix.
        IReadOnlyList<AnimationProbe> anims =
            entry.Format.StartsWith("PSP (", StringComparison.Ordinal)
            && expectedTargetRig?.IsAuthoredPspCut != true
                ? []
                : AnimationDiscovery.FindForCharacter(entry.Source, bc, token);
        return (bc, anims);
    }
}
