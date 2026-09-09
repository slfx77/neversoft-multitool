using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

/// <summary>
///     Pins a native fidelity limitation, not an endorsement of normalized
///     portable playback. Remix copies raw non-unit Q endpoints into a matrix
///     formula that assumes unit Q; the resulting affine distortion is real.
/// </summary>
public sealed class SkaRemixRawEndpointRuntimeTests(TestPaths paths)
{
    private static readonly int[] ExpectedSourceTicks = [4, 17, 18, 25];

    private const string Build = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private const int TextOffset = 0x80;

    [Fact]
    public void Boot_RawFractionZeroAndOneBypassNormalizationBeforeTheMatrixConsumer()
    {
        var data = File.ReadAllBytes(FixturePath("SYSDIR", "BOOT.BIN"));
        Assert.Equal(3_224_425, data.Length);
        Assert.Equal("4E364336019F3B561468935B0B5A2E58E30C5EABF6D912A680B67D730AB8FCB1", Hash(data));
        Pin(0x16C74, 0x270, "509FE0FF7EF899A40DBE153335B769C0746040092703E9A5E9B649346EDBCB40");
        Pin(0x16EB0, 0x238, "2DFB02363FA921FF2F69C22872FFE44367A579CADD9B88956FB151319FEF9E9D");
        Pin(0x167AC, 0x194, "CF0D7AEBD016E0DDFFDA55D6DAEB03F3F13200058905A554BC5FD318510B8F3A");
        Pin(0x8E938, 0x34, "62776297A824526AA3549288E31F834471838DE415F4EAC02EC220B9DFA1011E");
        Pin(0x250F8, 0xBC, "F8010A5B0055794138CE3CFCA2D4E296E40202044689FE42463C9A24EB5CD9C9");
        Pin(0x267EC, 0x1EC, "8F8785A66F9F949CB82411A25F4711604B2E3D81BFE58E7118520D1547D50378");

        // f==0 expands the first short packet directly; f==1 expands the
        // second. Each computes W=signed sqrt(max(0,1-X²-Y²-Z²)), writes the
        // four raw components, and jumps to the common return at 0x170C8.
        // The all-zero XYZ branches write literal identity, not a neutral Q.
        Word(0x16C98, 0x46166032); // c.eq.s fraction, zero
        Word(0x16CB0, 0x4500003F);
        Word(0x16CEC, 0xE618000C); // zero XYZ -> W=1
        Word(0x16D5C, 0x45030001); // negative W² -> zero
        Word(0x16D64, 0xE60C0000);
        Word(0x16D68, 0xE60D0004);
        Word(0x16D6C, 0xE60E0008);
        Word(0x16DA4, 0xE60F000C);
        Word(0x16DA8, 0x100000C7); // bypass NLERP -> return
        Word(0x16DB0, 0x4618A032); // c.eq.s fraction, one
        Word(0x16DB8, 0x4502003F);
        Word(0x16DF4, 0xE618000C); // second zero XYZ -> W=1
        Word(0x16E64, 0x45030001);
        Word(0x16EAC, 0xE60F000C);
        Word(0x16EB0, 0x10000085); // bypass NLERP -> return

        // Only an interior fraction calls shortest-path component interpolation
        // and normalization. There is no normalize-every-key postpass.
        Word(0x170B8, 0x0C005A49); // 16924 -> 167AC
        Word(0x168C4, 0x0C08D8A5); // sqrt(sum Q²)
        Word(0x168D4, 0x46006303); // reciprocal length
        Word(0x168F4, 0xE60C000C);

        // Cutscene scratch Q/T pointers pass directly from the evaluator into
        // Skeleton.Update, then into 267EC with rotate=false, flip=false.
        Word(0x8E954, 0x0C005DCE);
        Word(0x8E960, 0x02E02825);
        Word(0x8E964, 0x0C00943E);
        Word(0x25198, 0x02A02025);
        Word(0x251A4, 0x00003825);
        Word(0x251A8, 0x0C0099FB);
        Word(0x251AC, 0x00004025);
        // The complete pinned helper has no normalization call or division:
        // it immediately squares XYZ and uses the constant diagonal 1.
        Word(0x267F0, 0xC48C0000);
        Word(0x267FC, 0x460C6382);
        Word(0x26800, 0x460D6C02);
        Word(0x26808, 0x460F7C42);
        Word(0x26840, 0x3C083F80);
        Word(0x2686C, 0x46122C81);

        void Pin(int address, int length, string hash)
        {
            Assert.Equal(hash, Hash(data.AsSpan(TextOffset + address, length)));
        }

        void Word(int address, uint word)
        {
            Assert.Equal(word, U32(data, TextOffset + address));
        }
    }

