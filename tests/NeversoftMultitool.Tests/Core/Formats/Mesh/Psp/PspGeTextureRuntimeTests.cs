using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspGeTextureRuntimeTests(TestPaths paths)
{
    [Theory]
    [InlineData("Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)", 0x80, 0x7A2C8, 0x218, 0x788C0,
        "4E364336019F3B561468935B0B5A2E58E30C5EABF6D912A680B67D730AB8FCB1",
        "B16A672D42D1D758BF4765E7BD26B75818175F5A88E5420DDDB60FC3EA0727BC")]
    [InlineData("Tony Hawk's Project 8 (2006-10-14, PSP - Final)", 0x74, 0xB1CCC, 0x1F8, 0xB02D8,
        "2CA3AC3AC40D3BB907EAD37E51C708683D6726AB948EEF5C20E174011FCB46F9",
        "45791D72DD37A9504ED4C12437D291C12BDA7B335D63D35C6E6D705B0B5C2EA3")]
    [InlineData("Tony Hawk's Project 8 (2007-2-16, PSP - Rev1)", 0x74, 0xB198C, 0x1F8, 0xAFF98,
        "6995A2434249624E147CAB75737FB9F9AFFAAB8E8979A612C3610D98B7BD9FA1",
        "D46FF6D2F7EA2A90FBE83259B475DA2AB37D3A4A82CD3BCBC70D40691D7EC486")]
    public void ModelLoader_RelocatesTextureBlobOffsetsAndEstablishesRgbaClut(
        string build, int textOffset, int loaderAddress, int loaderBytes, int paletteAddress,
        string bootHash, string loaderHash)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var path = Path.Combine(paths.SampleBuildsDir!, build, "PSP_GAME", "SYSDIR", "BOOT.BIN");
        Assert.SkipWhen(!File.Exists(path), "PSP BOOT.BIN unavailable");
        var boot = File.ReadAllBytes(path);
        Assert.Equal(bootHash, Hash(boot));
        Assert.Equal(loaderHash, Hash(boot.AsSpan(textOffset + loaderAddress, loaderBytes)));

        // All three independent executables perform this setup outside the
        // serialized model lists. LUI C501 plus sign-extended ADDIU FF03
        // constructs C500FF03, then SW emits the GE CLUTFORMAT command:
        // RGBA8888, shift zero, mask FF, start zero. Absent C5 in a model
        // therefore does NOT mean the hardware's zero register value.
        Assert.Equal(0x3C05C501u, Word(boot, textOffset + paletteAddress));
        Assert.Equal(0x24A5FF03u, Word(boot, textOffset + paletteAddress + 12));
        Assert.Equal(0xAC850000u, Word(boot, textOffset + paletteAddress + 20));

        if (textOffset != 0x80)
        {
            return;
        }

        // Remix's loader keeps a source pointer, marks byte+40 with mask02,
        // adds source[14] to the source base, and publishes that texture base
        // at runtime-only header+1C. The separately hashed P8 routines above
        // contain the same relocation handlers at their own virtual addresses.
        Assert.Equal(0x80910040u, Word(boot, textOffset + 0x7A2D0)); // lb s1,40(a0)
        Assert.Equal(0x32250002u, Word(boot, textOffset + 0x7A2D8)); // andi a1,s1,02
        Assert.Equal(0x36240002u, Word(boot, textOffset + 0x7A2EC)); // ori a0,s1,02
        Assert.Equal(0x8E050014u, Word(boot, textOffset + 0x7A39C)); // lw a1,14(s0)
        Assert.Equal(0x00852821u, Word(boot, textOffset + 0x7A3A4)); // addu a1,a0,a1
        Assert.Equal(0xAE05001Cu, Word(boot, textOffset + 0x7A3A8)); // sw a1,1C(s0)
        Assert.Equal(0x00AB5821u, Word(boot, textOffset + 0x7A434)); // CLUTADDR += textureBase
        Assert.Equal(0x00A21021u, Word(boot, textOffset + 0x7A468)); // TEXADDR += textureBase
        Assert.Equal(0x304207FFu, Word(boot, textOffset + 0x7A498)); // preserve only width low11
    }

    private static uint Word(byte[] bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
}