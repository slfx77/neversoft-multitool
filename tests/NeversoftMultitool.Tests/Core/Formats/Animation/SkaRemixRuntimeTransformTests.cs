using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

/// <summary>
///     Independent Remix PSP executable evidence for SKE/SKA transform conventions.
///     These are retained instruction/algebra gates, not a PSP runtime emulator,
///     a claim about CIF ownership, or exhaustive visual animation validation.
/// </summary>
public sealed class SkaRemixRuntimeTransformTests(TestPaths paths)
{
    private const string BuildName = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private const int TextFileOffset = 0x80;

    [Fact]
    public void ShippedBootImage_PinsQuaternionHierarchyInverseBindAndGeUploadConventions()
    {
        var data = ReadPinnedBoot();
        AssertSpans(data,
            (0x2635C, 0x118, "1FFB91FDE45B91A75833C41C5852308C6C79DFE8259CB490BF5A4955F59B0245"),
            (0x26474, 0x378, "83768FC520E320C8716853962CFF9B325D8A256828849E0BE60F956AD0517FA0"),
            (0x267EC, 0x1EC, "8F8785A66F9F949CB82411A25F4711604B2E3D81BFE58E7118520D1547D50378"),
            (0x250F8, 0x380, "F2AA8EBA46B52A194402C2F3A0C3FF0F9EFE0629034D0EFE6831A8610209C544"),
            (0x26228, 0xB8, "A6A55B6DC3FCD2295C7D014AE5CAA0A0D500D9AAA2A57D507D0937FFC88CE6D1"),
            (0x783A4, 0x4AC, "E208B32C4051FD503737314DC89958B4EAAEAF5CD8E42C847A5EAD9FA857C187"),
            (0x170F0, 0x1D8, "D5478DC09A53578856942920A26D3E01CD60C8BFB2AFF2D3443B718CA504536D"));

        // Neutral-pose helper: lv.q C600, vneg.t C600,C600, sv.q C600.
        // Only quaternion XYZ are negated. The following scalar FPU arithmetic
        // is the usual quaternion matrix formula and translation is copied raw.
        AssertInstructions(data,
            (0x26360, 0xD8980000u), (0x26364, 0xD0029818u), (0x26368, 0xF8980000u),
            (0x26460, 0xD8B80000u), (0x26464, 0xF8980000u),
            (0x26604, 0x0C0098D7u)); // loader calls 0x2635C

        // Animation helper implements the same conjugation algebra by negating
        // wz, wy, wx products, without modifying the input quaternion. Its
        // caller passes rotate=false, flip=false, including the JAL delay slot.
        AssertInstructions(data,
            (0x251A4, 0x00003825u), (0x251A8, 0x0C0099FBu), (0x251AC, 0x00004025u),
            (0x26854, 0x46007BC7u), (0x26860, 0x46006B47u), (0x26868, 0x46006307u),
            (0x268F0, 0xC4AC0000u), (0x268F8, 0xE4CC0030u),
            (0x268FC, 0xC4AC0004u), (0x26900, 0xE4CC0034u),
            (0x26904, 0xC4AC0008u), (0x26910, 0xE4CC0038u));

        // Parent pointers are resolved through the serialized parent-name table,
        // never by assuming bone i-1. Each pointer addresses a 64-byte matrix.
        // 0xF000A488 has VS=0x24 (transposed second matrix), VT=0 (first),
        // VD=8: its row-major memory result is first * second. VFPU register
        // interpretation was cross-checked against the primary implementations:
        // https://github.com/hrydgard/ppsspp/blob/master/Core/MIPS/InterpreterVFPU.cpp
        // https://github.com/hrydgard/ppsspp/blob/master/Core/MIPS/MIPSVFPUUtils.cpp
        AssertInstructions(data,
            (0x26268, 0x0C009287u), // GetParentName(index)
            (0x26294, 0x0C00928Bu), // GetParentIndex(index)
            (0x262A4, 0x00023180u), (0x262B0, 0xACA40004u),
            (0x25258, 0x8E040004u), // selected parent matrix
            (0x2527C, 0xF000A488u), // local * parent
            (0x252E0, 0x0C0092CBu), // obtain inverse-neutral array
            (0x253F8, 0xF000A488u)); // inverse-neutral * current-global

        // The loader obtains the parent's forward matrix by rigid inversion,
        // multiplies local * parent, then rigid-inverts the resulting global.
        // vtfm3.t computes R*t, vmov/vneg place -R*t in the transposed column,
        // row-vector stores transpose the full matrix back to ordinary memory.
        AssertInstructions(data,
            (0x2666C, 0xF1038027u), (0x26670, 0xD000A303u), (0x26674, 0xD002A723u),
            (0x266A8, 0xF000A488u),
            (0x266E0, 0xF1038027u), (0x266E4, 0xD000A303u), (0x266E8, 0xD002A723u),
            (0x266EC, 0xFAC00001u), (0x266F0, 0xFAC10011u),
            (0x266F4, 0xFAC20021u), (0x266F8, 0xFAC30031u));

        // Standard T components are signed shorts scaled by 1/32. No additional
        // scale appears in the quaternion/translation-to-matrix helper above.
        AssertInstructions(data,
            (0x170F4, 0x3C073D00u), (0x170FC, 0x44877000u),
            (0x17180, 0x84A60002u), (0x17194, 0x460E6302u),
            (0x1719C, 0x84A60004u), (0x171B0, 0x460E6302u),
            (0x171B8, 0x84A50006u), (0x171D0, 0x460E6302u));

        // GE upload changes basis, not the authored skeletal units. Its linear
        // factor is 4/16, its translation factor is 1/8192. Both also receive
        // the same optional model/weight factor, irrelevant to their ratio.
        Assert.Equal(16f, BitConverter.ToSingle(data, TextFileOffset + 0x262A70));
        AssertInstructions(data,
            (0x785F8, 0x3C044080u), (0x78608, 0xC48C2A70u), (0x7860C, 0x460C6B43u),
            (0x78610, 0x3C043900u), (0x7865C, 0x3C062B00u),
            (0x78664, 0xC62E0000u), (0x78684, 0xC6300008u), (0x78694, 0x46008387u),
            (0x786A8, 0xC6310004u),
            (0x78794, 0xC62E0030u), (0x78798, 0x460C7382u),
            (0x787B4, 0xC6300038u), (0x787C8, 0x46008387u),
            (0x787DC, 0xC6310034u), (0x787F8, 0x26310040u));
    }

