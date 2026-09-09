using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

/// <summary>
///     Independent shipped-ELF evidence for CUT object placement. These instruction
///     and algebra pins are not an emulator, a renderer-fidelity claim, or permission
///     to infer ownership from compatible bone counts. Addresses are MIPS text VAs.
/// </summary>
public sealed class PspCutObjectPlacementRuntimeTests(TestPaths paths)
{
    private const string BuildName = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private const int TextFileOffset = 0x80;

    [Fact]
    public void ShippedRuntime_BodyUsesExactObjectNameObaTrackAfterSkeletalUpdate()
    {
        var data = ReadBoot();
        AssertSpans(data,
            (0x8EE50, 0x28, "31DEDA72F69501CF915E6E5569B408D0D18E62EC72A2A66374A6F37F9983448C"),
            (0x91C44, 0x50, "DACE93F064A39456DC97FB1C079B11080FDE5BE50C42CAC60024F941D10CE4D6"),
            (0x90B5C, 0x94, "1FE550F366A5CEB3CB1A8E4BFFF97504E9A45AC47FE732C92B725B3723D08759"),
            (0x8E4FC, 0x118, "1FFB91FDE45B91A75833C41C5852308C6C79DFE8259CB490BF5A4955F59B0245"));

        // Retained corroboration: Sample/thug/Code/Sk/Objects/cutscenedetails.cpp
        // 4002-4075, 4422-4427 and 4897-4939. ObjectInfo +0 is ObjectName,
        // +14 is the composite object, +18 its parent, +1C the OBA index.
        // Boned animation precedes moving objects, heads need this frame's neck.
        AssertInstructions(data,
            (0x8EE5C, 0x0C023A07u), (0x8EE64, 0x0C0241E6u),
            // GetBoneName(index) must equal ObjectName before recording index.
            (0x91C60, 0x0C005600u), (0x91C64, 0x02002825u),
            (0x91C68, 0x8E640000u), (0x91C6C, 0x14820003u),
            (0x91C78, 0xAE70001Cu),
            // Missing OBA index (-1) skips this branch, each Q is sixteen bytes.
            (0x90B5C, 0x8E04001Cu), (0x90B60, 0x2405FFFFu),
            (0x90B64, 0x10850022u), (0x90B80, 0x8E05001Cu),
            (0x90B84, 0x00052900u), (0x90B88, 0x00A42021u),
            (0x90B90, 0x0C02393Fu), // QuatVecToMatrix(Q, zero T)
            (0x90B9C, 0x0C020F4Du), // SetMatrix
            (0x90BA4, 0x264400E0u), (0x90BC4, 0xF8800000u), // display matrix
            (0x90BC8, 0x26440050u), (0x90BD0, 0x8E06001Cu),
            (0x90BD4, 0x00063100u), (0x90BD8, 0x00C52821u),
            (0x90BDC, 0xD8B80000u), (0x90BE0, 0xF8980000u), // authored OBA T
            (0x90BE8, 0x0C023CBEu)); // update_model_component

        // lv.q, vneg.t, sv.q: negate only raw quaternion XYZ, not W.
        // The following scalar arithmetic is the ordinary quaternion matrix.
        // No fixed 90-degree correction is active (retained source 4909-4922).
        AssertInstructions(data,
            (0x8E500, 0xD8980000u), (0x8E504, 0xD0029818u),
            (0x8E508, 0xF8980000u), (0x8E600, 0xD8B80000u),
            (0x8E604, 0xF8980000u), (0x8E608, 0xE4C4003Cu));
    }

