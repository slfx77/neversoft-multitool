using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

/// <summary>
///     Independent shipped-ELF evidence for CIF2 object/animation membership and
///     camera-controlled segment timing. These pins do not imply that arbitrary
///     equal-bone-count clips belong to an object, or that concatenating SKA
///     header durations reproduces a cutscene. Addresses are relative MIPS VAs.
/// </summary>
public sealed class SkaRemixCutsceneRuntimeOwnershipTests(TestPaths paths)
{
    private const string BuildName = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private const int TextFileOffset = 0x80;

    [Fact]
    public void ShippedRuntime_Cif2UsesExactObjectKeyThenTenTimesTheSegmentCounter()
    {
        var data = ReadBoot();
        AssertRange(data, 0x911B4, 0x90,
            "836EDA546232319F563EB58FB62F6687630FCD6A863E5219D892671CC4C0C375");
        AssertRange(data, 0x91748, 0xA0,
            "EC982685F815E0435ABEA931EB7BB3F13D7395B21589B22ECAC08AFD75BFFDD4");
        AssertRange(data, 0x8ECEC, 0x4C,
            "6F966D4959B71B388A2E474877E656CAC24726F41C2D4AA9E11BC9A9A0B392A8");
        AssertRange(data, 0x91E9C, 0x18,
            "8065778C336DC898DFD569E6B86E12D4D314BB6BFCDB52CAFB1F219F0BF7C39C");
        AssertRange(data, 0x8E9B4, 0x88,
            "3E05CE4839253F452D66F46EAD0EF388468302569C10DCDDF0B2DE495CB1DB4B");
        AssertRange(data, 0x90F84, 0x100,
            "B7F5FBF9410BED2EB43E6CEF94982A918EF91A0B9B1EBB4D381EBF647F82B9CE");

        // GetInteger(Version=40E32C3C) -> stack+20. Only Version>=2 follows
        // this ObjectName-based path; old CIFs read an explicit AnimName instead.
        AssertInstructions(data,
            (0x910F8, 0x3C0540E3u), (0x91100, 0x27A60020u),
            (0x9110C, 0x0C03F31Bu), (0x91110, 0x24A52C3Cu),
            (0x911B4, 0x8FA40020u), (0x911BC, 0x28840002u),
            (0x911C0, 0x1480003Du),
            // GetChecksum(ObjectName=2BFC2486) -> stack+28.
            (0x911E8, 0x3C052BFCu), (0x911EC, 0x27A60028u),
            (0x911F8, 0x0C03F417u), (0x911FC, 0x24A52486u),
            // Same checksum becomes both the model and initial animation key.
            (0x91228, 0x8FA50028u), (0x91230, 0xAFA50030u),
            (0x91238, 0xAFA50038u),
            // Object record +0=name, +4=skeleton, +8=segment, +10=animInfo.
            (0x91754, 0xAE650000u), (0x91760, 0xAE640004u),
            (0x91780, 0x8FA50038u), (0x91784, 0x0C023B3Bu),
            (0x91798, 0xAE700010u),
            // SKA registration preserves the original CUT TOC key at +8.
            (0x91E9C, 0x8E650008u), (0x91EA8, 0x0C023A6Du),
            (0x8EA14, 0xAE500000u),
            // Catalog scans 12-byte records with exact uint equality; no rig
            // compatibility, bone-count test, filename or fallback lookup.
            (0x8ED00, 0x8C882068u), (0x8ED04, 0x11050007u),
            (0x8ED18, 0x2484000Cu), (0x8ED2C, 0x00001025u));

        // All object counters begin at zero: the allocation of the entire
        // 0x34F0-byte CCutsceneData is cleared before its constructor is invoked.
        // create_objects does NOT reset +8 itself. This is proof of fresh-load
        // initialization, not proof that an arbitrary cinematic seek rewinds it.
        AssertRange(data, 0xCCBC0, 0x24,
            "2CD8D0DADD9D0CF55C29EFB5701939709CE3A1EE612BEDC1E19A888D334BFE38");
        AssertRange(data, 0x58E4, 0x5C,
            "6BBA635443696F69DA6C57A6F7205F2CC9D3A010F44D058788C5933F7EA0EA1C");
        AssertRange(data, 0x228FC8, 0x34,
            "D5327B6B4A36946767E8651EA47BED773B4E478F8F09FBED8A312CAD49895F19");
        AssertInstructions(data,
            (0xCCBC4, 0x0C001639u), (0xCCBC8, 0x340434F0u),
            (0xCCBD8, 0x0C0236D8u),
            (0x58E8, 0xAFA40010u), (0x5918, 0x8FA40010u),
            (0x591C, 0x00803025u), (0x5924, 0x0C08A3F2u),
            (0x5928, 0x00002825u), (0x228FE0, 0xA1050000u));

        // On every camera boundary, n increments even if the old animation is
        // absent. The key is unchecked 32-bit ObjectName + 10*n. A missing new
        // key writes NULL and skips setup, but does not stop later increments.
        AssertInstructions(data,
            (0x90F98, 0x8E45006Cu), (0x90FA0, 0x24A50001u),
            (0x90FA8, 0xAE45006Cu), (0x90FE8, 0x8E44006Cu),
            (0x90FEC, 0x8E450064u), (0x90FF0, 0x000430C0u),
            (0x90FF4, 0x00863021u), (0x90FF8, 0x00862021u),
            (0x90FFC, 0x00A42821u), (0x91000, 0x0C023B3Bu),
            (0x91008, 0x10400019u), (0x9100C, 0xAE420074u),
            (0x91078, 0x0224202Au), (0x9107C, 0x1480FFC6u),
            (0x91080, 0x26520020u),
            // Object evaluator does not fall back to a different clip.
            (0x8E880, 0x8E440074u), (0x8E884, 0x10800039u));
    }