    [Fact]
    public void ShippedBootImage_PinsShortestPathNormalizedLinearQuaternionInterpolation()
    {
        var data = ReadPinnedBoot();
        AssertSpans(data,
            (0x167AC, 0x194, "CF0D7AEBD016E0DDFFDA55D6DAEB03F3F13200058905A554BC5FD318510B8F3A"),
            (0x170A8, 0x20, "E8D7BAB2D06A66D2687C4F4DFFD2D0125FA50236CC1E9AF447F38BE1ABB0C09C"),
            (0x17F70, 0x144, "635B5B9B89C0F4A3ED1115B82137F3F82D8F5102FA95AA636CC56EDA26DD1BBD"));

        // Raw compressed-key interpolation passes the expanded endpoints and
        // fraction to 0x16924, whose wrapper calls 0x167AC. That helper tests
        // the quaternion dot product and negates the second endpoint if it is
        // negative, then evaluates each component as a + (b - a) * fraction.
        // It normalizes the resulting four-vector: this is NLERP, not SLERP.
        // These pins describe runtime behavior, they do not assert fidelity of
        // any exporter interpolation mode or of complete character playback.
        AssertInstructions(data,
            (0x170B8, 0x0C005A49u), (0x170BC, 0x4600A306u),
            (0x1692C, 0x0C0059EBu),
            (0x16800, 0x4610683Cu), (0x16818, 0x45000010u),
            (0x16824, 0x46006B47u), (0x1682C, 0x46007387u),
            (0x16834, 0x46007BC7u), (0x1683C, 0x46008407u),
            (0x16864, 0x460D7381u), (0x16868, 0x460C7382u), (0x1686C, 0x460E6D00u),
            (0x16878, 0x460F8401u), (0x1687C, 0x460C8402u), (0x16880, 0x46107D80u),
            (0x1688C, 0x460D7381u), (0x16890, 0x460C7382u), (0x16894, 0x460E6E00u),
            (0x168A0, 0x460F8401u), (0x168A4, 0x460C8302u), (0x168A8, 0x460C7E80u),
            (0x168C4, 0x0C08D8A5u), // sqrt(sum of squared components)
            (0x168D4, 0x46006303u), // reciprocal length
            (0x168D8, 0x46146342u), (0x168E0, 0x46166342u),
            (0x168E8, 0x46186342u), (0x168F0, 0x461A6302u));

        // The alternate cached-key path repeats the component-linear and
        // normalization operations inline instead of calling the helper.
        AssertInstructions(data,
            (0x17FB0, 0x4616603Cu), (0x17FC4, 0x46006307u),
            (0x18000, 0x461A6301u), (0x18014, 0x46146302u), (0x18028, 0x460CD680u),
            (0x18058, 0x0C08D8A5u), (0x1808C, 0x460C6B03u),
            (0x18090, 0x461A6382u), (0x18094, 0x461863C2u),
            (0x18098, 0x46166402u), (0x180A4, 0x46146302u));
    }

