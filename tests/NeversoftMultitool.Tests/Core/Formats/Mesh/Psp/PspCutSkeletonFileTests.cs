using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspCutSkeletonFileTests(TestPaths paths)
{
    private const string BuildName = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";

    [Fact]
    public void InvertUniform_PreservesRuntimeTransposeInsteadOfGeneralInverse()
    {
        var authored = new Matrix4x4(
            2, 1, 0, 0,
            0, 3, 0, 0,
            0, 0, 4, 0,
            5, 6, 7, 1);
        var expected = new Matrix4x4(
            2, 0, 0, 0,
            1, 3, 0, 0,
            0, 0, 4, 0,
            -16, -18, -28, 1);
        Assert.Equal(expected, PspCutSkeletonFile.InvertUniform(authored));
        Assert.True(Matrix4x4.Invert(authored, out var mathematicalInverse));
        Assert.NotEqual(mathematicalInverse, expected);
        Assert.NotEqual(Matrix4x4.Identity, authored * expected);
        Assert.NotEqual(authored, PspCutSkeletonFile.InvertUniform(expected));
    }

    [Fact]
    public void NonunitParent_UsesUniformInverseAtBothStepsAndPreservesAuthoredLocals()
    {
        var raw = BuildSkeleton(
            new Bone(1, 0, new Quaternion(0, 0, 0.5f, 0.5f), new Vector3(1, 2, 3)),
            new Bone(2, 1, Quaternion.Identity, new Vector3(4, 5, 6)),
            new Bone(3, 1, Quaternion.Identity, Vector3.Zero));
        Assert.True(PspCutSkeletonFile.TryParse(raw, out var skeleton));
        Assert.Equal(2, skeleton.Version);
        Assert.Equal(0, skeleton.Flags);
        Assert.Equal(new Quaternion(0, 0, -0.5f, 0.5f), skeleton.Bones[0].LocalRotation);
        Assert.Equal(0.5f, skeleton.Bones[0].LocalRotation.LengthSquared());
        Assert.Equal(new Vector3(1, 2, 3), skeleton.Bones[0].LocalTranslation);
        Assert.Equal([-1, 0, 0], skeleton.Bones.Select(bone => bone.ParentIndex));
        Assert.All(skeleton.Bones, bone => Assert.Equal(bone.NameChecksum + 100, bone.FlipChecksum));

        // Hand-evaluated row-vector arithmetic. A general inverse of the parent
        // would recover translation (1,2,3); the PSP's second transpose instead
        // recovers (0.5,1,3), which must feed BOTH child branches.
        Assert.Equal(new Matrix4x4(
            0.5f, 0.5f, 0, 0, -0.5f, 0.5f, 0, 0, 0, 0, 1, 0,
            0.5f, -1.5f, -3, 1), skeleton.Bones[0].InverseBindMatrix);
        Assert.Equal(new Matrix4x4(
            0.5f, 0.5f, 0, 0, -0.5f, 0.5f, 0, 0, 0, 0, 1, 0,
            -1.75f, -3.25f, -9, 1), skeleton.Bones[1].InverseBindMatrix);
        Assert.Equal(new Matrix4x4(
            0.5f, 0.5f, 0, 0, -0.5f, 0.5f, 0, 0, 0, 0, 1, 0,
            0.25f, -0.75f, -3, 1), skeleton.Bones[2].InverseBindMatrix);

        // The PSP correction must not silently change other platforms' parser.
        Assert.True(SkeletonFile.TryParseCutsceneThugFormat(raw, out var legacy));
        Assert.NotEqual(legacy.Bones[0].InverseBindMatrix, skeleton.Bones[0].InverseBindMatrix);
    }

    [Fact]
    public void RigidHierarchy_AgreesWithMathematicalInverse()
    {
        var raw = BuildSkeleton(
            new Bone(1, 0, new Quaternion(0, 0, 1, 0), new Vector3(1, 2, 3)),
            new Bone(2, 1, Quaternion.Identity, new Vector3(4, 5, 6)));
        Assert.True(PspCutSkeletonFile.TryParse(raw, out var skeleton));
        Assert.True(SkeletonFile.TryParseCutsceneThugFormat(raw, out var legacy));
        for (var i = 0; i < skeleton.Bones.Length; i++)
        {
            Assert.Equal(legacy.Bones[i].InverseBindMatrix, skeleton.Bones[i].InverseBindMatrix);
        }
    }

    [Theory]
    [InlineData("short-header")]
    [InlineData("version")]
    [InlineData("flags")]
    [InlineData("zero-count")]
    [InlineData("huge-count")]
    [InlineData("truncated-pose")]
    [InlineData("trailing-byte")]
    [InlineData("zero-name")]
    [InlineData("duplicate-name")]
    [InlineData("root-parent")]
    [InlineData("unknown-parent")]
    [InlineData("second-root")]
    [InlineData("self-parent")]
    [InlineData("forward-parent")]
    [InlineData("nonfinite-q")]
    [InlineData("nonfinite-t")]
    [InlineData("overflow-q")]
    [InlineData("singular-q")]
    public void MalformedOrUnsupportedSkeleton_DeclinesWithoutPublishingPartialRig(string mutation)
    {
        var raw = BuildSkeleton(
            new Bone(1, 0, Quaternion.Identity, Vector3.Zero),
            new Bone(2, 1, Quaternion.Identity, Vector3.Zero),
            new Bone(3, 2, Quaternion.Identity, Vector3.Zero));
        const int firstPose = 12 + 12 * 3;
        switch (mutation)
        {
            case "short-header": raw = raw[..11]; break;
            case "version": PutInt(raw, 0, 3); break;
            case "flags": PutInt(raw, 4, 1); break;
            case "zero-count": PutInt(raw, 8, 0); break;
            case "huge-count": PutInt(raw, 8, int.MaxValue); break;
            case "truncated-pose": raw = raw[..^1]; break;
            case "trailing-byte": raw = [.. raw, 0]; break;
            case "zero-name": PutInt(raw, 12, 0); break;
            case "duplicate-name": PutInt(raw, 16, 1); break;
            case "root-parent": PutInt(raw, 24, 1); break;
            case "unknown-parent": PutInt(raw, 28, 99); break;
            case "second-root": PutInt(raw, 28, 0); break;
            case "self-parent": PutInt(raw, 28, 2); break;
            case "forward-parent": PutInt(raw, 28, 3); break;
            case "nonfinite-q": PutFloat(raw, firstPose, float.NaN); break;
            case "nonfinite-t": PutFloat(raw, firstPose + 16, float.PositiveInfinity); break;
            case "overflow-q": PutFloat(raw, firstPose, float.MaxValue); break;
            case "singular-q":
                PutFloat(raw, firstPose, 0.5f);
                PutFloat(raw, firstPose + 4, 0.5f);
                PutFloat(raw, firstPose + 12, 0f);
                break;
            default: throw new InvalidOperationException(mutation);
        }

        Assert.False(PspCutSkeletonFile.TryParse(raw, out var skeleton));
        Assert.Null(skeleton);
    }

    [Fact]
    public void TranslationFourthLane_IsUnusedRatherThanAnExtraScale()
    {
        var raw = BuildSkeleton(new Bone(1, 0, Quaternion.Identity, new Vector3(1, 2, 3)));
        PutFloat(raw, 12 + 12 + 28, float.NaN);
        Assert.True(PspCutSkeletonFile.TryParse(raw, out var skeleton));
        Assert.Equal(Matrix4x4.CreateTranslation(-1, -2, -3), skeleton.Bones[0].InverseBindMatrix);
    }

    [Fact]
    public void ShippedBoot_PinsTwoUniformInversionsAndLocalParentComposition()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var bootPath = Path.Combine(paths.SampleBuildsDir!, BuildName, "PSP_GAME", "SYSDIR", "BOOT.BIN");
        Assert.SkipWhen(!File.Exists(bootPath), "Remix PSP BOOT.BIN is not available");
        var boot = File.ReadAllBytes(bootPath);
        Assert.Equal("4E364336019F3B561468935B0B5A2E58E30C5EABF6D912A680B67D730AB8FCB1", Hash(boot));
        // Text VA is file offset +0x80. Full loader pin retains the absence of
        // scale division/normalization, not merely the transpose instructions.
        Assert.Equal("83768FC520E320C8716853962CFF9B325D8A256828849E0BE60F956AD0517FA0",
            Hash(boot.AsSpan(0x80 + 0x26474, 0x378)));
        foreach (var address in new[] { 0x2666C, 0x266E0 })
        {
            Assert.Equal(0xF1038027u, Word(boot, address)); // vtfm3.t R*t
            Assert.Equal(0xD000A303u, Word(boot, address + 4)); // vmov
            Assert.Equal(0xD002A723u, Word(boot, address + 8)); // vneg -> -R*t
        }

        // Row-vector stores transpose the upper3x3 and computed translation.
        Assert.Equal(0xFAE00001u, Word(boot, 0x26678));
        Assert.Equal(0xFAE30031u, Word(boot, 0x26684));
        Assert.Equal(0xFAC00001u, Word(boot, 0x266EC));
        Assert.Equal(0xFAC30031u, Word(boot, 0x266F8));
        Assert.Equal(0xF000A488u, Word(boot, 0x266A8)); // row-memory local * parent
    }

    [Fact]
    public void JaVoltraman_MegabeastAuthoredNonunitNeutralHasRuntimeIbmAndExactOwner()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var cutPath = paths.FindSampleFile(BuildName, "ja_voltraman.cut.psp");
        Assert.NotNull(cutPath);
        var backend = ArchiveAssetBackend.TryOpenIncludingCut(cutPath);
        Assert.NotNull(backend);
        using var archive = backend.FileSystem;
        var entry = Assert.Single(backend.Entries, entry => entry.Crc == 0x6F89B175
                                                                 && entry.Name.EndsWith(".ske",
                                                                     StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2_323_164L, entry.Offset);
        Assert.Equal(2_300L, entry.Size);
        var raw = backend.ReadEntryBytes(entry);
        Assert.Equal("47B3475F5AF27A91A7BA0D64CAC25FCD58FA1AE8D58986C071D572BC2DC556AD", Hash(raw));
        Assert.Equal("0692913323CD97BE7F74B4B2C63E2D3FB28FB6409B752B36693B32B60000803F",
            Convert.ToHexString(raw.AsSpan(1692, 32)));
        Assert.True(PspCutSkeletonFile.TryParse(raw, out var skeleton));
        Assert.Equal(52, skeleton.Bones.Length);
        var authored = skeleton.Bones[33];
        Assert.Equal(0xB8B1ED6Eu, authored.NameChecksum);
        Assert.Equal(32, authored.ParentIndex);
        Assert.InRange(authored.LocalRotation.LengthSquared(), 0.5458802f, 0.5458804f);
        for (var lane = 0; lane < 4; lane++)
        {
            var serialized = BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(1692 + 4 * lane));
            var actual = lane switch
            {
                0 => authored.LocalRotation.X,
                1 => authored.LocalRotation.Y,
                2 => authored.LocalRotation.Z,
                _ => authored.LocalRotation.W
            };
            Assert.Equal(BitConverter.SingleToInt32Bits(lane < 3 ? -serialized : serialized),
                BitConverter.SingleToInt32Bits(actual));
        }

        // Independent double-precision transcription of the pinned PSP loader,
        // rounded to float here. The general-inverse implementation differs by
        // 10.7743 in M42 at this descendant; normalizing bone33 is also wrong.
        var expected = new Matrix4x4(
            0.1781293585f, -0.8972129005f, 0.0602351453f, 0,
            -0.6842625929f, -0.1826053886f, -0.6686607318f, 0,
            0.5904104504f, 0.0666651686f, -0.7338949508f, 0,
            -4.4550049651f, 14.1423824205f, 35.7302207172f, 1);
        Assert.Equal(0xCF07341Fu, skeleton.Bones[43].NameChecksum);
        AssertMatrixNear(expected, skeleton.Bones[43].InverseBindMatrix, 0.0003f);
        Assert.True(SkeletonFile.TryParseCutsceneThugFormat(raw, out var legacy));
        Assert.InRange(legacy.Bones[43].InverseBindMatrix.M42 - skeleton.Bones[43].InverseBindMatrix.M42,
            10.773f, 10.776f);

        Assert.True(PspCutSkinRigResolver.TryRead(backend, out var map));
        Assert.True(PspCutSkinRigResolver.TryResolve(map!, 0x72D43C57, out var owner));
        Assert.Equal(0x6F89B175u, owner!.SkeletonNameChecksum);
        var skin = Assert.Single(backend.Entries, candidate => candidate.Crc == owner.SkinNameChecksum
                                                                    && candidate.Offset == owner.SkinOffset &&
                                                                    candidate.Size == owner.SkinSize);
        var mesh = PspGeMeshFile.Parse(backend.ReadEntryBytes(skin));
        Assert.True(PspCutSkinRigResolver.TryPrepare(backend, skin, mesh, map!, out var prepared));
        Assert.Equal(skeleton.Bones[43].InverseBindMatrix, prepared!.Skeleton.Bones[43].InverseBindMatrix);
    }

    [CorpusFact]
    public void EveryPhysicalRemixCutSkeleton_UsesExactRuntimeLoaderWithoutLosingAuthoredPoses()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var directory = Path.Combine(paths.SampleBuildsDir!, BuildName, "PSP_GAME", "USRDIR", "datap", "cutscenes");
        var files = Directory.GetFiles(directory, "*.cut.psp");
        Assert.Equal(78, files.Length);
        var hashes = new HashSet<string>();
        var count = 0;
        foreach (var file in files)
        {
            var backend = ArchiveAssetBackend.TryOpenIncludingCut(file);
            Assert.NotNull(backend);
            using var archive = backend.FileSystem;
            foreach (var entry in backend.Entries.Where(entry =>
                         entry.Name.EndsWith(".ske", StringComparison.OrdinalIgnoreCase)))
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                var raw = backend.ReadEntryBytes(entry);
                Assert.True(PspCutSkeletonFile.TryParse(raw, out var rig), $"{file}::{entry.Name}");
                Assert.InRange(rig.Bones.Length, 2, 55);
                for (var bone = 0; bone < rig.Bones.Length; bone++)
                {
                    var pose = 12 + 12 * rig.Bones.Length + 32 * bone;
                    var expected = Quaternion.Conjugate(new Quaternion(
                        BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(pose)),
                        BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(pose + 4)),
                        BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(pose + 8)),
                        BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(pose + 12))));
                    Assert.Equal(expected, rig.Bones[bone].LocalRotation);
                }

                count++;
                hashes.Add(Hash(raw));
            }
        }

        Assert.Equal(649, count);
        Assert.Equal(318, hashes.Count);
    }

    private static byte[] BuildSkeleton(params Bone[] bones)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(2);
        writer.Write(0);
        writer.Write(bones.Length);
        foreach (var bone in bones)
        {
            writer.Write(bone.Name);
        }

        foreach (var bone in bones)
        {
            writer.Write(bone.Parent);
        }

        foreach (var bone in bones)
        {
            writer.Write(bone.Name + 100);
        }

        foreach (var bone in bones)
        {
            writer.Write(bone.Rotation.X);
            writer.Write(bone.Rotation.Y);
            writer.Write(bone.Rotation.Z);
            writer.Write(bone.Rotation.W);
            writer.Write(bone.Translation.X);
            writer.Write(bone.Translation.Y);
            writer.Write(bone.Translation.Z);
            writer.Write(1f);
        }

        return stream.ToArray();
    }

    private static void PutInt(byte[] raw, int offset, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(offset), value);
    }

    private static void PutFloat(byte[] raw, int offset, float value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(raw.AsSpan(offset), value);
    }

    private static uint Word(byte[] boot, int address)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(0x80 + address));
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static void AssertMatrixNear(Matrix4x4 expected, Matrix4x4 actual, float tolerance)
    {
        for (var row = 0; row < 4; row++)
        {
            for (var column = 0; column < 4; column++)
            {
                Assert.InRange(actual[row, column], expected[row, column] - tolerance, expected[row, column] + tolerance);
            }
        }
    }

    private sealed record Bone(uint Name, uint Parent, Quaternion Rotation, Vector3 Translation);
}