    [Fact]
    public void ShippedRuntime_HeadParentIsExactObjectNameMinusOneAndBypassesOwnOba()
    {
        var data = ReadBoot();
        AssertSpans(data,
            (0x91A24, 0x40, "33CA5FEA821A19430E14F793D811B54737E9B8EF87F47F15CC5FE2A732FA544D"),
            (0x909BC, 0x1A0, "7CCC6F3061DA92438402AEE5753B2938A42A535F66BE86E8C565EE15DA379C3D"));

        // cutscenedetails.cpp 4007-4011: this is numeric authored naming, not
        // TOC adjacency, filename similarity, or an equal-bone-count heuristic.
        // The runtime links any such parent, a portable importer may be stricter.
        AssertInstructions(data,
            (0x91A30, 0x8E650000u), (0x91A38, 0x0C023B28u),
            (0x91A3C, 0x24A5FFFFu), // get_object_info(ObjectName - 1), delay slot
            (0x91A44, 0x1080007Fu), (0x91A4C, 0x8C850014u),
            (0x91A50, 0xAE650018u),
            // Non-null parent takes precedence over the object's OBA index.
            (0x909BC, 0x8E040018u), (0x909C0, 0x10800066u),
            (0x909C8, 0x8E100018u),
            // Parent skeleton component 222756D5, bone_neck 5A0E0860.
            (0x909CC, 0x3C052227u), (0x909D0, 0x24A556D5u),
            (0x909F4, 0x0C029CDEu), (0x90A00, 0x3C045A0Eu),
            (0x90A04, 0x24950860u), (0x90A14, 0x0C00969Bu), // GetBonePosition
            (0x90A28, 0x263000E0u), (0x90A3C, 0xF198A099u),
            (0x90A44, 0x26310050u), (0x90A50, 0x60199892u),
            (0x90A5C, 0xF8B80000u), (0x90A60, 0xE656005Cu),
            (0x90A6C, 0x0C0095FDu)); // GetBoneMatrix(neck)

        // Source 4853-4895: position = parent.position + neck.position *
        // parent.display, orientation = neck.matrix * parent.objectWorld.
        // F000A488's ordinary memory output is first * second, as independently
        // pinned in SkaRemixRuntimeTransformTests, load registers make order explicit.
        AssertInstructions(data,
            (0x90AB4, 0xDA630030u), (0x90AC0, 0xDA600000u), // first: neck
            (0x90AC4, 0xDAA70030u), (0x90AD0, 0xDAA40000u), // second: parent world
            (0x90AD4, 0xF000A488u), (0x90AE4, 0xFA680000u),
            // Clear only the resulting translation for display rotation.
            (0x90AEC, 0xE7B40080u), (0x90AF0, 0xE7B40084u),
            (0x90AF4, 0xE7B40088u), (0x90AF8, 0xE7B6008Cu),
            (0x90B08, 0x0C020F4Du), (0x90B10, 0x264400E0u),
            (0x90B4C, 0x0C023CBEu),
            (0x90B54, 0x10000026u)); // skips the complete direct-OBA branch
    }

    [Fact]
    public void ShippedRuntime_RefObjectNameChangesModelButNotTransformOrSkeletonSource()
    {
        var data = ReadBoot();
        AssertSpans(data,
            (0x8F2F8, 0x1A8, "7F73E620EB1E991BA4FE36A0DFEDB372F9C1673956F33A38AE4AC661CE649806"));

        // cutscenedetails.cpp 4703-4772: hidden originals skip rendering,
        // references replace the recipient model, not the original CUT pose.
        // s0 retains the original object, s1 becomes the referenced object,
        // s3 is its model, s2 points to the original object's copied world matrix.
        AssertInstructions(data,
            (0x8F308, 0x00A08025u),
            (0x8F344, 0x30840004u), (0x8F350, 0x14800006u),
            (0x8F358, 0x9224023Cu), (0x8F35C, 0x14800005u),
            (0x8F374, 0x0C025719u), // GetRefObjectName
            (0x8F37C, 0x0C020B5Bu), (0x8F384, 0x00408825u),
            (0x8F398, 0x8E530210u),
            (0x8F3C8, 0x0C020E71u), (0x8F3CC, 0x02002025u), // ORIGINAL skeleton
            (0x8F3D4, 0x260400E0u), (0x8F3F4, 0xFA400000u), // ORIGINAL display
            (0x8F3FC, 0x26140050u), (0x8F400, 0xDA980000u),
            (0x8F404, 0xF8980000u), // ORIGINAL position
            (0x8F40C, 0x0C029CDEu),
            (0x8F414, 0x02602025u), (0x8F418, 0x02402825u),
            (0x8F41C, 0x02A03025u), (0x8F420, 0x0C012EA2u),
            (0x8F424, 0x00403825u), // Render(refModel, originalWorld, false, originalSkeleton)
            (0x8F42C, 0x0C020F39u), (0x8F430, 0x02802825u)); // ref position follows original
    }