    [Fact]
    public void ShippedBootImage_PinsLiteralConstantsAndDistinctMissingChannelRules()
    {
        var data = ReadPinnedBoot();
        AssertSpans(data,
            (0x8E8F4, 0x78, "74D8DAA0E7FD8695C9147816CA4039CDE8B4F9106C9EE43AAE33C5A6917D9EC7"),
            (0x17C8C, 0xDC, "107C2AEE74AD4A7AB347F1DEE637D5D117484A7ED9CE0E6378FD32C7409F2693"),
            (0x181F4, 0x3C, "360BE217C6B0D4126C0144BF0702D206CBF4ABF5DF5191D0A1B7CB04FD0B0EF4"));

        // Every cutscene update copies the raw SKE local translations into its
        // scratch pose. +0x58C is initialized by the loader, NOT an IBM column.
        AssertInstructions(data,
            (0x26544, 0xAE02058Cu),
            (0x265EC, 0x8E04058Cu), (0x265F4, 0xDAB80000u), (0x265F8, 0xF8980000u),
            (0x8E8F4, 0x8E050008u), (0x8E8FC, 0x8CBE058Cu),
            (0x8E900, 0x00023100u), (0x8E904, 0x02A02025u),
            (0x8E908, 0x0C08A3BDu), (0x8E90C, 0x03C02825u),
            (0x8E954, 0x0C005DCEu), (0x8E964, 0x0C00943Eu));

        // An empty Q track explicitly writes identity, even when bind rotation
        // is nonidentity. The ordinary nonpartial CUT path does not inherit Q.
        AssertInstructions(data,
            (0x17C8C, 0x4480B000u), (0x17C98, 0x3C083F80u), (0x17CA0, 0x4488C000u),
            (0x17D48, 0x94840000u), (0x17D4C, 0x14800006u),
            (0x17D54, 0xE6F60000u), (0x17D58, 0xE6F60004u),
            (0x17D5C, 0xE6F60008u), (0x17D64, 0xE6F8000Cu));

        // Do not infer an unconditional empty-T fallback from the preseed:
        // the no-write size-zero branch additionally requires flags bit 17.
        // Neither of the two accepted Remix CUT flags sets that bit.
        AssertInstructions(data,
            (0x181F8, 0x3C040002u), (0x18200, 0x00A42824u),
            (0x18214, 0x94A50000u), (0x18218, 0x1CA00005u),
            (0x18224, 0x00A42024u), (0x18228, 0x5480015Eu));
        Assert.Equal(0u, 0x06919000u & 0x20000u);
        Assert.Equal(0u, 0x06919100u & 0x20000u);

        // A serialized zero Q is a literal identity, not a placeholder for the
        // neutral rotation, the T expander likewise writes literal zero / 32.
        AssertInstructions(data,
            (0x16CBC, 0x5480000Cu), (0x16CC8, 0x54800009u), (0x16CD4, 0x54800006u),
            (0x16CDC, 0xE6160000u), (0x16CE0, 0xE6160004u),
            (0x16CE4, 0xE6160008u), (0x16CEC, 0xE618000Cu),
            (0x17198, 0xE48C0000u), (0x171B4, 0xE48C0004u), (0x171D8, 0xE48C0008u));
    }