    [Fact]
    public void PeachChest_RawEndpointHasAffineDistortionAndChangesARealWeightedVertex()
    {
        var backend = ArchiveAssetBackend.TryOpenIncludingCut(
            FixturePath("USRDIR", "datap", "cutscenes", "at_peachsceneprt1.cut.psp"));
        Assert.NotNull(backend);
        using var archive = backend.FileSystem;
        var skaEntry = Assert.Single(backend.Entries, entry => entry.Crc == 0xB2B6F5AE
                                                               && entry.Name.EndsWith(".ska",
                                                                   StringComparison.OrdinalIgnoreCase));
        var ska = backend.ReadEntryBytes(skaEntry);
        Assert.Equal(39856L, skaEntry.Offset);
        Assert.Equal(2444, ska.Length);
        Assert.Equal("77B6799E852DCEAD98198AC966F01F9DCFC85655C20618E210BDD90EC4C5F04E", Hash(ska));
        Assert.Equal("0000D2D302", Convert.ToHexString(ska.AsSpan(0x1D7, 5)));
        var tables = SkaArchiveCompressionTableResolver.TryResolve(new ArchiveAssetSource(backend, skaEntry));
        Assert.NotNull(tables);
        var animation = SkaFile.Parse(ska, tables);
        Assert.Equal(192, animation.BoneTracks.Sum(track => track.RotationKeys.Length));
        Assert.Equal(31, animation.BoneTracks.Sum(track => track.RotationKeys.Count(key =>
            key.Rotation.X * key.Rotation.X + key.Rotation.Y * key.Rotation.Y
                                            + key.Rotation.Z * key.Rotation.Z > 1)));

        var rawQ = new Quaternion(-46f / 64, -45f / 64, 2f / 64, 0);
        Assert.Equal(0f, animation.BoneTracks[4].RotationKeys[0].Time);
        Assert.Equal(Quaternion.Conjugate(rawQ), animation.BoneTracks[4].RotationKeys[0].Rotation);
        Assert.Equal(4145f / 4096, rawQ.LengthSquared());
        var rawMatrix = RuntimeMatrix(rawQ, Vector3.Zero);
        var normalizedMatrix = RuntimeMatrix(Quaternion.Normalize(rawQ), Vector3.Zero);
        Assert.InRange(rawMatrix.GetDeterminant(), 1.04842f, 1.04843f);
        var perpendicular = Vector3.Normalize(new Vector3(45, -46, 0));
        Assert.InRange(Vector3.TransformNormal(perpendicular, rawMatrix).Length(), 1.023925f, 1.023927f);
        Assert.InRange(Vector3.Distance(Vector3.TransformNormal(perpendicular, rawMatrix),
            Vector3.TransformNormal(perpendicular, normalizedMatrix)), 0.023924f, 0.023928f);
        // Nonorthogonal rows exclude a single ordinary glTF TRS node: this is
        // not merely a different unit quaternion or an axis-aligned scale.
        Assert.True(Math.Abs(Vector3.Dot(new Vector3(rawMatrix.M11, rawMatrix.M12, rawMatrix.M13),
            new Vector3(rawMatrix.M21, rawMatrix.M22, rawMatrix.M23))) > 0.02f);

        var skeEntry = Assert.Single(backend.Entries, entry => entry.Crc == 0xBD8EA933
                                                               && entry.Name.EndsWith(".ske",
                                                                   StringComparison.OrdinalIgnoreCase));
        var ske = backend.ReadEntryBytes(skeEntry);
        Assert.Equal(1675652L, skeEntry.Offset);
        Assert.Equal(2212, ske.Length);
        // Pin this physical Peach member, not AU5's same-key SKE: their neutral
        // poses differ at bones 21–23 despite identical bone names/hierarchy.
        Assert.Equal("BDD16D004590E33EFD104A3CD618A876B1FADB8097B948DC02E0EB07FA33D0F8", Hash(ske));
        Assert.Equal(2u, U32(ske, 0));
        Assert.Equal(0u, U32(ske, 4));
        Assert.Equal(50u, U32(ske, 8));
        Assert.Equal(0x96EC22F2u, U32(ske, 12 + 4 * 4)); // bone_chest
        var count = checked((int)U32(ske, 8));
        var names = Enumerable.Range(0, count).Select(i => U32(ske, 12 + 4 * i)).ToArray();
        var inverse = new Matrix4x4[count];
        var rawPose = new Matrix4x4[count];
        var normalizedChestPose = new Matrix4x4[count];
        for (var bone = 0; bone < count; bone++)
        {
            var parentName = U32(ske, 12 + 4 * count + 4 * bone);
            var parent = bone == 0 ? -1 : Array.IndexOf(names, parentName);
            Assert.True(parent < bone);
            var offset = 12 + 12 * count + 32 * bone;
            var neutral = RuntimeMatrix(new Quaternion(F32(ske, offset), F32(ske, offset + 4),
                    F32(ske, offset + 8), F32(ske, offset + 12)),
                new Vector3(F32(ske, offset + 16), F32(ske, offset + 20), F32(ske, offset + 24)));
            // Independent transcription of the runtime's rigid inverse, not
            // Matrix4x4.Invert (the separate neutral-IBM correction matters).
            inverse[bone] = RigidInverse(parent >= 0 ? neutral * RigidInverse(inverse[parent]) : neutral);
            var track = animation.BoneTracks[bone];
            var q = track.RotationKeys.Length == 0
                ? Quaternion.Identity
                : Quaternion.Conjugate(track.RotationKeys[0].Rotation);
            var translation = track.TranslationKeys[0].Translation;
            var local = RuntimeMatrix(q, translation);
            rawPose[bone] = parent >= 0 ? local * rawPose[parent] : local;
            // Change ONLY this one endpoint; retain every other raw key and
            // propagate its change into descendants through the same hierarchy.
            local = RuntimeMatrix(bone == 4 ? Quaternion.Normalize(q) : q, translation);
            normalizedChestPose[bone] = parent >= 0 ? local * normalizedChestPose[parent] : local;
        }

        var skinEntry = Assert.Single(backend.Entries, entry => entry.Crc == 0xB2B6F5AE
                                                                && entry.Name.EndsWith(".skin.psp",
                                                                    StringComparison.OrdinalIgnoreCase));
        var skin = backend.ReadEntryBytes(skinEntry);
        Assert.Equal(489260L, skinEntry.Offset);
        Assert.Equal(115004, skin.Length);
        Assert.Equal("34AC9B1B0C34559088B6ED779FB503D3A7E0D90DE230DB4C21477F8AE939EFF0", Hash(skin));
        Assert.Equal("084EA2007C80AE80FFFF007EF700D7FE5900A903",
            Convert.ToHexString(skin.AsSpan(0x182EC, 20)));
        var mesh = Assert.Single(PspGeMeshFile.Parse(skin).Scene.Sectors).Meshes[475];
        var vertex = mesh.Vertices[3];
        Assert.Equal(new Vector3(-18.5625f, 58.5625f, -5.5625f), vertex.Position);
        Assert.Equal(ExpectedSourceTicks, new[]
            { vertex.BoneIndex0, vertex.BoneIndex1, vertex.BoneIndex2, vertex.BoneIndex3 });
        Assert.Equal(new[] { 8 / 248f, 78 / 248f, 162 / 248f, 0 }, new[]
            { vertex.BoneWeight0, vertex.BoneWeight1, vertex.BoneWeight2, vertex.BoneWeight3 });

        Vector3 SkinPoint(Matrix4x4[] pose)
        {
            return Vector3.Transform(vertex.Position, inverse[4] * pose[4]) * vertex.BoneWeight0
                   + Vector3.Transform(vertex.Position, inverse[17] * pose[17]) * vertex.BoneWeight1
                   + Vector3.Transform(vertex.Position, inverse[18] * pose[18]) * vertex.BoneWeight2;
        }

        // Independent raw-byte/double-precision calculation: 0.394318378.
        // This is skeleton-space deformation; actor-world OBA is not required
        // to establish that normalizing this Q changes the authored skin pose.
        var rawPoint = SkinPoint(rawPose);
        var normalizedPoint = SkinPoint(normalizedChestPose);
        Assert.InRange(Vector3.Distance(rawPoint,
            new Vector3(-4.21530012f, 69.48919378f, 56.28565683f)), 0, 0.002f);
        Assert.InRange(Vector3.Distance(normalizedPoint,
            new Vector3(-4.08755379f, 69.85571816f, 56.21617494f)), 0, 0.002f);
        Assert.InRange(Vector3.Distance(rawPoint, normalizedPoint), 0.393f, 0.396f);

        // Production's native descriptor must reproduce this independent raw
        // packet witness, not merely improve agreement with normalized Q/T.
        Assert.True(PspCutSkeletonFile.TryParse(ske, out var nativeRig));
        var stationaryWorld = new SkaBoneTrack
        {
            BoneIndex = 0,
            RotationKeys = [new SkaRotationKey(0, Quaternion.Identity)],
            TranslationKeys = [new SkaTranslationKey(0, Vector3.Zero)],
            SourceRotationTicks = [0],
            SourceTranslationTicks = [0],
            SourceRotationWNegative = [false],
            SourceRotationComponents = [Vector3.Zero]
        };
        var native = PspNativePoseAnimation.Create(animation, nativeRig, stationaryWorld,
            new PspCutAnimationCatalog.Segment(0, 0, 1), null, null);
        var productionPose = native.Evaluate(0);
        for (var bone = 0; bone < count; bone++)
        {
            if (native.Parents[bone] >= 0)
            {
                productionPose[bone] *= productionPose[native.Parents[bone]];
            }
        }

        Assert.InRange(Vector3.Distance(SkinPoint(productionPose),
            new Vector3(-4.21530012f, 69.48919378f, 56.28565683f)), 0, 0.002f);
    }