    [Fact]
    public void ShippedRuntime_CameraTocOrdinalsControlGlobalTimeWindows()
    {
        var data = ReadBoot();
        AssertRange(data, 0x91F74, 0x94,
            "290D04953F21D03C7F21CAB400B0A39E17C3F247F5DAFE412B73CE2CD0A3044D");
        AssertRange(data, 0x8F4D4, 0x6C,
            "9A0B06D89A1F34026568FEEACFF8BD6005D8AD3005C4F2F27B925188D86ED5B7");
        AssertRange(data, 0x90E14, 0x64,
            "FDF23EE96E657BBF3DC8DD1E4895ACF0DCD96160D4C244B27D43B7B421D0D5F6");
        AssertRange(data, 0x9108C, 0x10,
            "72054BD04115A8AB837DA69EF9907005A42EEFE9FB7BB000C6AECD437D1BDB2E");
        AssertRange(data, 0x8E910, 0x4C,
            "73F117E782F5A0981CC3ED04968A906D3512172A289B3B10E6CC1CBB67B31FDE");
        AssertRange(data, 0x927B0, 0x18,
            "E26F83684C1280091DD3E76614A68D28DF68FAC87FAD54F6A41BA647FF80259E");
        AssertRange(data, 0x8DECC, 0x24,
            "38A470734F9BE29F82B6946A6B0DEF028E0A00B27A2D7ACB97B93BE676B59C73");

        // CAM type 05CA1497 supplies its ORIGINAL numeric TOC key to the same
        // name helper later called with the incremented camera counter. The
        // loader counts entries, rather than reading a per-object segment count.
        AssertInstructions(data,
            (0x91E84, 0x3C0505CAu), (0x91E88, 0x24A51497u),
            (0x91E8C, 0x10850039u), (0x91F74, 0x8E660008u),
            (0x91F7C, 0x0C023D35u),
            (0x91F9C, 0x8E440008u), (0x91FA4, 0x24840001u),
            (0x91FAC, 0xAE440008u),
            // First encountered CAM installs current asset at this+1C.
            (0x91FE4, 0x8E44001Cu), (0x91FE8, 0x14800007u),
            (0x91FF4, 0x0C015729u), (0x91FFC, 0xAE42001Cu),
            // Fresh constructor starts OBA and CAM counters at zero.
            (0x8DB7C, 0xAE003478u), (0x8DB80, 0xAE003474u),
            (0x90E48, 0x8E113474u), (0x90E54, 0x8E040008u),
            (0x90E64, 0x26260001u), (0x90E6C, 0xAE063474u),
            (0x90E74, 0x0C023D35u));
        Assert.Equal("%s%d\n\0"u8.ToArray(), data.AsSpan(TextFileOffset + 0x24E368, 6).ToArray());
        Assert.Equal("_CAM\0"u8.ToArray(), data.AsSpan(TextFileOffset + 0x24E404, 5).ToArray());

        // Runtime boundary is globalTime >= currentCAM.duration + 1/30 + .001.
        // Neither global time nor the object's decoded timestamps are rebased
        // on transition. Between boundaries correction = (1/30)*time/(end+1/30).
        AssertInstructions(data,
            (0x90DFC, 0x3C043D08u), (0x90E00, 0x34848889u),
            (0x90E14, 0x8E04001Cu), (0x90E18, 0x3C053A83u),
            (0x90E1C, 0xC48C0000u), (0x90E20, 0x34A5126Fu),
            (0x90E24, 0x460D6380u), (0x90E2C, 0x460F7380u),
            (0x90E30, 0xC60C348Cu), (0x90E34, 0x460E603Cu),
            (0x90E4C, 0xE60D3494u), (0x90E50, 0xE60C3490u),
            (0x9108C, 0x460D7380u), (0x91090, 0x460E6303u),
            (0x91094, 0x460C6B02u), (0x91098, 0xE60C3494u),
            // Evaluator receives globalTime-correction, not time-segmentStart.
            (0x8E910, 0xC68C348Cu), (0x8E938, 0xC68D3494u),
            (0x8E940, 0x460D6301u), (0x8E954, 0x0C005DCEu));

        // A new QuickAnim is allocated per present segment, and cache use is
        // suppressed for 1/12 second after a boundary. A segment's source keys
        // are therefore independently sampleable at their authored global time;
        // this does not prove that clipping/rebasing mimics cinematic transitions.
        AssertInstructions(data,
            (0x91014, 0x0C08F79Du), (0x91028, 0x0C01570Au),
            (0x8E914, 0xC68D3490u), (0x8E91C, 0x460D6341u),
            (0x8E920, 0xC48E2F00u), (0x8E924, 0x460E683Cu),
            (0x8E934, 0x34110000u), (0x8E958, 0x02204825u));
        Assert.Equal(0x3DAAAAABu, ReadUInt32(data, TextFileOffset + 0x262F00));

        // CamAnimDuration=F1948C44 supplies the COMPLETE cutscene endpoint.
        // IsComplete returns globalTime >= endpoint, not sum(segment durations).
        AssertInstructions(data,
            (0x927B0, 0x3C05F195u), (0x927B8, 0x2646347Cu),
            (0x927C0, 0x0C03F34Fu), (0x927C4, 0x24A58C44u),
            (0x8DECC, 0xC48C348Cu), (0x8DED0, 0xC48D347Cu),
            (0x8DED8, 0x460D603Cu), (0x8DEE0, 0x45020001u),
            (0x8DEE4, 0x34040001u));
    }