    [Fact]
    public void PeachNeutralSkeleton_AgreesWithPspConjugationHierarchyAndRigidInverse()
    {
        _ = ReadPinnedBoot();
        var data = ReadCutMember("at_peachsceneprt1.cut.psp", 0xBD8EA933, ".ske", out _);
        Assert.Equal(2212, data.Length);
        Assert.Equal("BDD16D004590E33EFD104A3CD618A876B1FADB8097B948DC02E0EB07FA33D0F8", Hash(data));
        var skeleton = SkeletonFile.Parse(data);
        Assert.Equal(50, skeleton.Bones.Length);
        var runtimeInverse = new Matrix4x4[50];

        for (var bone = 0; bone < runtimeInverse.Length; bone++)
        {
            var poseOffset = 12 + 12 * runtimeInverse.Length + 32 * bone;
            var q = new Quaternion(F32(data, poseOffset), F32(data, poseOffset + 4),
                F32(data, poseOffset + 8), F32(data, poseOffset + 12));
            var t = new Vector3(F32(data, poseOffset + 16), F32(data, poseOffset + 20), F32(data, poseOffset + 24));
            var runtimeLocal = RuntimeLocal(q, t);
            var parsed = skeleton.Bones[bone];
            AssertMatrixNear(runtimeLocal,
                Matrix4x4.CreateFromQuaternion(parsed.LocalRotation) *
                Matrix4x4.CreateTranslation(parsed.LocalTranslation),
                0.000002f);

            var parentName = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12 + 4 * 50 + 4 * bone));
            var parent = -1;
            if (bone != 0)
            {
                parent = Array.FindIndex(skeleton.Bones, candidate => candidate.NameChecksum == parentName);
                Assert.InRange(parent, 0, bone - 1);
            }

