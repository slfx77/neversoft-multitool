// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Townspeople;

/// <summary>A model held in one moment of an animation.</summary>
public sealed class StillPoseTests
{
    /// <summary>The arm begins one unit beside the body. In the middle of the animation it has turned upwards.</summary>
    [Theory]
    [InlineData(0, 2, 0, 1, 0)]
    [InlineData(0.5f, 1, 1, 0, 1)]
    public void TheModelKeepsThePoseAndLosesItsSkeleton(float moment, float x, float y, float normalX, float normalY)
    {
        var model = Model();

        StillPose.Take(model, HalfTurn(), moment);

        var part = Assert.Single(Assert.Single(model.Meshes).Primitives);
        AssertNear(new Vector3(0, 0, 0), part.Vertices[0].Position);
        AssertNear(new Vector3(x, y, 0), part.Vertices[1].Position);
        AssertNear(new Vector3(normalX, normalY, 0), part.Vertices[1].Normal);
        Assert.Equal(new Vector2(0.25f, 0.75f), part.Vertices[1].TexCoord);
        Assert.Null(part.Skin);
        Assert.Empty(model.Skeletons);
        Assert.Empty(model.Animations);
    }

    private static ModelDocument Model()
    {
        var model = new ModelDocument { Name = "model", SourceKind = ModelSourceKind.Ps2Scene };
        var skeleton = new ModelSkeleton { Name = "rig" };
        skeleton.Bones.Add(new ModelBone { Name = "body" });
        skeleton.Bones.Add(new ModelBone
        {
            Name = "arm",
            ParentIndex = 0,
            LocalTransform = Matrix4x4.CreateTranslation(1, 0, 0),
            InverseBindMatrix = Matrix4x4.CreateTranslation(-1, 0, 0)
        });
        model.Skeletons.Add(skeleton);
        var mesh = new ModelMesh { Name = "mesh" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "part",
            Vertices = [Corner(Vector3.Zero), Corner(new Vector3(2, 0, 0)), Corner(new Vector3(1, 0, 0))],
            Indices = [0, 1, 2],
            Skin = new ModelSkinBinding
            {
                SkeletonIndex = 0,
                Influences = [ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(1), ModelBoneInfluences.Single(1)]
            }
        });
        model.Meshes.Add(mesh);
        return model;
    }

    private static ModelVertex Corner(Vector3 position) => new(position, Vector3.UnitX, Vector4.One, new Vector2(0.25f, 0.75f));

    private static SkaAnimation HalfTurn() => new()
    {
        Version = 1,
        Flags = 0,
        Duration = 2,
        BoneTracks =
        [
            new SkaBoneTrack { BoneIndex = 0, RotationKeys = [], TranslationKeys = [] },
            new SkaBoneTrack
            {
                BoneIndex = 1,
                RotationKeys =
                [
                    Turn(0, 0), Turn(1, MathF.PI / 2), Turn(2, MathF.PI)
                ],
                TranslationKeys = [new SkaTranslationKey(0, new Vector3(1, 0, 0))]
            }
        ]
    };

    private static SkaRotationKey Turn(float time, float angle) => new(time, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle));

    private static void AssertNear(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"{actual} instead of {expected}");
}
