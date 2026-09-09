using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class SkaThug2ScalarCorpusTests(TestPaths paths, ITestOutputHelper output)
{
    private static readonly uint[] StandardAnimationFlags = [0x06911000u, 0x06911100u];
    private static readonly uint[] CustomAnimationFlags =
    [
        0x06810000u, 0x06834000u, 0x06835000u, 0x0683C000u, 0x0683D000u, 0x068B4000u, 0x068B5000u, 0x068BC000u
    ];

    private const string BuildName = "Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)";
    private const int TextAddress = 0x100000;
    private const int TextFileOffset = 0x1000;

    [Fact]
    public void Au5_NoncompactQuaternionUsesSignedScalarColumnInsteadOfUnsignedLiteral()
    {
        var build = RequireBuild();
        var file = Path.Combine(build, "DATAP", "cutscenes", "au_5.cut.ps2");
        var backend = ArchiveAssetBackend.TryOpenIncludingCut(file);
        Assert.NotNull(backend);
        using var archive = backend.FileSystem;
        var entry = Assert.Single(backend.Entries, static entry =>
            entry.Crc == 0x5E9F5D33 && entry.Name.EndsWith(".ska", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(30888, entry.Offset);
        Assert.Equal(1176, entry.Size);
        var source = new ArchiveAssetSource(backend, entry);
        var data = source.ReadBytes();
        Assert.Equal("C9BF394262DA6A9EADA7967C211FC9C0DC4F37E16F7D63680FC3AD0511A20A17", Hash(data));
        Assert.Equal(0x06911000u, ReadUInt32(data, 4));
        Assert.Equal(0u, ReadUInt32(data, 4) & (1u << 15)); // full-width direct components
        AssertHeaderArithmetic(data);

        // Q starts at 0x24 + 4*25 = 0x88. Bone 0 has no Q bytes; bone 1's
        // first packet is eight bytes. Its second packet is header 0x5120:
        // frame 288, variable-width, only Y narrow. X=-1316 and Z=736 are
        // signed literals, whereas F4 is the unsigned TABLE INDEX 244.
        Assert.Equal(0, ReadUInt16(data, 0x24));
        Assert.Equal(134, ReadUInt16(data, 0x26));
        Assert.Equal(new byte[] { 0x20, 0x51, 0xDC, 0xFA, 0xF4, 0xE0, 0x02 }, data[0x90..0x97]);
        Assert.Equal(288, ReadUInt16(data, 0x90) & 0x07FF);
        Assert.Equal(244, data[0x94]);

        var expectedTable = ReadPinnedTables(build);
        var table = SkaArchiveCompressionTableResolver.TryResolve(source);
        Assert.NotNull(table);
        Assert.Equal(expectedTable.Q48, table.Q48);
        Assert.Equal(expectedTable.T48, table.T48);
        Assert.Equal(-64, table.Q48[244].Scalar);
        Assert.Equal(369, table.Q48[244].X); // also not the whole-Q X column

        var animation = SkaFile.Parse(data, table);
        Assert.Equal(25, animation.BoneTracks.Length);
        Assert.Equal(25, animation.BoneTracks.Sum(static track => track.RotationKeys.Length));
        Assert.Equal(99, animation.BoneTracks.Sum(static track => track.TranslationKeys.Length));
        var key = Assert.Single(animation.BoneTracks[1].RotationKeys, static key => key.Time.Equals(288 / 60f));
        // Shared SKA IR conjugates source XYZ. Undo that sign here to pin the
        // actual runtime s16 scalar (-64), not the old incorrect +244 literal.
        Assert.Equal(-64f, -key.Rotation.Y * 16384f);
        Assert.Equal(1316 / 16384f, key.Rotation.X);
        Assert.Equal(64 / 16384f, key.Rotation.Y);
        Assert.Equal(-736 / 16384f, key.Rotation.Z);
        Assert.True(key.Rotation.W > 0);
    }

    [Fact]
    public void ClothAirflowPartial_PreludePreservesFullBoneIndicesAndIgnoresUnusedHighMaskBits()
    {
        var build = RequireBuild();
        var data = File.ReadAllBytes(Path.Combine(build, "DATAP", "anims", "cloth", "cloth_airflow_partial.ska.ps2"));
        Assert.Equal(1072, data.Length);
        Assert.Equal("DDA29A94EB0A2A3DC6CE4AB7A765B5A6D3B66CB73DA3162C5ED9CF56D190BFBD", Hash(data));
        Assert.Equal(0x068B4000u, ReadUInt32(data, 4));
        Assert.Equal(new byte[] { 50, 0, 0, 0, 0, 0, 0, 0x40, 0x1C, 0, 0xFC, 0xFF }, data[0xEC..0xF8]);
        AssertHeaderArithmetic(data);

        var animation = SkaFile.Parse(data, ReadPinnedTables(build));
        AssertDecodedTracks(data, animation, "cloth_airflow_partial.ska.ps2");
        Assert.Equal(50, animation.BoneTracks.Length);
        Assert.Equal(84, animation.BoneTracks.Sum(static track => track.RotationKeys.Length));
        Assert.Equal(30, animation.BoneTracks.Sum(static track => track.TranslationKeys.Length));
        Assert.Equal([30, 34, 35, 36], animation.BoneTracks
            .Where(static track => track.RotationKeys.Length != 0 || track.TranslationKeys.Length != 0)
            .Select(static track => track.BoneIndex));
    }

    [Fact]
    public void ShippedSlus20965_PinsScalarFlagAndFourthColumnLoadsIndependentlyOfCompactWidths()
    {
        var data = File.ReadAllBytes(Path.Combine(RequireBuild(), "SLUS_209.65"));
        Assert.Equal(4_518_260, data.Length);
        Assert.Equal("774E7928B87D3409C6E606E0D4E91A272E9CE56A7EDF7C60CB8FCBF41CEB5C76", Hash(data));
        Assert.Equal(0x464C457Fu, ReadUInt32(data, 0));
        Assert.Equal(1, data[4]); // ELF32
        Assert.Equal(1, data[5]); // little-endian
        Assert.Equal(8, ReadUInt16(data, 18)); // EM_MIPS
        var sectionTable = checked((int)ReadUInt32(data, 32));
        Assert.Equal(4_516_500, sectionTable);
        Assert.Equal(40, ReadUInt16(data, 46));
        Assert.Equal(44, ReadUInt16(data, 48));
        // Section 2 is the executable text: VA 0x100000 maps to file 0x1000.
        var textHeader = sectionTable + 2 * 40;
        Assert.Equal((uint)TextAddress, ReadUInt32(data, textHeader + 12));
        Assert.Equal((uint)TextFileOffset, ReadUInt32(data, textHeader + 16));
        Assert.Equal(3_067_956u, ReadUInt32(data, textHeader + 20));
        Assert.Equal("4B24369C35FDD263D570A34BB49184F3DC2CDB8CB8351ED2064FCD23B4CEA591",
            Hash(data.AsSpan(ToFileOffset(0x11E0B0), 0x238)));

        // Disassembled from the shipped ELF, not inferred from parse success.
        // Register t0 contains the animation flags at offset +4. Register t4 holds
        // standardkeyQ's base address, 0x468598. Register t3 points six bytes
        // beyond that base, at the fourth halfword. Bit 16 selects indexed scalar
        // components even when the independent compact-width bit 15 is clear.
        AssertInstructions(data,
            (0x11E0C0, 0x3C020047u), // lui v0,0x47
            (0x11E0C4, 0x244C8598u), // addiu t4,v0,-0x7A68
            (0x11E0CC, 0x258B0006u), // addiu t3,t4,6
            (0x11E0E4, 0x8F280004u), // lw t0,4(t9): animation flags
            (0x11E188, 0x3C020001u), // lui v0,1: 0x10000
            (0x11E204, 0x01021024u), // and v0,t0,v0
            (0x11E208, 0x10400037u), // beqz v0,0x11E2E8: literal-byte path
            (0x11E214, 0x31028000u), // andi v0,t0,0x8000: independent width flag
            (0x11E218, 0x90E20000u), // lbu v0,0(a3): unsigned scalar index
            (0x11E220, 0x000210C0u), // sll v0,v0,3: index*8
            (0x11E224, 0x004B1021u), // addu v0,v0,t3
            (0x11E22C, 0x94430000u), // lhu v1,0(v0): X scalar's 16-bit pattern
            (0x11E25C, 0xA6030002u), // sh v1,2(s0): preserve the signed-short bits
            (0x11E274, 0x000210C0u), // Y index*8
            (0x11E278, 0x004B1021u), // Y scalar-column address
            (0x11E280, 0x94430000u), // Y scalar
            (0x11E2B0, 0xA6030004u), // store Y halfword
            (0x11E2C8, 0x000210C0u), // Z index*8
            (0x11E2CC, 0x004B1021u), // Z scalar-column address
            (0x11E2D4, 0x94430000u)); // Z scalar

        // The second CUT family additionally uses flag bit 8: external u16
        // time before the header, masked to 15 bits, consuming four bytes.
        AssertInstructions(data,
            (0x11E0F0, 0x31020100u), // andi v0,t0,0x100
            (0x11E0F4, 0x10400014u), // beqz v0,0x11E148: ordinary header
            (0x11E12C, 0x31237FFFu), // andi v1,t1,0x7FFF
            (0x11E134, 0x24E70004u)); // addiu a3,a3,4

        // Independent partial-animation loader and evaluator ranges. The two
        // u16 size tables retain header numBones entries each. The optional
        // prelude follows them and stores originalBones plus ceil(N/32) mask
        // words BEFORE Q/T data; it is not a trailer or compact bone mapping.
        Assert.Equal("67CC8528CD75437952A0DD400D693811A2B86751836D04CDB79122A4908EC1A5",
            Hash(data.AsSpan(ToFileOffset(0x11C5D8), 0x1EC)));
        Assert.Equal("7A760AD5E5000E3653568FB79969F37B33D4DE8E401D0338CB3A95E16894D9BF",
            Hash(data.AsSpan(ToFileOffset(0x11F890), 0xD0)));
        Assert.Equal("5BDC37EF2BC6A247DC1AD01A22C41018FC9E96B84F30E89DDA9501F24F923E5D",
            Hash(data.AsSpan(ToFileOffset(0x120074), 0x2C)));
        AssertInstructions(data,
            (0x11C688, 0x3C030008u), // lui v1,8: partial flag bit 19
            (0x11C69C, 0xAE230020u), // retain mask prelude at animation object +0x20
            (0x11C6A4, 0x8C620000u), // originalBones from prelude's first word
            (0x11C6C0, 0x00021080u), // mask word count * 4
            (0x11C6FC, 0xAE220010u), // Q stream starts after optional mask
            (0x11C704, 0xAE230014u), // T stream follows Q allocation
            (0x11F930, 0x8E850020u), // load prelude
            (0x11F93C, 0x00021143u), // boneIndex >> 5
            (0x11F940, 0x02A42004u), // 1 << (boneIndex & 31), MIPS variable shift
            (0x11F94C, 0x8C430004u), // mask word at prelude +4
            (0x11F950, 0x00641824u), // mask bit for original bone index
            (0x11F958, 0x546001C6u), // mask-clear jumps to ordinary loop advance
            (0x120078, 0x95430000u), // T size for this original bone
            (0x12007C, 0x256B0002u), // next Q size entry
            (0x120080, 0x8E820008u), // header bone count, not mask popcount
            (0x120084, 0x02649821u), // Q cursor always advances
            (0x120088, 0x02C3B021u), // T cursor always advances
            (0x12008C, 0x254A0002u), // next T size entry
            (0x120090, 0x02A2102Au)); // loop against full header bone count
    }

    [CorpusFact]
    public void AllPhysicalThug2Ps2Cuts_DecodeBothNoncompactScalarFamilies()
    {
        var build = RequireBuild();
        var dataDirectory = Path.Combine(build, "DATAP");
        var files = Directory.GetFiles(dataDirectory, "*.cut.ps2", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).ToArray();
        // 41 top-level CUTs plus two physical PRE-extracted copies. Retain the
        // copies in the physical population rather than silently deduplicating.
        Assert.Equal(43, files.Length);
        Assert.Equal(41, Directory.GetFiles(Path.Combine(dataDirectory, "cutscenes"), "*.cut.ps2").Length);
        Assert.Contains(Path.Combine(dataDirectory, "pre", "bo_scripts", "cutscenes", "BO_SmallEvent_Scaffold.cut.ps2"),
            files);
        Assert.Contains(Path.Combine(dataDirectory, "pre", "bo_scripts", "cutscenes", "BO_SmallEvent_Ship.cut.ps2"),
            files);

        var expectedTable = ReadPinnedTables(build);
        var families = new Dictionary<uint, int>();
        long bytes = 0, bones = 0, rotations = 0, translations = 0;
        var nonemptyCuts = 0;
        foreach (var file in files)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var backend = ArchiveAssetBackend.TryOpenIncludingCut(file);
            Assert.NotNull(backend);
            using var archive = backend.FileSystem;
            var entries = backend.Entries.Where(static entry =>
                entry.Name.EndsWith(".ska", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (entries.Length != 0)
            {
                nonemptyCuts++;
            }

            SkaCompressTable? firstTable = null;
            foreach (var entry in entries)
            {
                var source = new ArchiveAssetSource(backend, entry);
                var table = SkaArchiveCompressionTableResolver.TryResolve(source);
                Assert.NotNull(table);
                if (firstTable == null)
                {
                    firstTable = table;
                    Assert.Equal(expectedTable.Q48, table.Q48);
                    Assert.Equal(expectedTable.T48, table.T48);
                }

                Assert.Same(firstTable, table);
                var data = source.ReadBytes();
                var flags = ReadUInt32(data, 4);
                Assert.Contains(flags, StandardAnimationFlags);
                AssertHeaderArithmetic(data);
                var animation = SkaFile.Parse(data, table);
                AssertDecodedTracks(data, animation, $"{file}::{entry.Name}");
                families[flags] = families.GetValueOrDefault(flags) + 1;
                bytes += data.Length;
                bones += animation.BoneTracks.Length;
                rotations += animation.BoneTracks.Sum(static track => track.RotationKeys.Length);
                translations += animation.BoneTracks.Sum(static track => track.TranslationKeys.Length);
            }
        }

        output.WriteLine($"THUG2 PS2 CUTs: {families.Values.Sum()} clips, {bytes} bytes, {bones} tracks, "
                         + $"{rotations} Q keys, {translations} T keys");
        Assert.Equal(35, nonemptyCuts);
        Assert.Equal(1903, families.Values.Sum());
        Assert.Equal(2, families.Count);
        Assert.Equal(1100, families[0x06911000]);
        Assert.Equal(803, families[0x06911100]);
        Assert.Equal(10_015_444, bytes);
        Assert.Equal(75_783, bones);
        Assert.Equal(830_581, rotations);
        Assert.Equal(338_506, translations);
    }

    [CorpusFact]
    public void AllLooseThug2Ps2CompressedAnimations_DecodeObservedScalarCompactAndPartialFamilies()
    {
        var build = RequireBuild();
        var files = Directory.GetFiles(Path.Combine(build, "DATAP"), "*.ska.ps2", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(5139, files.Length);
        var table = ReadPinnedTables(build);
        var families = new Dictionary<uint, int>();
        long bytes = 0, bones = 0, rotations = 0, translations = 0;
        var partial = 0;
        var otherEnvelopes = 0;
        foreach (var file in files)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var data = File.ReadAllBytes(file);
            var flags = ReadUInt32(data, 4);
            Assert.Equal(1u, ReadUInt32(data, 0));
            if ((flags & (1u << 23)) == 0)
            {
                otherEnvelopes++;
                continue;
            }

            if ((flags & (1u << 19)) != 0)
            {
                partial++;
            }

            Assert.Contains(flags, CustomAnimationFlags);
            AssertHeaderArithmetic(data);
            var animation = SkaFile.Parse(data, table);
            AssertDecodedTracks(data, animation, file);
            families[flags] = families.GetValueOrDefault(flags) + 1;
            bytes += data.Length;
            bones += animation.BoneTracks.Length;
            rotations += animation.BoneTracks.Sum(static track => track.RotationKeys.Length);
            translations += animation.BoneTracks.Sum(static track => track.TranslationKeys.Length);
        }

        output.WriteLine($"THUG2 PS2 compressed loose: {families.Values.Sum()} clips, {bytes} bytes, {bones} tracks, "
                         + $"{rotations} Q keys, {translations} T keys; {partial} partial, {otherEnvelopes} other envelopes");
        Assert.Equal(5056, families.Values.Sum());
        Assert.Equal(8, families.Count);
        Assert.Equal(45, families[0x06810000]);
        Assert.Equal(2905, families[0x06834000]);
        Assert.Equal(17, families[0x06835000]);
        Assert.Equal(1988, families[0x0683C000]);
        Assert.Equal(14, families[0x0683D000]);
        Assert.Equal(81, families[0x068B4000]);
        Assert.Equal(3, families[0x068B5000]);
        Assert.Equal(3, families[0x068BC000]);
        Assert.Equal(15_185_344, bytes);
        Assert.Equal(240_001, bones);
        Assert.Equal(1_920_808, rotations);
        Assert.Equal(171_523, translations);
        Assert.Equal(87, partial);
        Assert.Equal(83, otherEnvelopes);
    }

    private string RequireBuild()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var build = Path.Combine(paths.SampleBuildsDir!, BuildName);
        Assert.True(Directory.Exists(build));
        return build;
    }

    private static SkaCompressTable ReadPinnedTables(string build)
    {
        var directory = Path.Combine(build, "DATAP", "pre", "bits", "anims");
        var q = File.ReadAllBytes(Path.Combine(directory, "standardkeyQ.bin"));
        var t = File.ReadAllBytes(Path.Combine(directory, "standardkeyT.bin"));
        Assert.Equal(2048, q.Length);
        Assert.Equal(2048, t.Length);
        Assert.Equal("BE0B00F307282676E36632E60BFB95F20E7BA1CACCCE6FBF1D2C0F2E3B8D75A7", Hash(q));
        Assert.Equal("A820E3C793550960986DD10AB6C20BA7E806F13FC427A91765009446326B8FE2", Hash(t));
        Assert.Equal(new byte[] { 0x71, 0x01, 0, 0, 0, 0, 0xC0, 0xFF }, q[(244 * 8)..(245 * 8)]);
        var table = SkaCompressTable.TryLoad(q, t);
        Assert.NotNull(table);
        return table;
    }

    private static void AssertHeaderArithmetic(byte[] data)
    {
        Assert.Equal(1u, ReadUInt32(data, 0));
        Assert.Equal(0u, ReadUInt32(data, 24));
        var bones = checked((int)ReadUInt32(data, 12));
        Assert.InRange(bones, 1, 55);
        var tableEnd = 36 + 4 * bones;
        Assert.InRange(tableEnd, 36, data.Length);
        long qSum = 0, tSum = 0;
        for (var bone = 0; bone < bones; bone++)
        {
            qSum += ReadUInt16(data, 36 + 2 * bone);
            tSum += ReadUInt16(data, 36 + 2 * bones + 2 * bone);
        }

        Assert.Equal(ReadUInt32(data, 28), qSum);
        Assert.Equal(ReadUInt32(data, 32), tSum);
        if ((ReadUInt32(data, 4) & (1u << 19)) != 0)
        {
            // All 87 retained partial files carry full 50-bone indexing.
            Assert.Equal(50, bones);
            Assert.Equal(50u, ReadUInt32(data, tableEnd));
            // Bits 50..63 are set in every shipped mask. They are padding,
            // not additional bones, and cannot make this input invalid.
            Assert.Equal(0xFFFC0000u, ReadUInt32(data, tableEnd + 8) & 0xFFFC0000u);
            for (var bone = 0; bone < bones; bone++)
            {
                var mask = ReadUInt32(data, tableEnd + 4 + 4 * (bone / 32));
                if ((mask & (1u << (bone % 32))) != 0)
                {
                    continue;
                }

                Assert.Equal(0, ReadUInt16(data, 36 + 2 * bone));
                Assert.Equal(0, ReadUInt16(data, 36 + 2 * bones + 2 * bone));
            }

            tableEnd += 12;
        }

        var end = checked((int)(tableEnd + qSum + tSum));
        Assert.InRange(data.Length - end, 0, 3);
        Assert.All(data[end..], static value => Assert.Equal(0, value));
    }

    private static void AssertDecodedTracks(byte[] data, SkaAnimation animation, string context)
    {
        Assert.Equal(1u, animation.Version);
        Assert.Equal(ReadUInt32(data, 4), animation.Flags);
        Assert.Equal(ReadUInt32(data, 12), (uint)animation.BoneTracks.Length);
        Assert.Equal(Enumerable.Range(0, animation.BoneTracks.Length),
            animation.BoneTracks.Select(static track => track.BoneIndex));
        Assert.Equal(ReadUInt32(data, 16), (uint)animation.BoneTracks.Sum(static track => track.RotationKeys.Length));
        Assert.Equal(ReadUInt32(data, 20),
            (uint)animation.BoneTracks.Sum(static track => track.TranslationKeys.Length));
        Assert.Empty(animation.CustomKeys);
        Assert.True(float.IsFinite(animation.Duration) && animation.Duration >= 0);
        foreach (var track in animation.BoneTracks)
        {
            if ((animation.Flags & (1u << 19)) != 0)
            {
                var maskOffset = 36 + 4 * animation.BoneTracks.Length + 4 + 4 * (track.BoneIndex / 32);
                if ((ReadUInt32(data, maskOffset) & (1u << (track.BoneIndex % 32))) == 0)
                {
                    Assert.Empty(track.RotationKeys);
                    Assert.Empty(track.TranslationKeys);
                }
            }

            var lastTime = 0f;
            foreach (var key in track.RotationKeys)
            {
                Assert.True(
                    float.IsFinite(key.Time) && key.Time >= lastTime && key.Time <= animation.Duration + 0.0001f,
                    $"{context}, bone {track.BoneIndex}: invalid Q timestamp {key.Time}");
                Assert.True(float.IsFinite(key.Rotation.X) && float.IsFinite(key.Rotation.Y)
                                                           && float.IsFinite(key.Rotation.Z) &&
                                                           float.IsFinite(key.Rotation.W));
                lastTime = key.Time;
            }

            lastTime = 0f;
            foreach (var key in track.TranslationKeys)
            {
                Assert.True(
                    float.IsFinite(key.Time) && key.Time >= lastTime && key.Time <= animation.Duration + 0.0001f,
                    $"{context}, bone {track.BoneIndex}: invalid T timestamp {key.Time}");
                Assert.True(float.IsFinite(key.Translation.X) && float.IsFinite(key.Translation.Y)
                                                              && float.IsFinite(key.Translation.Z));
                lastTime = key.Time;
            }
        }
    }

    private static uint ReadUInt32(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
    }

    private static ushort ReadUInt16(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexString(SHA256.HashData(data));
    }

    private static int ToFileOffset(int address)
    {
        return TextFileOffset + address - TextAddress;
    }

    private static void AssertInstructions(byte[] data, params (int Address, uint Instruction)[] instructions)
    {
        foreach (var (address, expected) in instructions)
        {
            Assert.Equal(expected, ReadUInt32(data, ToFileOffset(address)));
        }
    }
}