            Assert.Equal(parent, parsed.ParentIndex);
            var global = parent < 0 ? runtimeLocal : runtimeLocal * RigidInverse(runtimeInverse[parent]);
            runtimeInverse[bone] = RigidInverse(global);
            // The application uses a general inverse, the PSP a rigid inverse.
            // Authored float quaternions differ slightly from exact unit length.
            AssertMatrixNear(runtimeInverse[bone], parsed.InverseBindMatrix, 0.001f);
        }

        Assert.NotEqual(Quaternion.Identity, skeleton.Bones[0].LocalRotation);
        Assert.Equal(new Vector3(0f, 2.3252788E-08f, 39.328308f), skeleton.Bones[1].LocalTranslation);
    }

    [Fact]
    public void PeachCompactKey_UsesLiteralLocalPoseAndMatchesPackedGeBasisAndUnits()
    {
        _ = ReadPinnedBoot();
        var data = ReadCutMember("at_peachsceneprt2.cut.psp", 0xB2B6F627, ".ska", out var table);
        Assert.Equal("1F5E3EB59F1047061E1B3150A972AC3A49F2A051EE3D4EFB87A37CEEC9AE623E", Hash(data));
        // The selected direct key has no table lookup, so its independent raw
        // values can be checked without sharing compression-table lookup code.
        // Other tracks in this same clip do require the authored owner's table.
        Assert.NotNull(table);
        var animation = SkaFile.Parse(data, table);
        var track = animation.BoneTracks[1];
        var qKey = Assert.Single(track.RotationKeys);
        var tKey = Assert.Single(track.TranslationKeys);
        var x = 13 / 64f;
        var z = -8 / 64f;
        var rawQ = new Quaternion(x, 0f, z, MathF.Sqrt(1f - x * x - z * z));
        var rawT = new Vector3(0, -35 / 32f, 118 / 32f);
        Assert.Equal(1744 / 60f, qKey.Time);
        Assert.Equal(rawT, tKey.Translation);
        var local = RuntimeLocal(rawQ, rawT);
        AssertMatrixNear(local, Matrix4x4.CreateFromQuaternion(qKey.Rotation)
                                * Matrix4x4.CreateTranslation(tKey.Translation), 0.000002f);

        // Transcription of the upload's twelve matrix components, before the
        // shared optional model/weight factor and GE's float24 truncation.
        // GE signed-short positions are normalized by 32768 before skinning:
        // https://github.com/hrydgard/ppsspp/blob/master/GPU/Common/VertexDecoderCommon.cpp
        var ge = new Matrix4x4(
            local.M11 / 4, -local.M13 / 4, local.M12 / 4, 0,
            -local.M31 / 4, local.M33 / 4, -local.M32 / 4, 0,
            local.M21 / 4, -local.M23 / 4, local.M22 / 4, 0,
            local.M41 / 8192, -local.M43 / 8192, local.M42 / 8192, 1);
        var packed = new Vector3(123, -257, 89);
        var geResult = Vector3.Transform(packed / 32768f, ge) * 8192f;
        var parserPosition = PackedToSkeletonBasis(packed) / 16f;
        var expected = Vector3.Transform(parserPosition, local);
        Assert.True(Vector3.Distance(expected, PackedToSkeletonBasis(geResult)) < 0.00001f);
    }

    // Direct transcription of 0x267EC's unflipped/unrotated scalar arithmetic.
    // In particular, wx/wy/wz are NEGATED, this is not Matrix4x4's raw-q basis.
    private static Matrix4x4 RuntimeLocal(Quaternion q, Vector3 t)
    {
        var xx = q.X * q.X;
        var yy = q.Y * q.Y;
        var zz = q.Z * q.Z;
        var yz = q.Y * q.Z;
        var zx = q.Z * q.X;
        var xy = q.X * q.Y;
        var wx = -(q.W * q.X);
        var wy = -(q.W * q.Y);
        var wz = -(q.W * q.Z);
        return new Matrix4x4(
            1 - 2 * (yy + zz), 2 * (xy + wz), 2 * (zx - wy), 0,
            2 * (xy - wz), 1 - 2 * (xx + zz), 2 * (yz + wx), 0,
            2 * (zx + wy), 2 * (yz - wx), 1 - 2 * (xx + yy), 0,
            t.X, t.Y, t.Z, 1);
    }

    private static Matrix4x4 RigidInverse(Matrix4x4 m)
    {
        return new Matrix4x4(
            m.M11, m.M21, m.M31, 0,
            m.M12, m.M22, m.M32, 0,
            m.M13, m.M23, m.M33, 0,
            -(m.M11 * m.M41 + m.M12 * m.M42 + m.M13 * m.M43),
            -(m.M21 * m.M41 + m.M22 * m.M42 + m.M23 * m.M43),
            -(m.M31 * m.M41 + m.M32 * m.M42 + m.M33 * m.M43), 1);
    }

    private static Vector3 PackedToSkeletonBasis(Vector3 value)
    {
        return new Vector3(value.X, value.Z, -value.Y);
    }

    private byte[] ReadCutMember(string fileName, uint checksum, string extension, out SkaCompressTable? table)
    {
        var path = Path.Combine(paths.SampleBuildsDir!, BuildName, "PSP_GAME", "USRDIR", "datap", "cutscenes",
            fileName);
        Assert.True(File.Exists(path));
        var backend = ArchiveAssetBackend.TryOpenIncludingCut(path);
        Assert.NotNull(backend);
        using var archive = backend.FileSystem;
        var entry = Assert.Single(backend.Entries, entry => entry.Crc == checksum
                                                                 && entry.Name.EndsWith(extension,
                                                                     StringComparison.OrdinalIgnoreCase));
        var source = new ArchiveAssetSource(backend, entry);
        table = extension == ".ska" ? SkaArchiveCompressionTableResolver.TryResolve(source) : null;
        return source.ReadBytes();
    }

    private byte[] ReadPinnedBoot()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var path = Path.Combine(paths.SampleBuildsDir!, BuildName, "PSP_GAME", "SYSDIR", "BOOT.BIN");
        Assert.SkipWhen(!File.Exists(path), "Remix PSP BOOT.BIN is not available");
        var data = File.ReadAllBytes(path);
        Assert.Equal(3_224_425, data.Length);
        Assert.Equal("4E364336019F3B561468935B0B5A2E58E30C5EABF6D912A680B67D730AB8FCB1", Hash(data));
        return data;
    }

    private static float F32(byte[] bytes, int offset)
    {
        return BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset));
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static void AssertSpans(byte[] bytes, params (int Address, int Length, string Hash)[] spans)
    {
        foreach (var span in spans)
        {
            Assert.Equal(span.Hash, Hash(bytes.AsSpan(TextFileOffset + span.Address, span.Length)));
        }
    }

    private static void AssertInstructions(byte[] bytes, params (int Address, uint Word)[] instructions)
    {
        foreach (var (address, word) in instructions)
        {
            Assert.Equal(word, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(TextFileOffset + address)));
        }
    }

    private static void AssertMatrixNear(Matrix4x4 expected, Matrix4x4 actual, float tolerance)
    {
        for (var row = 0; row < 4; row++)
        {
            for (var column = 0; column < 4; column++)
            {
                Assert.True(MathF.Abs(expected[row, column] - actual[row, column]) <= tolerance,
                $"Matrix[{row},{column}]: expected {expected[row, column]}, found {actual[row, column]}");
            }
        }
    }
}