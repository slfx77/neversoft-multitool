using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Skeleton;

public sealed class ThawSkeletonFileValidationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Parse_OverlappingMetadataArrays_Throws(bool bigEndian)
    {
        var data = BuildSkeleton([0x80, 0x81, 0x82, 0x83, 0x84, 0x88], bigEndian);

        Assert.False(ThawSkeletonFile.IsThawSkeleton(data));
        Assert.False(ThawSkeletonFile.IsExactLittleEndianThawSkeleton(data));
        Assert.False(ThawSkeletonFile.IsExactBigEndianThawSkeleton(data));
        Assert.Throws<InvalidDataException>(() => ThawSkeletonFile.Parse(data));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Parse_NonOverlappingMetadataArrays_ReturnsOneBone(bool bigEndian)
    {
        var data = BuildSkeleton([0x80, 0x84, 0x88, 0x8C, 0x90, 0x94], bigEndian);

        Assert.True(ThawSkeletonFile.IsThawSkeleton(data));
        var skeleton = ThawSkeletonFile.Parse(data);
        Assert.Single(skeleton.Bones);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Parse_TrailingByteAfterFinalBlock_Throws(bool bigEndian)
    {
        byte[] data = [.. BuildSkeleton([0x80, 0x84, 0x88, 0x8C, 0x90, 0x94], bigEndian), 0];

        Assert.False(ThawSkeletonFile.IsThawSkeleton(data));
        Assert.False(ThawSkeletonFile.IsExactLittleEndianThawSkeleton(data));
        Assert.False(ThawSkeletonFile.IsExactBigEndianThawSkeleton(data));
        Assert.Throws<InvalidDataException>(() => ThawSkeletonFile.Parse(data));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExactEndianGates_AcceptOnlyTheirEncoding_WithoutChangingParse(bool bigEndian)
    {
        var data = BuildExactSkeleton(bigEndian);

        Assert.Equal(!bigEndian, ThawSkeletonFile.IsExactLittleEndianThawSkeleton(data));
        Assert.Equal(bigEndian, ThawSkeletonFile.IsExactBigEndianThawSkeleton(data));
        Assert.True(ThawSkeletonFile.IsThawSkeleton(data));
        var skeleton = ThawSkeletonFile.Parse(data);
        Assert.Equal(2, skeleton.Bones.Length);
        Assert.Equal(0x100u, skeleton.Bones[0].NameChecksum);
        Assert.Equal(0x101u, skeleton.Bones[1].NameChecksum);
        Assert.Equal(-1, skeleton.Bones[0].ParentIndex);
        Assert.Equal(0, skeleton.Bones[1].ParentIndex);
        Assert.Equal(new Vector3(1, 2, 3), skeleton.Bones[0].LocalTranslation);
        Assert.Equal(new Vector3(4, 5, 6), skeleton.Bones[1].LocalTranslation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExactEndianGates_RejectEveryTruncation(bool bigEndian)
    {
        var data = BuildExactSkeleton(bigEndian);
        for (var length = 0; length < data.Length; length++)
        {
            var truncated = data[..length];
            Assert.False(ThawSkeletonFile.IsExactLittleEndianThawSkeleton(truncated));
            Assert.False(ThawSkeletonFile.IsExactBigEndianThawSkeleton(truncated));
        }
    }

    [Fact]
    public void ExactEndianGates_Null_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
            ThawSkeletonFile.IsExactLittleEndianThawSkeleton(null!));
        Assert.Throws<ArgumentNullException>(() =>
            ThawSkeletonFile.IsExactBigEndianThawSkeleton(null!));
    }

    [Fact]
    public void ExactXenGate_RejectsRenamedLittleEndianThawSkeleton()
    {
        var ps2 = BuildExactSkeleton(false);
        var xen = BuildExactSkeleton(true);

        Assert.True(ThawSkeletonFile.IsThawSkeleton(ps2));
        Assert.False(ThawSkeletonFile.IsExactBigEndianThawSkeleton(ps2));
        Assert.False(SkeletonAssetLoader.IsExactThawXenMeshSkeleton("renamed.ske.xen", ps2));
        Assert.Throws<InvalidDataException>(() =>
            SkeletonAssetLoader.Parse("renamed.ske.xen", ps2));

        Assert.True(ThawSkeletonFile.IsExactBigEndianThawSkeleton(xen));
        Assert.True(SkeletonAssetLoader.IsExactThawXenMeshSkeleton("rig.ske.xen", xen));
        Assert.Equal(2, SkeletonAssetLoader.Parse("rig.ske.xen", xen).Bones.Length);
    }

    [Theory]
    [InlineData("zero-name")]
    [InlineData("duplicate-name")]
    [InlineData("missing-parent")]
    [InlineData("self-parent")]
    [InlineData("parent-cycle")]
    [InlineData("nonfinite-vector")]
    [InlineData("out-of-domain-rotation-w")]
    [InlineData("nonfinite-matrix")]
    [InlineData("singular-matrix")]
    [InlineData("projective-matrix")]
    [InlineData("translation-mismatch")]
    [InlineData("missing-flip-name")]
    [InlineData("bad-flip-index")]
    [InlineData("unknown-flags")]
    [InlineData("bad-trailer")]
    public void ExactEndianGates_RejectSemanticMutation(string mutation)
    {
        foreach (var bigEndian in new[] { false, true })
        {
            var data = BuildExactSkeleton(bigEndian);
            switch (mutation)
            {
                case "zero-name":
                    WriteU32(data, 0xD0, 0, bigEndian);
                    break;
                case "duplicate-name":
                    WriteU32(data, 0xD4, 0x100, bigEndian);
                    break;
                case "missing-parent":
                    WriteU32(data, 0xDC, 0xDEADBEEF, bigEndian);
                    break;
                case "self-parent":
                    WriteU32(data, 0xDC, 0x101, bigEndian);
                    break;
                case "parent-cycle":
                    WriteU32(data, 0xD8, 0x101, bigEndian);
                    break;
                case "nonfinite-vector":
                    WriteU32(data, 0x30, 0x7FC00000, bigEndian);
                    break;
                case "out-of-domain-rotation-w":
                    WriteF32(data, 0x3C, 12345f, bigEndian);
                    break;
                case "nonfinite-matrix":
                    WriteU32(data, 0x50, 0x7F800000, bigEndian);
                    break;
                case "singular-matrix":
                    data.AsSpan(0x50, 64).Clear();
                    break;
                case "projective-matrix":
                    WriteF32(data, 0x5C, 1, bigEndian);
                    break;
                case "translation-mismatch":
                    WriteF32(data, 0x30, 2, bigEndian);
                    break;
                case "missing-flip-name":
                    WriteU32(data, 0xE0, 0xDEADBEEF, bigEndian);
                    WriteU32(data, 0xE8, 0, bigEndian);
                    break;
                case "bad-flip-index":
                    WriteU32(data, 0xE8, 0, bigEndian);
                    break;
                case "unknown-flags":
                    WriteU32(data, 0xF0, 1, bigEndian);
                    break;
                case "bad-trailer":
                    WriteU32(data, 0xF8, 0, bigEndian);
                    break;
            }

            // The historical family detector remains structural. Contextual
            // mesh-rig verdicts apply the stronger semantic gate in either endian.
            Assert.True(ThawSkeletonFile.IsThawSkeleton(data));
            Assert.False(ThawSkeletonFile.IsExactLittleEndianThawSkeleton(data));
            Assert.False(ThawSkeletonFile.IsExactBigEndianThawSkeleton(data));
            Assert.False(SkeletonAssetLoader.IsExactThawXenMeshSkeleton("rig.ske.xen", data));
            Assert.Throws<InvalidDataException>(() => SkeletonAssetLoader.Parse("rig.ske.xen", data));
        }
    }

    private static byte[] BuildSkeleton(int[] offsets, bool bigEndian)
    {
        var data = new byte[offsets[5] + 128];
        WriteU16(data, 0, 1, bigEndian);
        WriteU16(data, 2, 0x30, bigEndian);
        WriteU32(data, 4, 1, bigEndian);
        for (var i = 0; i < offsets.Length; i++)
        {
            WriteU32(data, 0x10 + i * 4, (uint)offsets[i], bigEndian);
        }

        WriteU32(data, 0x28, 0x40, bigEndian);
        WriteU32(data, 0x2C, 0x30, bigEndian);

        // One identity inverse-bind matrix at matrixOffset.
        for (var i = 0; i < 4; i++)
        {
            WriteU32(data, 0x40 + i * 5 * 4, BitConverter.SingleToUInt32Bits(1f), bigEndian);
        }

        return data;
    }

    private static byte[] BuildExactSkeleton(bool bigEndian)
    {
        const int numBones = 2;
        const int vectors = 0x30;
        const int matrices = 0x50;
        const int names = 0xD0;
        const int parents = 0xD8;
        const int flips = 0xE0;
        const int flipIndices = 0xE8;
        const int flags = 0xF0;
        const int trailer = 0xF8;
        var data = new byte[trailer + 128];

        WriteU16(data, 0, 1, bigEndian);
        WriteU16(data, 2, 0x30, bigEndian);
        WriteU32(data, 4, numBones, bigEndian);
        WriteU32(data, 0x10, names, bigEndian);
        WriteU32(data, 0x14, parents, bigEndian);
        WriteU32(data, 0x18, flips, bigEndian);
        WriteU32(data, 0x1C, flipIndices, bigEndian);
        WriteU32(data, 0x20, flags, bigEndian);
        WriteU32(data, 0x24, trailer, bigEndian);
        WriteU32(data, 0x28, matrices, bigEndian);
        WriteU32(data, 0x2C, vectors, bigEndian);

        WriteVector4(data, vectors, new Vector4(1, 2, 3, 1), bigEndian);
        WriteVector4(data, vectors + 16, new Vector4(4, 5, 6, 1), bigEndian);
        WriteMatrix(data, matrices, Matrix4x4.CreateTranslation(-1, -2, -3), bigEndian);
        WriteMatrix(data, matrices + 64, Matrix4x4.CreateTranslation(-5, -7, -9), bigEndian);

        WriteU32(data, names, 0x100, bigEndian);
        WriteU32(data, names + 4, 0x101, bigEndian);
        WriteU32(data, parents, 0, bigEndian);
        WriteU32(data, parents + 4, 0x100, bigEndian);
        WriteU32(data, flips, 0, bigEndian);
        WriteU32(data, flips + 4, 0, bigEndian);
        WriteU32(data, flipIndices, uint.MaxValue, bigEndian);
        WriteU32(data, flipIndices + 4, uint.MaxValue, bigEndian);
        for (var offset = trailer; offset < data.Length; offset += 4)
        {
            WriteU32(data, offset, 0x7F7FC99E, bigEndian);
        }

        return data;
    }

    private static void WriteVector4(
        byte[] data, int offset, Vector4 value, bool bigEndian)
    {
        WriteF32(data, offset, value.X, bigEndian);
        WriteF32(data, offset + 4, value.Y, bigEndian);
        WriteF32(data, offset + 8, value.Z, bigEndian);
        WriteF32(data, offset + 12, value.W, bigEndian);
    }

    private static void WriteMatrix(
        byte[] data, int offset, Matrix4x4 value, bool bigEndian)
    {
        var values = new[]
        {
            value.M11, value.M12, value.M13, value.M14,
            value.M21, value.M22, value.M23, value.M24,
            value.M31, value.M32, value.M33, value.M34,
            value.M41, value.M42, value.M43, value.M44
        };
        for (var index = 0; index < values.Length; index++)
        {
            WriteF32(data, offset + index * 4, values[index], bigEndian);
        }
    }

    private static void WriteF32(byte[] data, int offset, float value, bool bigEndian)
    {
        WriteU32(data, offset, BitConverter.SingleToUInt32Bits(value), bigEndian);
    }

    private static void WriteU16(byte[] data, int offset, ushort value, bool bigEndian)
    {
        if (bigEndian)
        {
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset), value);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);
        }
    }

    private static void WriteU32(byte[] data, int offset, uint value, bool bigEndian)
    {
        if (bigEndian)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
        }
    }
}