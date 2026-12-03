using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspGeLightingRuntimeTests(TestPaths paths)
{
    [Theory]
    [InlineData("2006-10-15, PSP - Final", 0x340, 0x34B870)]
    [InlineData("2007-2-17, PSP - Rev1", 0, 0x34B568)]
    public void Project8SkinnerPass_EmitsAutomaticMipSelectionWithNegativeHalfLevelBias(
        string revision, int shift, int labelAddress)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var path = Path.Combine(paths.SampleBuildsDir!, $"Tony Hawk's Project 8 ({revision})",
            "PSP_GAME", "SYSDIR", "BOOT.BIN");
        Assert.SkipWhen(!File.Exists(path), "Project 8 BOOT.BIN unavailable");
        var boot = File.ReadAllBytes(path);
        const int textOffset = 0x74;
        Assert.Equal((uint)textOffset, FileWord(boot, 0x38)); // First PT_LOAD file offset

        uint TextWord(int address) => FileWord(boot, textOffset + shift + address);
        uint JumpAndLink(int address) => 0x0C000000u | ((uint)(address + shift) >> 2);

        // The profiler's Skinner label encloses the two callers, using pass arguments 0 and 1.
        Assert.True(boot.AsSpan(textOffset + labelAddress, 8).SequenceEqual("Skinner\0"u8));
        Assert.Equal(0x3C040035u, TextWord(0x9B20C));
        Assert.Equal(0x26100000u | (uint)(labelAddress & 0xFFFF), TextWord(0x9B214));
        Assert.Equal(JumpAndLink(0xAFF08), TextWord(0x9B2C8));
        Assert.Equal(0x00002025u, TextWord(0x9B2CC));
        Assert.Equal(JumpAndLink(0xAFF08), TextWord(0x9B410));
        Assert.Equal(0x34040001u, TextWord(0x9B414));

        var loadMipLevel = TextWord(0xAFFB4);
        Assert.Equal(0x3C05C8F8u, loadMipLevel); // lui a1,C8F8
        Assert.Equal(0xAC850000u, TextWord(0xAFFC0)); // sw a1,0(a0)
        Assert.Equal(JumpAndLink(0xAD9F8), TextWord(0xB0468)); // Submit the model lists after setup.
        var geWord = loadMipLevel << 16;
        Assert.Equal(0xC8u, geWord >> 24);
        Assert.Equal(0u, geWord & 3u);
        Assert.Equal(-0.5f, unchecked((sbyte)(geWord >> 16)) / 16f);
    }

    [Fact]
    public void RemixModelPass_EstablishesRuntimeLightingOutsideTheSerializedModelList()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var path = Path.Combine(paths.SampleBuildsDir!,
            "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)",
            "PSP_GAME", "SYSDIR", "BOOT.BIN");
        Assert.SkipWhen(!File.Exists(path), "Remix BOOT.BIN unavailable");
        var boot = File.ReadAllBytes(path);
        // Same physical executable as PspGeTextureRuntimeTests. This pin proves
        // only Remix's model-pass setup, neither P8 executable inherits it.
        Assert.Equal("4E364336019F3B561468935B0B5A2E58E30C5EABF6D912A680B67D730AB8FCB1", Hash(boot));
        Assert.Equal("3C660631706BBD8D0A649E2D916E6407835EFC38066D29CEA14CC5C679A8F65E",
            Hash(boot.AsSpan(0x80 + 0x78850, 0x35C)));
        Assert.Equal("883522CD44C96DB1824B3CF4E7B6D6CEA58449D9EB6FB19FABE0474BBB993F07",
            Hash(boot.AsSpan(0x80 + 0x78850, 0x5B4)));
        Assert.Equal("05189B5348CB3A0E418D059DFB7BEE316B3BD52CBD2BC25568977EF4E87E2207",
            Hash(boot.AsSpan(0x80 + 0x78BB0, 0x180)));
        AssertPrxLightStateRelocations(boot);

        // Actual MIPS LUI/ADDIU/SW instructions, not a search for GE constants.
        // Signed ADDIU FFFF makes LUI5600 emit55FFFFFF (ambient), and LUI5700
        // emit56FFFFFF (diffuse). 53=3 selects vertex ambient+diffuse, while
        // 5E=1 retains specular as a separate post-texture color component.
        AssertEmission(boot, 0x78980, 0x3C055600, 0x78988, 0x24A5FFFF, 0x78990);
        AssertEmission(boot, 0x78998, 0x3C055700, 0x789A0, 0x24A5FFFF, 0x789A8);
        AssertEmission(boot, 0x789B0, 0x3C055800, 0x789B8, 0x24A500FF, 0x789C0); // material alpha FF
        AssertEmission(boot, 0x789C8, 0x3C055400, null, null, 0x789D4); // emissive zero
        AssertEmission(boot, 0x789DC, 0x3C055300, 0x789E4, 0x24A50003, 0x789EC); // vertex ambient+diffuse
        AssertEmission(boot, 0x789F4, 0x3C055E00, 0x789FC, 0x24A50001, 0x78A04); // separate specular

        // Per-light ambient RGB zero for all four lights, global ambient alpha
        // FF. Lights0/1/2 are enabled, light3 is explicitly disabled.
        AssertEmission(boot, 0x78A0C, 0x3C058F00, null, null, 0x78A18);
        AssertEmission(boot, 0x78A20, 0x3C059200, null, null, 0x78A2C);
        AssertEmission(boot, 0x78A34, 0x3C059500, null, null, 0x78A40);
        AssertEmission(boot, 0x78A48, 0x3C059800, null, null, 0x78A54);
        AssertEmission(boot, 0x78A5C, 0x3C055D00, 0x78A64, 0x24A500FF, 0x78A6C);
        AssertEmission(boot, 0x78A74, 0x3C051800, 0x78A7C, 0x24A50001, 0x78A84);
        AssertEmission(boot, 0x78A8C, 0x3C051900, 0x78A94, 0x24A50001, 0x78A9C);
        AssertEmission(boot, 0x78AA4, 0x3C051A00, 0x78AAC, 0x24A50001, 0x78AB4);
        AssertEmission(boot, 0x78ABC, 0x3C051B00, null, null, 0x78AC8);

        // f20=128.0. BOOT is a relocatable PRX (ELF type FFA0), not a fixed-VA
        // image: .rel.text at file 290338/290340/290388 relocates 7887C/78898/
        // 78AD8 with r_info 00010005/00010006/00010006 (segment 0 HI16/LO16
        // relative to segment 1). The encoded 61CB8 is therefore a segment-1
        // offset, not a runtime VA. Segment 1 has vaddr 2742D8, filesz 1A14,
        // memsz 716C8, this offset lies in its non-file-backed BSS. Neither a
        // resolved runtime address, state owner nor live values are proved.
        // Runtime ambient RGB floats are scaled/truncated/packed into GE5C,
        // source RGBA4444 is therefore not an already-lit primary color.
        (int Address, uint Instruction)[] runtimeAmbient =
        [
            (0x7885C, 0x3C054300), // lui a1,4300
            (0x78868, 0x4485A000), // mtc1 a1,f20
            (0x7887C, 0x3C130006), // lui s3,0006
            (0x78898, 0x26741CB8), // addiu s4,s3,1CB8
            (0x78ACC, 0xC68C0004), // lwc1 f12,4(s4)
            (0x78AD0, 0xC68D0008), // lwc1 f13,8(s4)
            (0x78AD4, 0x46146302), // mul.s f12,f12,f20
            (0x78AD8, 0xC66E1CB8), // lwc1 f14,1CB8(s3)
            (0x78AE0, 0x46146B42), // mul.s f13,f13,f20
            (0x78AF4, 0x46147382), // mul.s f14,f14,f20
            (0x78AF8, 0x4600630D), // trunc.w.s f12,f12
            (0x78B00, 0x30A500FF), // andi a1,a1,FF
            (0x78B38, 0x44066000), // mfc1 a2,f12
            (0x78B3C, 0x30C600FF), // andi a2,a2,FF
            (0x78B74, 0x4600730D), // trunc.w.s f12,f14
            (0x78B7C, 0x30C600FF), // andi a2,a2,FF
            (0x78BA0, 0x3C065C00), // lui a2,5C00
            (0x78BA4, 0x00A62825), // or a1,a1,a2
            (0x78BA8, 0xAC850000) // sw a1,0(a0)
        ];
        foreach (var (address, instruction) in runtimeAmbient)
        {
            Assert.Equal(instruction, Word(boot, address));
        }

        Assert.Equal(128f, BitConverter.Int32BitsToSingle(0x43000000));

        // The following loop proves three directional diffuse+specular light
        // types (5F..61 = 1), diffuse RGB emitted at 90/93/96 from live floats
        // scaled by 128, and float24 directions at 63..6B in X,-Z,Y order.
        // It does not prove those runtime values, their asset ownership, or the
        // separate specular-light colors, do not replace them with guessed defaults.
        // PSPSDK sceGuLight / PPSSPP GPUState decode type in bits 8..9 and
        // computation in bits 0..1. This pin is Remix-only, not a P8 promotion.
        (int Address, uint Instruction)[] runtimeLights =
        [
            (0x78BB4, 0x34060000), // ori a2,zero,0: first light
            (0x78BB8, 0xC68C0024), // lwc1 f12,24(s4): diffuse G
            (0x78BBC, 0xC68D0028), // lwc1 f13,28(s4): diffuse B
            (0x78BC0, 0x46146302), // mul.s f12,f12,f20
            (0x78BC4, 0xC68E0020), // lwc1 f14,20(s4): diffuse R
            (0x78BC8, 0x46146B42), // mul.s f13,f13,f20
            (0x78BD8, 0x46147382), // mul.s f14,f14,f20
            (0x78BDC, 0x4600630D), // trunc.w.s f12,f12
            (0x78BE0, 0x44076000), // mfc1 a3,f12
            (0x78BE4, 0x30E700FF), // andi a3,a3,FF
            (0x78C1C, 0x44086000), // mfc1 t0,f12
            (0x78C20, 0x310800FF), // andi t0,t0,FF
            (0x78C24, 0x00084400), // sll t0,t0,16
            (0x78C5C, 0x44086000), // mfc1 t0,f12
            (0x78C60, 0x310800FF), // andi t0,t0,FF
            (0x78C80, 0x30C80003), // andi t0,a2,3
            (0x78C84, 0x2509005F), // addiu t1,t0,5F
            (0x78C88, 0x00094E00), // sll t1,t1,24
            (0x78C8C, 0x35290001), // ori t1,t1,1
            (0x78C90, 0x01085021), // addu t2,t0,t0
            (0x78C94, 0xAC890000), // sw t1,0(a0): light type
            (0x78C98, 0x010A4021), // addu t0,t0,t2: light * 3
            (0x78CA0, 0x25050090), // addiu a1,t0,90
            (0x78CA4, 0x00052E00), // sll a1,a1,24
            (0x78CA8, 0x00F23824), // and a3,a3,s2
            (0x78CAC, 0x00A72825), // or a1,a1,a3
            (0x78CB0, 0xAC850000), // sw a1,0(a0): diffuse color
            (0x78CB4, 0xC68C0010), // lwc1 f12,10(s4): X
            (0x78CB8, 0x25050063), // addiu a1,t0,63
            (0x78CC4, 0x00073A02), // srl a3,a3,8: float24
            (0x78CD0, 0xAC850000), // sw a1,0(a0)
            (0x78CD4, 0xC68D0018), // lwc1 f13,18(s4): Z
            (0x78CD8, 0x25050064), // addiu a1,t0,64
            (0x78CDC, 0x46006B47), // neg.s f13,f13
            (0x78CEC, 0x00073A02), // srl a3,a3,8: float24
            (0x78CF4, 0xAC850000), // sw a1,0(a0)
            (0x78CF8, 0xC68C0014), // lwc1 f12,14(s4): Y
            (0x78D00, 0x25040065), // addiu a0,t0,65
            (0x78D0C, 0x00073A02), // srl a3,a3,8: float24
            (0x78D18, 0xACA70000), // sw a3,0(a1)
            (0x78D1C, 0x24C60001), // addiu a2,a2,1
            (0x78D24, 0x28C70003), // slti a3,a2,3
            (0x78D28, 0x14E0FFA3), // bnez a3,78BB8
            (0x78D2C, 0x26940020) // delay slot: addiu s4,s4,20
        ];
        foreach (var (address, instruction) in runtimeLights)
        {
            Assert.Equal(instruction, Word(boot, address));
        }
    }

    private static void AssertPrxLightStateRelocations(byte[] boot)
    {
        Assert.Equal(0x464C457Fu, FileWord(boot, 0)); // ELF magic
        Assert.Equal(0xFFA0, BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(16)));
        Assert.Equal(0x34u, FileWord(boot, 28)); // program-header table
        Assert.Equal(32, BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(42)));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(44)));
        const int segment1 = 0x34 + 32;
        Assert.Equal(1u, FileWord(boot, segment1)); // PT_LOAD
        Assert.Equal(0x2742D8u, FileWord(boot, segment1 + 8)); // link-time vaddr
        var fileSize = FileWord(boot, segment1 + 16);
        var memorySize = FileWord(boot, segment1 + 20);
        Assert.Equal(0x1A14u, fileSize);
        Assert.Equal(0x716C8u, memorySize);

        Assert.Equal(0x276178u, FileWord(boot, 32)); // section-header table
        Assert.Equal(40, BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(46)));
        const int relText = 0x276178 + 2 * 40;
        Assert.Equal(0x700000A0u, FileWord(boot, relText + 4)); // SHT_PSPREL
        Assert.Equal(0x276A10u, FileWord(boot, relText + 16));
        Assert.Equal(0x84510u, FileWord(boot, relText + 20));
        Assert.Equal(8u, FileWord(boot, relText + 36)); // Elf32_Rel stride
        (int FileOffset, uint Offset, uint Info)[] records =
        [
            (0x290338, 0x7887C, 0x00010005), // segment 0 HI16, target segment 1
            (0x290340, 0x78898, 0x00010006), // segment 0 LO16, target segment 1
            (0x290388, 0x78AD8, 0x00010006)
        ];
        foreach (var (fileOffset, offset, info) in records)
        {
            Assert.Equal(offset, FileWord(boot, fileOffset));
            Assert.Equal(info, FileWord(boot, fileOffset + 4));
        }

        // Only establish the encoded target's segment-relative, non-file-backed
        // extent. No load base, live address, initialized value or owner is known.
        var encodedOffset = ((Word(boot, 0x7887C) & 0xFFFF) << 16) +
                            (uint)(short)(Word(boot, 0x78898) & 0xFFFF);
        Assert.Equal(0x61CB8u, encodedOffset);
        Assert.True(encodedOffset >= fileSize && encodedOffset + sizeof(float) <= memorySize);
    }

    private static void AssertEmission(byte[] boot, int upperAddress, uint upperInstruction,
        int? lowerAddress, uint? lowerInstruction, int storeAddress)
    {
        Assert.Equal(upperInstruction, Word(boot, upperAddress));
        if (lowerAddress.HasValue)
        {
            Assert.NotNull(lowerInstruction);
            Assert.Equal(lowerInstruction.Value, Word(boot, lowerAddress.Value));
        }

        Assert.Equal(0xAC850000u, Word(boot, storeAddress)); // sw a1,0(a0)
    }

    private static uint Word(byte[] boot, int address)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(checked(0x80 + address)));
    }

    private static uint FileWord(byte[] boot, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(offset));
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
}
