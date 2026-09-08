using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class NextGenSkeletonFileTests
{
    [Fact]
    public void Parse_ExactTwoBoneFixture_DerivesLocalPoseFromInverseBinds()
    {
        var data = BuildSkeleton();

        Assert.True(NextGenSkeletonFile.IsNextGenSkeleton(data));
        var skeleton = NextGenSkeletonFile.Parse(data);

        Assert.Equal(2, skeleton.Version);
        Assert.Equal(2, skeleton.Bones.Length);
        Assert.Equal(-1, skeleton.Bones[0].ParentIndex);
        Assert.Equal(0, skeleton.Bones[1].ParentIndex);
        Assert.Equal(new Vector3(1, 2, 3), skeleton.Bones[0].LocalTranslation);
        Assert.Equal(new Vector3(4, 5, 6), skeleton.Bones[1].LocalTranslation);
        Assert.Equal(Quaternion.Identity, skeleton.Bones[0].LocalRotation);
        Assert.Equal(Quaternion.Identity, skeleton.Bones[1].LocalRotation);

        // The fixture serializes a different finite/unit quaternion. The
        // parser deliberately derives the unresolved rotation convention from
        // the proven inverse-bind relation instead of consuming this value.
        Assert.NotEqual(
            new Quaternion(0, 0, 1, 0),
            skeleton.Bones[1].LocalRotation);
    }

    [Fact]
    public void ExactGate_RejectsBrokenOffsetsHierarchyMatricesAndPadding()
    {
        Action<byte[]>[] mutations =
        [
            data => WriteU32(data, 0x24, 0x34),
            data => WriteU32(data, 0xF4, 0x100u),
            data => WriteU32(data, 0xFC, 0x101u),
            data => WriteU32(data, 0x10C, 0),
            data => data.AsSpan(0x70, 64).Clear(),
            data => WriteF32(data, 0x40, 40),
            data => data[0x110] = 0xFF,
            data => data[^1] = 1
        ];

        foreach (var mutate in mutations)
        {
            var data = BuildSkeleton();
            mutate(data);
            Assert.False(NextGenSkeletonFile.IsNextGenSkeleton(data));
            Assert.Throws<InvalidDataException>(() => NextGenSkeletonFile.Parse(data));
        }
    }

    [Fact]
    public void SkeletonLoader_PlatformSuffixesRetainDistinctExactMeshGates()
    {
        var data = BuildSkeleton();

        Assert.Equal(2, SkeletonAssetLoader.Parse("rig.ske.xen", data).Bones.Length);
        Assert.Equal(2, SkeletonAssetLoader.Parse("rig.ske.ps3", data).Bones.Length);
        Assert.Throws<InvalidDataException>(() =>
            SkeletonAssetLoader.Parse("renamed.ske", data));
        Assert.Throws<InvalidDataException>(() =>
            SkeletonAssetLoader.Parse("legacy.ske.ps3", BuildLegacySkeleton()));

        Assert.True(SkeletonAssetLoader.IsSkeletonFileName("rig.ske.ps3"));
        Assert.False(SkeletonAssetLoader.IsExplicitMeshSkeletonFileName("rig.ske.xen"));
        Assert.False(SkeletonAssetLoader.IsExplicitMeshSkeletonFileName("rig.ske.ps3"));
        Assert.True(SkeletonAssetLoader.IsExplicitLaterPs3MeshSkeletonFileName("rig.ske.ps3"));
        Assert.False(SkeletonAssetLoader.IsExplicitLaterPs3MeshSkeletonFileName("rig.ske.xen"));
        Assert.True(SkeletonAssetLoader.IsExactLaterXenMeshSkeleton("rig.ske.xen", data));
        Assert.False(SkeletonAssetLoader.IsExactLaterXenMeshSkeleton("rig.ske.ps3", data));
        Assert.True(SkeletonAssetLoader.IsExactLaterPs3MeshSkeleton("rig.ske.ps3", data));
        Assert.False(SkeletonAssetLoader.IsExactLaterPs3MeshSkeleton("rig.ske.xen", data));
    }

    private static byte[] BuildSkeleton()
    {
        const int numBones = 2;
        const int translations = 0x30;
        const int quaternions = translations + numBones * 16;
        const int matrices = quaternions + numBones * 16;
        const int names = matrices + numBones * 64;
        const int parents = names + numBones * 4;
        const int flips = parents + numBones * 4;
        const int flipIndices = flips + numBones * 4;
        const int flags = flipIndices + numBones * 4;
        var data = new byte[(flags + numBones + 3) & ~3];

        WriteU16(data, 0, 1);
        WriteU16(data, 2, 0x30);
        WriteU32(data, 4, numBones);
        WriteU32(data, 0x10, names);
        WriteU32(data, 0x14, parents);
        WriteU32(data, 0x18, flips);
        WriteU32(data, 0x1C, flipIndices);
        WriteU32(data, 0x20, flags);
        WriteU32(data, 0x24, matrices);
        WriteU32(data, 0x28, translations);
        WriteU32(data, 0x2C, quaternions);

        WriteVector4(data, translations, new Vector4(1, 2, 3, 1));
        WriteVector4(data, translations + 16, new Vector4(4, 5, 6, 1));
        WriteVector4(data, quaternions, new Vector4(0, 0, 1, 0));
        WriteVector4(data, quaternions + 16, new Vector4(0, 0, 1, 0));
        WriteMatrix(data, matrices, Matrix4x4.CreateTranslation(-1, -2, -3));
        WriteMatrix(data, matrices + 64, Matrix4x4.CreateTranslation(-5, -7, -9));

        WriteU32(data, names, 0x100u);
        WriteU32(data, names + 4, 0x101u);
        WriteU32(data, parents, 0);
        WriteU32(data, parents + 4, 0x100u);
        WriteU32(data, flips, 0);
        WriteU32(data, flips + 4, 0);
        WriteU32(data, flipIndices, uint.MaxValue);
        WriteU32(data, flipIndices + 4, uint.MaxValue);
        return data;
    }

    private static byte[] BuildLegacySkeleton()
    {
        var data = new byte[20];
        BitConverter.GetBytes(0x222756D5u).CopyTo(data, 0);
        BitConverter.GetBytes(1).CopyTo(data, 4);
        BitConverter.GetBytes(0x100u).CopyTo(data, 8);
        return data;
    }

    private static void WriteVector4(byte[] data, int offset, Vector4 value)
    {
        WriteF32(data, offset, value.X);
        WriteF32(data, offset + 4, value.Y);
        WriteF32(data, offset + 8, value.Z);
        WriteF32(data, offset + 12, value.W);
    }

    private static void WriteMatrix(byte[] data, int offset, Matrix4x4 value)
    {
        WriteF32(data, offset, value.M11);
        WriteF32(data, offset + 4, value.M12);
        WriteF32(data, offset + 8, value.M13);
        WriteF32(data, offset + 12, value.M14);
        WriteF32(data, offset + 16, value.M21);
        WriteF32(data, offset + 20, value.M22);
        WriteF32(data, offset + 24, value.M23);
        WriteF32(data, offset + 28, value.M24);
        WriteF32(data, offset + 32, value.M31);
        WriteF32(data, offset + 36, value.M32);
        WriteF32(data, offset + 40, value.M33);
        WriteF32(data, offset + 44, value.M34);
        WriteF32(data, offset + 48, value.M41);
        WriteF32(data, offset + 52, value.M42);
        WriteF32(data, offset + 56, value.M43);
        WriteF32(data, offset + 60, value.M44);
    }

    private static void WriteU16(byte[] data, int offset, ushort value)
    {
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset), value);
    }

    private static void WriteU32(byte[] data, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
    }

    private static void WriteF32(byte[] data, int offset, float value)
    {
        BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(offset), value);
    }
}