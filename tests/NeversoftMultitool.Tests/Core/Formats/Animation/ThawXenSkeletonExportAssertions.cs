using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.QbKey;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

internal static class ThawXenSkeletonExportAssertions
{
    internal static void MatchesFemaleWalkCycle(
        ModelRoot model, Ps2Skeleton rig, SkaAnimation animation, string clipName)
    {
        // Serialized size includes the exporter version. Check the reopened
        // native hierarchy and motion instead of pinning that metadata.
        Assert.Equal(rig.Bones.Length + 1, model.LogicalNodes.Count);
        var joints = rig.Bones.Select(bone => Assert.Single(model.LogicalNodes,
            node => node.Name == (QbKey.TryResolve(bone.NameChecksum) ?? $"bone_{bone.NameChecksum:X8}")))
            .ToArray();
        for (var index = 0; index < rig.Bones.Length; index++)
        {
            var parent = rig.Bones[index].ParentIndex;
            Assert.Same(parent < 0 ? model.LogicalNodes[0] : joints[parent], joints[index].VisualParent);
        }

        var exported = Assert.Single(model.LogicalAnimations);
        Assert.Equal(clipName, exported.Name);
        Assert.Equal(animation.Duration, exported.Duration, 6);
        Assert.Equal(42, exported.Channels.Count);
        Assert.Equal(40, exported.Channels.Count(static channel => channel.TargetNodePath == PropertyPath.rotation));
        Assert.Equal(2, exported.Channels.Count(static channel => channel.TargetNodePath == PropertyPath.translation));
        foreach (var channel in exported.Channels)
        {
            var index = Array.IndexOf(joints, channel.TargetNode);
            Assert.InRange(index, 0, rig.Bones.Length - 1);
            var track = animation.BoneTracks[index];
            if (channel.TargetNodePath == PropertyPath.rotation)
            {
                var keys = channel.GetRotationSampler().GetLinearKeys().ToArray();
                Assert.Equal(track.RotationKeys.Length, keys.Length);
                for (var key = 0; key < keys.Length; key++)
                {
                    Assert.Equal(track.RotationKeys[key].Time, keys[key].Key, 6);
                    var expected = Quaternion.Normalize(track.RotationKeys[key].Rotation);
                    Assert.InRange(MathF.Abs(Quaternion.Dot(expected, keys[key].Value)), 0.99999f, 1.00001f);
                }
            }
            else
            {
                var keys = channel.GetTranslationSampler().GetLinearKeys().ToArray();
                Assert.Equal(track.TranslationKeys.Length, keys.Length);
                Assert.True(animation.IsAdditiveTranslation);
                for (var key = 0; key < keys.Length; key++)
                {
                    Assert.Equal(track.TranslationKeys[key].Time, keys[key].Key, 6);
                    var expected = rig.Bones[index].LocalTranslation + track.TranslationKeys[key].Translation;
                    Assert.InRange(Vector3.Distance(expected, keys[key].Value), 0f, 0.0001f);
                }
            }
        }
    }
}
