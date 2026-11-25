// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Places the special item at the skater's origin with its own neutral pose and shop animation.</summary>
internal static class Thps4Ps2ShopPropModel
{
    internal static void Append(ModelDocument document, Thps4Ps2ShopCatalog.Prop prop, SkaCompressTable tables,
        float duration, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var hierarchy = SkeletonAssetLoader.Parse(prop.Skeleton.Path, prop.Skeleton.Bytes);
        if (hierarchy.Version != 1 || hierarchy.Bones.Length != 2)
        {
            throw new InvalidDataException($"'{prop.Name}' requires its original two-joint item skeleton.");
        }
        var neutral = Thps4Ps2ShopModel.ReadClip(prop.DefaultPose, tables, hierarchy.Bones.Length, isDefaultPose: true);
        var rig = Ps2SkeletonDefaultPose.EnrichWithDefaultPose(hierarchy, neutral);
        var idle = Thps4Ps2ShopModel.ReadClip(prop.Idle, tables, rig.Bones.Length);
        var rigIndex = document.Skeletons.Count;
        document.Skeletons.Add(Ps2SceneGeometryWriter.BuildPs2Skeleton(rig, name: prop.Name));
        Thps4ShopPose.AttachSynchronizedProp(document, rigIndex, Thps4ShopPose.Apply(idle, rig, prop.Flipped),
            prop.IdleName, duration);

        var cas = CasPolyRemovalFile.Parse(prop.Part.Cas.Bytes, CasPolyRemovalPlatform.Ps2);
        Thps4Ps2ShopSkin.Append(document, prop.Part, rigIndex, new Thps4Ps2ShopVisibility(cas), cas, null, token);
    }
}