    [Theory]
    [InlineData("at_peachsceneprt1", 0xB2B6F5AFu, 11, 106, 238, 213,
        "A66040FBB89F1C27E41B347D758E093D0A857AB94A8085756109E6210CD19BD9",
        "BDE75FC17CF8F8A459DB9B75EA9A2F02DD1F6F69E053933FC1285E42C26EE822")]
    [InlineData("au_5", 0x5E9F5D29u, 24, 258, 650, 324,
        "DE823E3B2728E720D822AB98395365ECF686E92DF24175D7F16E3EE9B27BAA60",
        "BC49DCF610DFBAAE0745552624786EA792DEEC6F488557CC0034E2F58F31EC40")]
    public void PhysicalCameraAndHeadSegments_PinNonzeroGlobalStartAndEndpoint(
        string cutName, uint objectKey, int cameraCount, int firstEndFrame,
        int secondEndFrame, int objectFieldOffset, string cifHash, string secondSkaHash)
    {
        var path = BuildPath("PSP_GAME", "USRDIR", "datap", "cutscenes", cutName + ".cut.psp");
        Assert.SkipWhen(!File.Exists(path), "Remix CUT fixture is not available");
        var data = File.ReadAllBytes(path);
        Assert.Equal(1u, ReadUInt32(data, 0));
        var count = checked((int)ReadUInt32(data, 4));
        Assert.InRange(count, 1, (data.Length - 8) / 16);
        var entries = Enumerable.Range(0, count).Select(i => new CutEntry(
            checked((int)ReadUInt32(data, 8 + 16 * i)),
            checked((int)ReadUInt32(data, 12 + 16 * i)),
            ReadUInt32(data, 16 + 16 * i), ReadUInt32(data, 20 + 16 * i))).ToArray();
        var cameras = entries.Where(e => e.Type == 0x05CA1497).OrderBy(e => e.Key).ToArray();
        Assert.Equal(Enumerable.Range(0, cameraCount).Select(i => (uint)i), cameras.Select(e => e.Key));
        var cif = Member(data, Assert.Single(entries, e => e.Type == 0x508AE2F2));
        Assert.Equal(cifHash, Convert.ToHexString(SHA256.HashData(cif)));
        // Serialized named-checksum ObjectName in the head's own CIF2 object.
        Assert.Equal(13, cif[objectFieldOffset]);
        Assert.Equal(0x2BFC2486u, ReadUInt32(cif, objectFieldOffset + 1));
        Assert.Equal(objectKey, ReadUInt32(cif, objectFieldOffset + 5));

        var camera0 = Member(data, cameras[0]);
        var camera1 = Member(data, cameras[1]);
        AssertCamera(camera0, 0, firstEndFrame);
        AssertCamera(camera1, firstEndFrame + 2, secondEndFrame);
        var second = Member(data, Assert.Single(entries,
            e => e.Type == 0xEAB51346 && e.Key == unchecked(objectKey + 10)));
        Assert.Equal(secondSkaHash, Convert.ToHexString(SHA256.HashData(second)));
        Assert.Equal(1u, ReadUInt32(second, 0));
        Assert.Equal(0x06919000u, ReadUInt32(second, 4));
        Assert.Equal(25u, ReadUInt32(second, 12));
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(second.AsSpan(36))); // empty bone 0 Q
        Assert.True(BinaryPrimitives.ReadUInt16LittleEndian(second.AsSpan(38)) > 0); // bone 1 Q
        // 36-byte header + two arrays of 25 u16 sizes. The first raw Q key
        // directly records the SAME nonzero starting frame as the camera.
        var firstQHeader = BinaryPrimitives.ReadUInt16LittleEndian(second.AsSpan(0x88));
        Assert.Equal(0, firstQHeader & 0x4000);
        Assert.Equal(firstEndFrame + 2, firstQHeader & 0x3FFF);
        Assert.Equal(ReadSingle(camera1, 8), ReadSingle(second, 8));
        Assert.InRange(Math.Abs(ReadSingle(second, 8) - secondEndFrame / 60f), 0, 0.000001f);
        Assert.True(ReadSingle(second, 8) > (secondEndFrame - firstEndFrame - 2) / 60f);
    }

    private static void AssertCamera(byte[] data, int firstFrame, int lastFrame)
    {
        Assert.Equal(1u, ReadUInt32(data, 0));
        Assert.Equal(0x1E111000u, ReadUInt32(data, 4));
        Assert.Equal(1u, ReadUInt32(data, 12));
        Assert.Equal(2u, ReadUInt32(data, 16));
        Assert.Equal(2u, ReadUInt32(data, 20));
        Assert.Equal(2, data[28]); // separate byte Q/T counts, then four-byte alignment
        Assert.Equal(2, data[29]);
        Assert.Equal(firstFrame, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(32)) & 0x7FFF);
        Assert.Equal(lastFrame, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(48)) & 0x7FFF);
        Assert.Equal(firstFrame, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(64)));
        Assert.Equal(lastFrame, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(80)));
        Assert.InRange(Math.Abs(ReadSingle(data, 8) - lastFrame / 60f), 0, 0.000001f);
    }

    private byte[] ReadBoot()
    {
        var path = BuildPath("PSP_GAME", "SYSDIR", "BOOT.BIN");
        Assert.SkipWhen(!File.Exists(path), "Remix BOOT.BIN is not available");
        var data = File.ReadAllBytes(path);
        Assert.Equal(3_224_425, data.Length);
        Assert.Equal("4E364336019F3B561468935B0B5A2E58E30C5EABF6D912A680B67D730AB8FCB1",
            Convert.ToHexString(SHA256.HashData(data)));
        Assert.Equal(0x464C457Fu, ReadUInt32(data, 0));
        Assert.Equal(1, data[4]); // ELF32
        Assert.Equal(1, data[5]); // little endian
        Assert.Equal(8, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(18))); // MIPS
        var sections = checked((int)ReadUInt32(data, 32));
        Assert.Equal(0u, ReadUInt32(data, sections + 40 + 12)); // .text VA
        Assert.Equal((uint)TextFileOffset, ReadUInt32(data, sections + 40 + 16));
        Assert.Equal(0x248E44u, ReadUInt32(data, sections + 40 + 20));
        return data;
    }

    private string BuildPath(params string[] components)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        return Path.Combine([paths.SampleBuildsDir!, BuildName, .. components]);
    }

    private static byte[] Member(byte[] data, CutEntry entry)
    {
        Assert.InRange(entry.Offset, 0, data.Length);
        Assert.InRange(entry.Size, 1, data.Length - entry.Offset);
        return data.AsSpan(entry.Offset, entry.Size).ToArray();
    }

    private static uint ReadUInt32(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
    }

    private static float ReadSingle(byte[] data, int offset)
    {
        return BitConverter.Int32BitsToSingle(unchecked((int)ReadUInt32(data, offset)));
    }

    private static void AssertRange(byte[] data, int address, int length, string hash)
    {
        Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(data.AsSpan(TextFileOffset + address, length))));
    }

    private static void AssertInstructions(byte[] data, params (int Address, uint Instruction)[] instructions)
    {
        foreach (var (address, expected) in instructions)
        {
            Assert.Equal(expected, ReadUInt32(data, TextFileOffset + address));
        }
    }

    private readonly record struct CutEntry(int Offset, int Size, uint Key, uint Type);
}