    private string FixturePath(params string[] parts)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var path = Path.Combine(new[] { paths.SampleBuildsDir!, Build, "PSP_GAME" }.Concat(parts).ToArray());
        Assert.SkipWhen(!File.Exists(path), "Bounded Remix fixture unavailable");
        return path;
    }

    // Raw (not IR-conjugated) Q, transcribed from 0x267EC: negative wx/wy/wz.
    private static Matrix4x4 RuntimeMatrix(Quaternion q, Vector3 t)
    {
        return new Matrix4x4(
            1 - 2 * (q.Y * q.Y + q.Z * q.Z), 2 * (q.X * q.Y - q.W * q.Z), 2 * (q.Z * q.X + q.W * q.Y), 0,
            2 * (q.X * q.Y + q.W * q.Z), 1 - 2 * (q.X * q.X + q.Z * q.Z), 2 * (q.Y * q.Z - q.W * q.X), 0,
            2 * (q.Z * q.X - q.W * q.Y), 2 * (q.Y * q.Z + q.W * q.X), 1 - 2 * (q.X * q.X + q.Y * q.Y), 0,
            t.X, t.Y, t.Z, 1);
    }

    private static Matrix4x4 RigidInverse(Matrix4x4 m)
    {
        return new Matrix4x4(
            m.M11, m.M21, m.M31, 0, m.M12, m.M22, m.M32, 0, m.M13, m.M23, m.M33, 0,
            -(m.M11 * m.M41 + m.M12 * m.M42 + m.M13 * m.M43),
            -(m.M21 * m.M41 + m.M22 * m.M42 + m.M23 * m.M43),
            -(m.M31 * m.M41 + m.M32 * m.M42 + m.M33 * m.M43), 1);
    }

    private static uint U32(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
    }

    private static float F32(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset));
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexString(SHA256.HashData(data));
    }
}