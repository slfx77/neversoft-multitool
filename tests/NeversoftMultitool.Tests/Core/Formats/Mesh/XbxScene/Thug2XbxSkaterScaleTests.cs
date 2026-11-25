// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using T = NeversoftMultitool.Core.Formats.Qb.QbTokenType;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class Thug2XbxSkaterScaleTests
{
    [Fact]
    public void SelectedShapeKeepsLocalScaleOutOfChildPoseAndInheritsScaleAfterFirstNamedNonlocalJoint()
    {
        var token = TestContext.Current.CancellationToken;
        var appearance = Appearance();
        var shape = Thug2XbxSkaterScale.Read(path =>
            path == "scripts/game/scaling.qb" ? ScaleScript() : null, appearance, token);
        Assert.Equal(new Vector3(3, 4, 5), shape.ObjectScale);
        var skeleton = new ModelSkeleton { Name = "test" };
        skeleton.Bones.AddRange([Bone("root", -1), Bone("collar", 0), Bone("hand", 1)]);
        var inverse = shape.BuildInverseBinds(skeleton);
        Assert.NotNull(inverse);
        Assert.Equal(5, skeleton.Bones.Count);
        Assert.Equal(5, inverse.Length);
        Assert.Equal(Matrix4x4.CreateScale(2, 1, 1), inverse[0]);
        Assert.Equal(Matrix4x4.Identity, inverse[1]);
        Assert.Equal(Matrix4x4.Identity, inverse[2]);
        Assert.Equal(0, skeleton.Bones[3].ParentIndex);
        Assert.Equal(3, skeleton.Bones[1].ParentIndex);
        Assert.Equal(1, skeleton.Bones[4].ParentIndex);
        Assert.Equal(4, skeleton.Bones[2].ParentIndex);
        Assert.Equal(new Vector3(2, 6, 12), Vector3.Transform(new Vector3(1, 2, 3), skeleton.Bones[3].LocalTransform));
        Assert.Equal(new Vector3(5, 12, 21), Vector3.Transform(new Vector3(1, 2, 3), skeleton.Bones[4].LocalTransform));
    }

    [Fact]
    public void ASelectedMissingBodyShapeDoesNotSilentlyBecomeAnUnscaledModel()
    {
        Assert.Throws<InvalidDataException>(() => Thug2XbxSkaterScale.Read(_ => null, Appearance(),
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public void MirroredSparsePoseUsesPartnersNeutralBeforeReflectionAndDestinationNeutralForAdditiveKeys()
    {
        var token = TestContext.Current.CancellationToken;
        var left = new Vector3(2, 3, 5);
        var right = new Vector3(-7, 11, 13);
        var orientation = new Quaternion(0.5f, 0.5f, 0.5f, 0.5f);
        var rig = new Ps2Skeleton
        {
            Version = 2,
            Flags = 0,
            Bones = [RigBone(1, 2, left, Quaternion.Identity), RigBone(2, 0, right, orientation)]
        };
        var clip = new SkaAnimation
        {
            Version = 1,
            Flags = 0x06834000,
            Duration = 1,
            BoneTracks =
            [
                new SkaBoneTrack { BoneIndex = 0, RotationKeys = [], TranslationKeys = [] },
                new SkaBoneTrack
                {
                    BoneIndex = 1, RotationKeys = [], TranslationKeys = [new SkaTranslationKey(0.5f, new Vector3(1, 2, 3))]
                }
            ]
        };
        Assert.Same(clip, Thug2XbxShopPose.Apply(clip, rig, Key.HashLower("goofy"), token));
        var mirrored = Thug2XbxShopPose.Apply(clip, rig, Key.HashLower("regular"), token);
        var posedLeft = Assert.Single(mirrored.BoneTracks[0].TranslationKeys);
        Assert.Equal(0.5f, posedLeft.Time);
        Assert.Equal(new Vector3(6, 13, 16), left + posedLeft.Translation);
        Assert.Equal(new Quaternion(0.5f, -0.5f, -0.5f, 0.5f), Assert.Single(mirrored.BoneTracks[0].RotationKeys).Rotation);
        Assert.Equal(new Vector3(-2, 3, 5), right + Assert.Single(mirrored.BoneTracks[1].TranslationKeys).Translation);
        Assert.Empty(clip.BoneTracks[0].TranslationKeys);
    }

    private static ModelBone Bone(string name, int parent) =>
        new() { Name = name, NativeChecksum = Key.HashLower(name), ParentIndex = parent };

    private static Ps2Bone RigBone(uint name, uint flip, Vector3 translation, Quaternion rotation) =>
        new()
        {
            NameChecksum = name,
            ParentChecksum = 0,
            FlipChecksum = flip,
            ParentIndex = -1,
            LocalRotation = rotation,
            LocalTranslation = translation,
            InverseBindMatrix = Matrix4x4.Identity
        };

    private static Thps3ProQb.Value Appearance()
    {
        var file = new QbFile
        {
            Tokens =
            [
                Name("outfit"), new() { Type = T.Equals }, new() { Type = T.StartStruct },
                Name("body_shape"), new() { Type = T.Equals }, Name("size"),
                Name("scale"), new() { Type = T.Equals }, new() { Type = T.Vector, FloatX = 3, FloatY = 4, FloatZ = 5 },
                new() { Type = T.EndStruct }, new() { Type = T.EndOfFile }
            ]
        };
        var qb = new Thps3ProQb(file, TestContext.Current.CancellationToken);
        return qb.Global(Key.HashLower("outfit"))!.Value;
    }

    private static QbToken Name(string name) => new() { Type = T.Name, NameChecksum = Key.HashLower(name) };

    private static byte[] ScaleScript()
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        void Identifier(string name)
        {
            writer.Write((byte)T.Name);
            writer.Write(Key.HashLower(name));
        }
        void Vector(string name, float x, float y, float z)
        {
            Identifier(name);
            writer.Write((byte)T.Equals);
            writer.Write((byte)T.Vector);
            writer.Write(x);
            writer.Write(y);
            writer.Write(z);
        }
        Identifier("nonlocal_bones");
        writer.Write((byte)T.Equals);
        writer.Write((byte)T.StartArray);
        Identifier("collar");
        writer.Write((byte)T.EndArray);
        Identifier("size");
        writer.Write((byte)T.Equals);
        writer.Write((byte)T.StartStruct);
        Vector("scale", 9, 9, 9);
        Vector("hand", 5, 6, 7);
        Vector("root", 2, 1, 1);
        Vector("collar", 2, 3, 4);
        writer.Write((byte)T.EndStruct);
        writer.Write((byte)T.EndOfFile);
        return bytes.ToArray();
    }
}
