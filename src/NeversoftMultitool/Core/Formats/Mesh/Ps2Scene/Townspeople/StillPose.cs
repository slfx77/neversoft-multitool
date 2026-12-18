// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;

/// <summary>Holds a model with a skeleton in one moment of an animation, as a model without a skeleton.</summary>
internal static class StillPose
{
    /// <summary>Takes the pose.</summary>
    /// <param name="document">The model. It has one skeleton and no animation, and loses the skeleton.</param>
    /// <param name="clip">The animation.</param>
    /// <param name="moment">The moment, as a share of the animation's length.</param>
    internal static void Take(ModelDocument document, SkaAnimation clip, float moment)
    {
        SkaAnimationWriter.PopulateSkaAnimations(document, 0, [("pose", clip)], preserveConstantChannels: true);
        Hold(document, moment);
    }

    /// <summary>Holds a model in a moment of the one animation that it has, or as it is bound when it has none.</summary>
    /// <param name="document">The model. It has one skeleton and loses it, with its animation.</param>
    /// <param name="moment">The moment, as a share of the animation's length.</param>
    internal static void Hold(ModelDocument document, float moment)
    {
        var skeleton = document.Skeletons[0];
        var sampler = new PsxSkeletonPoseSampler(skeleton, skeleton.Bones.Count);
        var rest = sampler.Rest();
        var pose = rest;
        if (document.Animations is [var animation])
        {
            var length = animation.Channels.Max(static channel => channel.Times[^1]);
            pose = sampler.Sample(PsxSkeletonPoseSampler.Channels(animation, 0, skeleton.Bones.Count), length * moment);
        }

        var binds = Array.ConvertAll(rest, static joint => Matrix4x4.Invert(joint, out var inverse) ? inverse : Matrix4x4.Identity);
        foreach (var mesh in document.Meshes)
        {
            for (var i = 0; i < mesh.Primitives.Count; i++)
            {
                mesh.Primitives[i] = Pose(mesh.Primitives[i], binds, pose, skeleton.RootTransform);
            }
        }

        document.Animations.Clear();
        document.Skeletons.Clear();
    }

    private static ModelPrimitive Pose(ModelPrimitive source, Matrix4x4[] binds, Matrix4x4[] pose, Matrix4x4 root)
    {
        if (source.Skin is not { } skin)
        {
            return source;
        }

        var joints = new Matrix4x4[pose.Length];
        for (var joint = 0; joint < joints.Length; joint++)
        {
            joints[joint] = (skin.InverseBindMatrices ?? binds)[joint] * pose[joint] * root;
        }

        var vertices = new ModelVertex[source.Vertices.Length];
        for (var i = 0; i < vertices.Length; i++)
        {
            var change = Blend(skin.Influences[i], joints);
            var normal = Vector3.TransformNormal(source.Vertices[i].Normal, change);
            vertices[i] = source.Vertices[i] with
            {
                Position = Vector3.Transform(source.Vertices[i].Position, change),
                Normal = normal.LengthSquared() > 0 ? Vector3.Normalize(normal) : source.Vertices[i].Normal
            };
        }

        var posed = new ModelPrimitive
        {
            Name = source.Name,
            MaterialIndex = source.MaterialIndex,
            Vertices = vertices,
            Indices = source.Indices
        };
        posed.NativeMetadata.AddRange(source.NativeMetadata);
        return posed;
    }

    private static Matrix4x4 Blend(ModelBoneInfluences influences, Matrix4x4[] joints)
    {
        var total = influences.Weight0 + influences.Weight1 + influences.Weight2 + influences.Weight3;
        if (total <= 0)
        {
            return joints[influences.Joint0];
        }

        return ((joints[influences.Joint0] * influences.Weight0) + (joints[influences.Joint1] * influences.Weight1) +
                (joints[influences.Joint2] * influences.Weight2) + (joints[influences.Joint3] * influences.Weight3)) * (1 / total);
    }
}
