using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Skeleton;

public sealed class LegacySkeletonBindValidationTests
{
    public enum InvalidTransform
    {
        SingularQuaternion,
        QuaternionOverflow,
        HierarchyOverflow,
        ForwardParent,
        SelfParent
    }

    public enum ParserRoute
    {
        StandaloneThug,
        CutsceneThug,
        Ps2
    }

    public static IEnumerable<object[]> InvalidCases()
    {
        foreach (var route in Enum.GetValues<ParserRoute>())
        {
            foreach (var mutation in Enum.GetValues<InvalidTransform>())
            {
                yield return [route, mutation];
            }
        }
    }

    [Theory]
    [MemberData(nameof(InvalidCases))]
    public void Parse_FiniteSourceWithInvalidNeutralTransform_RejectsInsteadOfPublishingNanBinds(
        ParserRoute route, InvalidTransform mutation)
    {
        var quaternions = new[] { Quaternion.Identity, Quaternion.Identity, Quaternion.Identity };
        var translations = new[] { Vector3.Zero, Vector3.Zero, Vector3.Zero };
        var parents = new[] { -1, 0, 1 };
        switch (mutation)
        {
            case InvalidTransform.SingularQuaternion:
                // This finite non-unit Q creates an exactly rank-one linear
                // matrix. Invert returns false and fills its result with NaNs.
                quaternions[0] = new Quaternion(0.5f, 0.5f, 0, 0);
                break;
            case InvalidTransform.QuaternionOverflow:
                quaternions[0] = new Quaternion(float.MaxValue, 0, 0, 1);
                break;
            case InvalidTransform.HierarchyOverflow:
                // Both individual translations and the parent's inverse are
                // finite, but adding the two authored positions overflows.
                translations[0] = new Vector3(float.MaxValue, 0, 0);
                translations[1] = translations[0];
                break;
            case InvalidTransform.ForwardParent:
                parents[1] = 2; // the single-pass loader has not built this matrix
                break;
            case InvalidTransform.SelfParent:
                parents[1] = 1;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        var data = Build(route, quaternions, translations, parents);
        var error = Assert.Throws<InvalidDataException>(() => Parse(route, data));
        Assert.Contains("neutral transform is singular or non-finite", error.Message, StringComparison.Ordinal);
        if (mutation is InvalidTransform.ForwardParent or InvalidTransform.SelfParent)
        {
            Assert.Contains("Bone 1 parent", error.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(ParserRoute.StandaloneThug)]
    [InlineData(ParserRoute.CutsceneThug)]
    [InlineData(ParserRoute.Ps2)]
    public void Parse_InvertibleNonUnitQuaternion_PreservesAuthoredComponentsAndHierarchy(ParserRoute route)
    {
        // The new validation must not normalize all source Qs or replace them
        // with identity. This deliberately non-unit rotation remains invertible.
        var raw = new Quaternion(0, 0.25f, 0, 1);
        var rootPosition = new Vector3(3, 5, 7);
        var childPosition = new Vector3(11, 13, 17);
        var data = Build(route, [Quaternion.Identity, raw], [rootPosition, childPosition], [-1, 0]);

        var skeleton = Parse(route, data);

        Assert.Equal(2, skeleton.Bones.Length);
        Assert.Equal(-1, skeleton.Bones[0].ParentIndex);
        Assert.Equal(0, skeleton.Bones[1].ParentIndex);
        Assert.Equal(Quaternion.Conjugate(raw), skeleton.Bones[1].LocalRotation);
        Assert.NotEqual(Quaternion.Normalize(Quaternion.Conjugate(raw)), skeleton.Bones[1].LocalRotation);
        Assert.Equal(childPosition, skeleton.Bones[1].LocalTranslation);
        Assert.Equal(Matrix4x4.CreateTranslation(-rootPosition), skeleton.Bones[0].InverseBindMatrix);

        var childWorld = Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(raw))
                         * Matrix4x4.CreateTranslation(childPosition)
                         * Matrix4x4.CreateTranslation(rootPosition);
        var product = skeleton.Bones[1].InverseBindMatrix * childWorld;
        for (var row = 0; row < 4; row++)
        {
            for (var column = 0; column < 4; column++)
            {
                Assert.True(float.IsFinite(skeleton.Bones[1].InverseBindMatrix[row, column]));
                Assert.InRange(MathF.Abs(product[row, column] - Matrix4x4.Identity[row, column]), 0, 0.00001f);
            }
        }
    }

    private static Ps2Skeleton Parse(ParserRoute route, byte[] data)
    {
        if (route == ParserRoute.Ps2)
        {
            return Ps2SkeletonFile.Parse(data);
        }

        if (route == ParserRoute.CutsceneThug)
        {
            Assert.True(SkeletonFile.TryParseCutsceneThugFormat(data, out var skeleton));
            return skeleton;
        }

        return SkeletonFile.Parse(data);
    }

    private static byte[] Build(ParserRoute route, Quaternion[] quaternions, Vector3[] translations, int[] parents)
    {
        var count = quaternions.Length;
        var headerSize = route == ParserRoute.StandaloneThug ? 16 : 12;
        var data = new byte[headerSize + count * 44];
        var offset = 0;
        if (route == ParserRoute.StandaloneThug)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data, 0x222756D5u);
            offset = 4;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), 2);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset + 8), count);
        for (var index = 0; index < count; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(headerSize + index * 4), (uint)index + 1);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(headerSize + count * 4 + index * 4),
                parents[index] < 0 ? 0u : (uint)parents[index] + 1);
            var pose = headerSize + count * 12 + index * 32;
            var q = quaternions[index];
            var t = translations[index];
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(pose), q.X);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(pose + 4), q.Y);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(pose + 8), q.Z);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(pose + 12), q.W);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(pose + 16), t.X);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(pose + 20), t.Y);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(pose + 24), t.Z);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(pose + 28), 1);
        }

        return data;
    }
}