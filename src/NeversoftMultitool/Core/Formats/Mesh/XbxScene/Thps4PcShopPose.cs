// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Applies the stock shop stance to a Windows character DAT.</summary>
internal static class Thps4PcShopPose
{
    internal static SkaAnimation Apply(SkaAnimation clip, Ps2Skeleton rig, bool flipped)
    {
        if (flipped && !clip.IsThps4PcCharacterAnimation)
        {
            throw new InvalidDataException("The stock shop flip requires its matching Windows V1 character rig and clip.");
        }
        return Thps4ShopPose.Apply(clip, rig, flipped);
    }
}
