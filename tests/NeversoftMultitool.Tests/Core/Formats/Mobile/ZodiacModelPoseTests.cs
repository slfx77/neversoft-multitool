using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ZodiacModelPoseTests(TestPaths paths)
{
    [Theory]
    [InlineData(73, -181, 319)]
    [InlineData(-219, 341, -87)]
    [InlineData(-512, 511, -257)]
    public void Rotation_AsymmetricAnglesMatchIndependentAxisRotationsAndPreserveRadii(int a, int b, int c)
    {
        var matrix = ZodiacModelPose.RotationMatrixQ30(Pack(a, b, c));
        foreach (var point in new[] { new Vector3(3, -11, 29), new Vector3(-37, 5, 13), new Vector3(17, 23, -7) })
        {
            var expected = Vector3.Transform(point, Matrix4x4.CreateRotationY(-b * MathF.Tau / 1024));
            expected = Vector3.Transform(expected, Matrix4x4.CreateRotationX(-a * MathF.Tau / 1024));
            expected = Vector3.Transform(expected, Matrix4x4.CreateRotationZ(-c * MathF.Tau / 1024));
            var actual = Transform(point, matrix);
            Assert.InRange(Vector3.Distance(expected, actual), 0, 0.00003f);
            Assert.InRange(MathF.Abs(point.Length() - actual.Length()), 0, 0.00001f);
        }
    }

    [Fact]
    public void Rotation_QuarterTurnsHaveExactSignsAndReservedBitsAreRejected()
    {
        var point = new Vector3(3, -11, 29);
        Assert.Equal(new Vector3(3, 29, 11), Transform(point, ZodiacModelPose.RotationMatrixQ30(Pack(256, 0, 0))));
        Assert.Equal(new Vector3(-29, -11, 3), Transform(point, ZodiacModelPose.RotationMatrixQ30(Pack(0, 256, 0))));
        Assert.Equal(new Vector3(-11, -3, 29), Transform(point, ZodiacModelPose.RotationMatrixQ30(Pack(0, 0, 256))));
        Assert.Equal(point, Transform(point, ZodiacModelPose.RotationMatrixQ30(0)));
        Assert.Throws<InvalidDataException>(() => ZodiacModelPose.RotationMatrixQ30(1u << 30));
    }

    [Fact]
    public void UnknownPayloadAndPreCancellationDoNotAcquireNativeProfile()
    {
        Assert.Null(ZodiacModelPose.TryCreate([], token: TestContext.Current.CancellationToken));
        Assert.Null(ZodiacModelPose.TryCreate(ZodiacCorpus.MinimalModel(), token: TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => ZodiacModelPose.TryCreate([], new CancellationToken(true)));
    }

    [CorpusFact]
    public void All5946FramesAnd11688RigidMatricesMatchIndependentOriginalSourceReference()
    {
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "ZodiacModelPoses.json")));
        var models = ZodiacModelBank.Parse(ZodiacCorpus.ReadMember(paths, "modldata.lvc"));
        var frameCount = 0;
        var rigidCount = 0;
        var nonzeroAnchors = 0;
        foreach (var expected in golden.RootElement.GetProperty("models").EnumerateArray())
        {
            var index = expected.GetProperty("index").GetInt32();
            var model = models[index].Model;
            var pose = ZodiacModelPose.TryCreate(model.Data);
            Assert.NotNull(pose);
            Assert.Equal(expected.GetProperty("sha256").GetString(), pose.PayloadSha256);
            Assert.Equal(expected.GetProperty("frames").GetInt32(), pose.FrameCount);
            using var positions = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var matrices = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var pointBytes = new byte[pose.VertexCount * 24];
            var matrixBytes = new byte[36];
            for (var frame = 0; frame < pose.FrameCount; frame++)
            {
                var anchor = pose.ReadAnchor(frame);
                Assert.Equal(0, anchor.OpaqueFourthByte);
                if (anchor.X != 0 || anchor.Y != 0 || anchor.Z != 0)
                {
                    nonzeroAnchors++;
                }

                var points = pose.ReadFrameQ30(frame, TestContext.Current.CancellationToken);
                for (var i = 0; i < points.Length; i++)
                {
                    BinaryPrimitives.WriteInt64LittleEndian(pointBytes.AsSpan(i * 24), points[i].X);
                    BinaryPrimitives.WriteInt64LittleEndian(pointBytes.AsSpan(i * 24 + 8), points[i].Y);
                    BinaryPrimitives.WriteInt64LittleEndian(pointBytes.AsSpan(i * 24 + 16), points[i].Z);
                }

                positions.AppendData(pointBytes);
                foreach (var part in model.Parts.Where(part => part is { IsStatic: true, VertexCount: > 0 }))
                {
                    var record = model.PoseOffset + frame * model.FrameStride + part.FrameOffset;
                    var raw = BinaryPrimitives.ReadUInt32LittleEndian(model.Data.AsSpan(record + 4));
                    var matrix = ZodiacModelPose.RotationMatrixQ30(raw);
                    for (var i = 0; i < 9; i++)
                    {
                        BinaryPrimitives.WriteInt32LittleEndian(matrixBytes.AsSpan(i * 4), matrix[i]);
                    }

                    matrices.AppendData(matrixBytes);
                    rigidCount++;
                }

                frameCount++;
            }

            Assert.Equal(expected.GetProperty("positions_q30_sha256").GetString(),
                Convert.ToHexStringLower(positions.GetHashAndReset()));
            Assert.Equal(expected.GetProperty("matrix_sha256").GetString(),
                Convert.ToHexStringLower(matrices.GetHashAndReset()));
            foreach (var sample in expected.GetProperty("samples").EnumerateArray())
            {
                var frame = sample.GetProperty("frame").GetInt32();
                var points = pose.ReadFrameQ30(frame);
                var glb = pose.ReadGlbFrame(frame);
                var original = sample.GetProperty("positions_q30");
                Assert.Equal(original.GetArrayLength(), points.Length);
                for (var i = 0; i < points.Length; i++)
                {
                    Assert.Equal(
                        new ZodiacModelPose.PointQ30(original[i][0].GetInt64(), original[i][1].GetInt64(),
                            original[i][2].GetInt64()), points[i]);
                    Assert.Equal(new Vector3((float)(2 * points[i].X / (double)ZodiacModelPose.One),
                        (float)(2 * points[i].Z / (double)ZodiacModelPose.One),
                        (float)(-2 * points[i].Y / (double)ZodiacModelPose.One)), glb[i]);
                }
            }
        }

        Assert.Equal((5946, 11688, 5941), (frameCount, rigidCount, nonzeroAnchors));
    }

    [CorpusFact]
    public void ProfileSnapshotsOriginalBytesAndBoundsFrames()
    {
        var original = ZodiacModelBank.Parse(ZodiacCorpus.ReadMember(paths, "modldata.lvc"))[0].Model.Data;
        var pose = ZodiacModelPose.TryCreate(original);
        Assert.NotNull(pose);
        var before = pose.ReadFrameQ30(0);
        original[0xDA0] ^= 1; // Valid vertex mutation must never inherit the known revision's policy.
        Assert.Null(ZodiacModelPose.TryCreate(original));
        Assert.Equal(before, pose.ReadFrameQ30(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => pose.ReadFrameQ30(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => pose.ReadFrameQ30(pose.FrameCount));
        Assert.Throws<OperationCanceledException>(() => pose.ReadFrameQ30(0, new CancellationToken(true)));
    }

    private static uint Pack(int a, int b, int c)
    {
        return (uint)(a & 1023) | ((uint)(b & 1023) << 10) | ((uint)(c & 1023) << 20);
    }

    private static Vector3 Transform(Vector3 value, int[] matrix)
    {
        return new Vector3(
            (float)((matrix[0] * (double)value.X + matrix[1] * (double)value.Y + matrix[2] * (double)value.Z) /
                    ZodiacModelPose.One),
            (float)((matrix[3] * (double)value.X + matrix[4] * (double)value.Y + matrix[5] * (double)value.Z) /
                    ZodiacModelPose.One),
            (float)((matrix[6] * (double)value.X + matrix[7] * (double)value.Y + matrix[8] * (double)value.Z) /
                    ZodiacModelPose.One));
    }
}