using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

/// <summary>
///     Retains independent shipped-runtime evidence for Remix's compact/scalar
///     quaternion packets. The ELF-relative addresses below were disassembled
///     as little-endian MIPS32. These pins establish packet grammar, not animated
///     skin ownership, skeleton transform basis, or visual-motion correctness.
/// </summary>
public sealed class SkaRemixRuntimeGrammarTests(TestPaths paths)
{
    private const string BuildName = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private const int TextFileOffset = 0x80;

    [Fact]
    public void ShippedBootImage_PinsCompactScalarQuaternionReaderAndSignedExpansion()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var path = Path.Combine(paths.SampleBuildsDir!, BuildName, "PSP_GAME", "SYSDIR", "BOOT.BIN");
        Assert.SkipWhen(!File.Exists(path), "Remix PSP BOOT.BIN is not available");
        var data = File.ReadAllBytes(path);

        Assert.Equal(3_224_425, data.Length);
        Assert.Equal("4E364336019F3B561468935B0B5A2E58E30C5EABF6D912A680B67D730AB8FCB1",
            Convert.ToHexString(SHA256.HashData(data)));
        Assert.Equal(0x464C457Fu, BinaryPrimitives.ReadUInt32LittleEndian(data)); // ELF magic
        Assert.Equal(1, data[4]); // ELF32
        Assert.Equal(1, data[5]); // little-endian
        Assert.Equal(8, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(18))); // EM_MIPS
        var sectionTable = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(32)));
        Assert.Equal(0x276178, sectionTable);
        Assert.Equal(40, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(46)));
        // Section 1 is .text. Its relative virtual address is zero, so all pinned
        // virtual addresses map to file offsets by adding 0x80, before relocation.
        var textHeader = data.AsSpan(sectionTable + 40, 40);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(textHeader[12..]));
        Assert.Equal((uint)TextFileOffset, BinaryPrimitives.ReadUInt32LittleEndian(textHeader[16..]));
        Assert.Equal(0x248E44u, BinaryPrimitives.ReadUInt32LittleEndian(textHeader[20..]));

        Assert.Equal("8F59E163A83E97ACD8AF996C1B695A832587E5A38000363CE8100930D0FAD320",
            HashTextSpan(data, 0x172DC, 0x45C)); // complete reader through JR RA delay slot
        Assert.Equal("3BEB02F22F392A02505636268E900C23B3E98A7DF241A7C183C71BC0C94089EC",
            HashTextSpan(data, 0x16B00, 0x174)); // complete standard-Q expansion routine

        // Caller passes the animation object's +4 word as a2 (flags), consumes
        // a standard Q key, then calls the signed-short-to-float expansion.
        AssertInstructions(data, "reader call and flags provenance",
            (0x180F0, 0x8E860004u), // lw a2,4(s4)
            (0x180FC, 0x0C005CB7u), // jal 0x172DC
            (0x189E4, 0x8E260004u), // lw a2,4(s1)
            (0x189F4, 0x0C005CB7u), // jal 0x172DC
            (0x18A00, 0x0C005AC0u)); // jal 0x16B00

        // Flag bit 8 adds a separate u16 before the usual header. Its top bit is
        // masked from the timestamp; the sign is taken from the following header.
        // The final restore prevents compressed-header flags from replacing time.
        AssertInstructions(data, "separate 15-bit timestamp",
            (0x17304, 0x30C80100u), // andi t0,a2,0x100
            (0x17310, 0x11000018u), // beqz t0,0x17374: ordinary two-byte header
            (0x17330, 0x31237FFFu), // andi v1,t1,0x7FFF
            (0x17344, 0x314B8000u), // andi t3,t2,0x8000: following header's W sign
            (0x17368, 0x24420004u), // addiu v0,v0,4: time and header consumed
            (0x1771C, 0x31277FFFu)); // andi a3,t1,0x7FFF: restore separate time

        // Whole-Q lookup addresses the shared eight-byte table entry's XYZ
        // columns. Variable-width scalar lookups below use the same table base.
        AssertInstructions(data, "whole-Q lookup",
            (0x173C0, 0x31433800u), // andi v1,t2,0x3800: any per-lane flags?
            (0x1741C, 0x000630C0u), // sll a2,a2,3: unsigned index*8
            (0x17428, 0x84C70000u), // lh a3,0(a2)
            (0x17430, 0x84C70002u), // lh a3,2(a2)
            (0x1743C, 0x84C60004u)); // lh a2,4(a2)

        // Flag bit 16 selects scalar-table interpretation of narrow lane bytes:
        // entry index*8, then signed halfword at +6, NOT the XYZ columns. All
        // three lanes have their own lookup and advance the source by one byte.
        AssertInstructions(data, "fourth-column scalar lookup",
            (0x17454, 0x3C070001u), // lui a3,1
            (0x17458, 0x00C76824u), // and t5,a2,a3: flags&0x10000
            (0x17478, 0x000318C0u), // sll v1,v1,3
            (0x17484, 0x84630006u), // lh v1,6(v1): X scalar
            (0x17488, 0x24420001u), // addiu v0,v0,1
            (0x174F0, 0x84E70006u), // lh a3,6(a3): Y scalar
            (0x17554, 0x84C60006u)); // lh a2,6(a2): Z scalar

        // Flag bit 15 chooses three direct bytes, shifted into signed 16-bit high
        // bits and stored as halfwords. Without it, the branch reads six bytes.
        AssertInstructions(data, "three-byte compact direct key",
            (0x176A0, 0x30C68000u), // andi a2,a2,0x8000
            (0x176A8, 0x90430000u), // lbu v1,0(v0)
            (0x176AC, 0x00033200u), // sll a2,v1,8
            (0x176B0, 0xA4A60002u), // sh a2,2(a1)
            (0x176B8, 0x00063200u), // sll a2,a2,8
            (0x176C4, 0x24420003u), // addiu v0,v0,3
            (0x176D0, 0xA4A60006u), // sh a2,6(a1)
            (0x1770C, 0x24420006u)); // ordinary direct branch: advance 6

        // The consumer reloads each component with signed LH, converts to float,
        // multiplies by IEEE 0x38800000 (=1/16384), and reconstructs W with the
        // header's sign. Thus, high-bit compact bytes are negative components.
        AssertInstructions(data, "signed component expansion and W sign",
            (0x16B64, 0x84A70002u), // lh a3,2(a1)
            (0x16B68, 0x84A60004u), // lh a2,4(a1)
            (0x16B74, 0x84A40006u), // lh a0,6(a1)
            (0x16BA8, 0x3C073880u), // lui a3,0x3880
            (0x16BC4, 0x460D7BC2u), // mul.s f15,f15,f13
            (0x16C30, 0x30848000u), // andi a0,a0,0x8000
            (0x16C50, 0x46000307u)); // neg.s f12,f0: negative W branch
    }

    private static string HashTextSpan(byte[] data, int address, int length)
    {
        return Convert.ToHexString(SHA256.HashData(data.AsSpan(TextFileOffset + address, length)));
    }

    private static void AssertInstructions(
        byte[] data, string context, params (int Address, uint Instruction)[] instructions)
    {
        foreach (var (address, instruction) in instructions)
        {
            var actual = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(TextFileOffset + address));
            Assert.True(actual == instruction,
                $"{context} at ELF-relative 0x{address:X}: expected 0x{instruction:X8}, found 0x{actual:X8}");
        }
    }
}