    [Fact]
    public void ShippedRuntime_GetBoneMatrixPreservesPositionAcrossOptionalDummyScaleCorrection()
    {
        var data = ReadBoot();
        AssertSpans(data,
            (0x257F4, 0x27C, "822F9477E5A67BA9B3551763C4ABFE5A3001624775A885CA5D6C2D39E3A8A267"),
            (0x25A6C, 0x150, "85685757D6E9841B5EEDD47F802C4D8030D45322C72F116FCA5E098B3DC5DD8E"));

        // Sample/thug/Code/Gfx/Skeleton.cpp 1173-1224: GetBoneMatrix starts
        // with InvertUniform(IBM_neck) * skinPalette_neck. The skeletal palette
        // itself is IBM_neck * animatedGlobal_neck, not an attachment matrix.
        AssertInstructions(data,
            (0x25834, 0x12800045u), // missing bone returns false
            (0x25840, 0x8E240004u), (0x25844, 0x00139980u),
            (0x2586C, 0x0C0092CBu),
            (0x258AC, 0xF1038027u), (0x258B0, 0xD000A303u),
            (0x258B4, 0xD002A723u), // uniform inversion
            (0x25910, 0xF000A488u),
            // Exact dummy_scale_zz key, conditional on its presence in THIS rig.
            (0x25924, 0x3C059F17u), (0x25928, 0x24A53EEBu),
            (0x2592C, 0x0C0096F2u), (0x25938, 0x2404FFFFu),
            (0x2593C, 0x16440005u), (0x25944, 0x10000037u),
            // Save neck translation, replace with (0,0,0,1), then obtain dummy IBM.
            (0x2595C, 0xDAB80000u), (0x25960, 0xFA980000u),
            (0x25988, 0xFAB80000u), (0x2598C, 0x0C0092CBu),
            (0x25994, 0x00122180u),
            (0x259C0, 0xAFA50138u), (0x259C4, 0xAFB3013Cu),
            (0x25A08, 0xF000A488u), // dummyIBM * translation-cleared neck
            (0x25A1C, 0xDA980000u), (0x25A20, 0xFAB80000u)); // restore neck translation
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoncommutingHeadWitness_PinsNeckThenBodyOrderAndOrientationOnlyDummyCorrection(bool hasDummy)
    {
        // Integer quarter turns keep this independent algebra witness exact.
        // Row-vector order: head local * neck attachment * body OBA world.
        var neck = new Matrix4x4(0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 2, 3, 4, 1);
        var bodyWorld = new Matrix4x4(1, 0, 0, 0, 0, 0, 1, 0, 0, -1, 0, 0, 10, 20, 30, 1);
        var headLocal = new Matrix4x4(0, 0, -1, 0, 0, 1, 0, 0, 1, 0, 0, 0, 1, 2, 3, 1);
        var attachment = neck;
        if (hasDummy)
        {
            // Deliberately nonzero dummy translation must NOT relocate the head.
            var dummyIbm = new Matrix4x4(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 7, 11, 13, 1);
            attachment.Translation = Vector3.Zero;
            attachment = dummyIbm * attachment;
            attachment.Translation = neck.Translation;
        }

        var display = bodyWorld;
        display.Translation = Vector3.Zero;
        var headPosition = Vector3.Transform(neck.Translation, display) + bodyWorld.Translation;
        var headWorld = attachment * bodyWorld;
        Assert.Equal(new Vector3(12, 16, 33), headPosition);
        Assert.Equal(headPosition, headWorld.Translation);
        Assert.NotEqual(headPosition, (bodyWorld * attachment).Translation);

        var expectedWorld = hasDummy
            ? new Matrix4x4(0, 0, 1, 0, 0, 1, 0, 0, -1, 0, 0, 0, 12, 16, 33, 1)
            : new Matrix4x4(0, 0, 1, 0, -1, 0, 0, 0, 0, -1, 0, 0, 12, 16, 33, 1);
        Assert.Equal(expectedWorld, headWorld);
        var corner = Vector3.Transform(new Vector3(3, 5, 7), headLocal * headWorld);
        Assert.Equal(hasDummy ? new Vector3(12, 23, 41) : new Vector3(5, 16, 41), corner);
        // An unrelated own-head OBA must not participate, even if it is present.
        var ownOba = Matrix4x4.CreateTranslation(100, 200, 300);
        Assert.NotEqual(corner, Vector3.Transform(new Vector3(3, 5, 7), headLocal * ownOba * headWorld));
    }

    private byte[] ReadBoot()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var path = Path.Combine(paths.SampleBuildsDir!, BuildName, "PSP_GAME", "SYSDIR", "BOOT.BIN");
        Assert.SkipWhen(!File.Exists(path), "Remix PSP BOOT.BIN is not available");
        var data = File.ReadAllBytes(path);
        Assert.Equal(3_224_425, data.Length);
        Assert.Equal("4E364336019F3B561468935B0B5A2E58E30C5EABF6D912A680B67D730AB8FCB1", Hash(data));
        Assert.Equal(0x464C457Fu, U32(data, 0));
        Assert.Equal(1, data[4]); // ELF32
        Assert.Equal(1, data[5]); // little endian
        Assert.Equal(8, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(18))); // MIPS
        var sections = checked((int)U32(data, 32));
        Assert.Equal(0u, U32(data, sections + 40 + 12));
        Assert.Equal((uint)TextFileOffset, U32(data, sections + 40 + 16));
        Assert.Equal(0x248E44u, U32(data, sections + 40 + 20));
        return data;
    }

    private static uint U32(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexString(SHA256.HashData(data));
    }

    private static void AssertSpans(byte[] data, params (int Address, int Length, string Hash)[] spans)
    {
        foreach (var span in spans)
        {
            Assert.Equal(span.Hash, Hash(data.AsSpan(TextFileOffset + span.Address, span.Length)));
        }
    }

    private static void AssertInstructions(byte[] data, params (int Address, uint Word)[] instructions)
    {
        foreach (var (address, word) in instructions)
        {
            Assert.Equal(word, U32(data, TextFileOffset + address));
        }
    }
}