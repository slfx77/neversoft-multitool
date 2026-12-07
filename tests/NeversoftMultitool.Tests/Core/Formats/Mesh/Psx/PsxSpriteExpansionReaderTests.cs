// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads the sprite expansion constants from PS-X EXE images: hand-assembled code first, holding the sprite branch
///     and handler, SetResolution with its caller, gp and the camera view build at fixed places, then the shipped
///     executables of every PlayStation build on hand.
/// </summary>
public sealed class PsxSpriteExpansionReaderTests(TestPaths paths)
{
    private const int HeaderSize = 0x800;
    private const int LoadAddressField = 0x18;
    private const uint LoadAddress = 0x80010000;
    private const int CodeWords = 256;

    private const int GpWord = 4;
    private const int CallerWord = 8;
    private const int BodyWord = 32;
    private const int BranchWord = 72;
    private const int HandlerWord = 96;
    private const int ViewWord = 136;

    /// <summary>A free place for a second caller, branch, body or view build.</summary>
    private const int SpareWord = 192;

    /// <summary>The distance from a view build's source pointer to its row counter.</summary>
    private const int SourceRowDistance = 8;

    /// <summary>The gp-relative offset of PixelAspectX, 0x80020100.</summary>
    private const short AspectXOffset = 0x100;

    /// <summary>The gp-relative offset of PixelAspectY, 0x80020104.</summary>
    private const short AspectYOffset = 0x104;

    /// <summary><c>addiu s0,s5,84</c>: the view build's source pointer at the inverse's first row.</summary>
    private const uint SourceRowZero = 0x26B00054;

    private const uint Nop = 0;

    /// <summary><c>lui gp,0x8002; addiu gp,gp,0</c>: gp is 0x80020000.</summary>
    private static readonly uint[] GpSetup = [0x3C1C8002, 0x279C0000];

    /// <summary>The handler, the branch to it, SetResolution(512,240) and the view build give the NTSC constants.</summary>
    [Fact]
    public void ReadsTheConstantsFromTheThreePlaces()
    {
        var image = Image(Code());

        var expansion = PsxSpriteExpansionReader.Read(image, out var reason);

        Assert.Equal(new PsxSpriteExpansion(10485, 4096, 6553), expansion);
        Assert.Equal(string.Empty, reason);
        Assert.Equal(1.600031f, expansion!.CornerScale, 5);
        Assert.Equal(1.599854f, expansion.AspectScale, 5);
        Assert.Equal(expansion, PsxEngineProfile.Read(image).SpriteExpansion);
    }

    /// <summary>
    ///     The mode is computed as SetResolution computes it: the quotient goes to the global of the shorter side. A
    ///     mode whose PixelAspectX is not 4096 gives no expansion, because the corner rule holds only for 4096.
    /// </summary>
    /// <param name="width">The width the caller passes.</param>
    /// <param name="height">The height the caller passes.</param>
    /// <param name="pixelAspectY">The expected PixelAspectY, or null for no expansion.</param>
    [Theory]
    [InlineData(512, 240, 6553)]
    [InlineData(512, 256, 6144)]
    [InlineData(320, 240, 4096)]
    [InlineData(512, 480, null)]
    public void TheModeGivesThePixelAspect(int width, int height, int? pixelAspectY)
    {
        var expansion = PsxSpriteExpansionReader.Read(Image(Code((short)width, (short)height)), out var reason);

        if (pixelAspectY is not { } aspectY)
        {
            Assert.Null(expansion);
            Assert.Contains("gives PixelAspectX 5120", reason, StringComparison.Ordinal);
            return;
        }

        Assert.Equal(new PsxSpriteExpansion(10485, 4096, aspectY), expansion);
    }

    /// <summary>R11 is the handler's immediate, whatever its value; it is never searched for by itself.</summary>
    [Fact]
    public void R11IsTheHandlersImmediate()
    {
        Assert.Equal(new PsxSpriteExpansion(8192, 4096, 6553),
            PsxSpriteExpansionReader.Read(Image(Code(r11: 8192)), out _));

        // The handler alone, with no branch leading to it, is not the sprite path.
        var code = Code();
        Clear(code, BranchWord, 6);
        Assert.Null(PsxSpriteExpansionReader.Read(Image(code), out var reason));
        Assert.Equal("The executable has no BlockVertices sprite branch.", reason);
    }

    /// <summary>A second branch, or a branch that does not lead to the handler, gives no expansion.</summary>
    [Fact]
    public void TheBranchMustBeOneAndLeadToTheHandler()
    {
        var twice = Code();
        Place(twice, SpareWord, SpriteBranch(SpareWord, HandlerWord));
        Assert.Null(PsxSpriteExpansionReader.Read(Image(twice), out var reason));
        Assert.Equal("The executable has 2 BlockVertices sprite branches, not one.", reason);

        var elsewhere = Code();
        Place(elsewhere, BranchWord, SpriteBranch(BranchWord, HandlerWord + 1));
        Assert.Null(PsxSpriteExpansionReader.Read(Image(elsewhere), out reason));
        Assert.Contains($"0x{Address(BranchWord + 5):X8} does not lead to the sprite handler", reason,
            StringComparison.Ordinal);
    }

    /// <summary>
    ///     Every jal to SetResolution must pass immediates and all must agree. A second caller passing registers, or
    ///     another mode, leaves the mode the game draws levels in unknown.
    /// </summary>
    [Fact]
    public void EveryCallerMustPassTheSameImmediates()
    {
        var agreeing = Code();
        Place(agreeing, SpareWord, Caller(512, 240));
        Assert.Equal(new PsxSpriteExpansion(10485, 4096, 6553), PsxSpriteExpansionReader.Read(Image(agreeing), out _));

        var registers = Code();
        // sw a2,3340(gp); jal SetResolution; sh v1,10(s4)
        Place(registers, SpareWord, [0xAF860D0C, Jal(BodyWord), 0xA683000A]);
        Assert.Null(PsxSpriteExpansionReader.Read(Image(registers), out var reason));
        Assert.Contains($"is called at 0x{Address(SpareWord + 1):X8} without immediate arguments", reason,
            StringComparison.Ordinal);

        var disagreeing = Code();
        Place(disagreeing, SpareWord, Caller(512, 256));
        Assert.Null(PsxSpriteExpansionReader.Read(Image(disagreeing), out reason));
        Assert.Contains($"is called with 512x240 and, at 0x{Address(SpareWord + 1):X8}, with 512x256", reason,
            StringComparison.Ordinal);

        var uncalled = Code();
        Clear(uncalled, CallerWord, 3);
        Assert.Null(PsxSpriteExpansionReader.Read(Image(uncalled), out reason));
        Assert.Contains("is never called with jal", reason, StringComparison.Ordinal);
    }

    /// <summary>SetResolution must occur once, with the body that writes both globals.</summary>
    [Fact]
    public void SetResolutionMustBeOneWholeBody()
    {
        var twice = Code();
        Place(twice, SpareWord, SetResolutionBody());
        Assert.Null(PsxSpriteExpansionReader.Read(Image(twice), out var reason));
        Assert.Equal("The executable has 2 SetResolution bodies, not one.", reason);

        var none = Code();
        Clear(none, BodyWord, 29);
        Assert.Null(PsxSpriteExpansionReader.Read(Image(none), out reason));
        Assert.Equal("The executable has no SetResolution body.", reason);

        var cut = Code();
        cut[BodyWord + 20] = Nop; // the second branch's divu
        Assert.Null(PsxSpriteExpansionReader.Read(Image(cut), out reason));
        Assert.Contains("does not have the body", reason, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Every view build must scale row 0 by the PixelAspectY global and row 1 by the PixelAspectX global. A second
    ///     view build that agrees is accepted; one with the rows swapped, or none at all, gives no expansion.
    /// </summary>
    [Fact]
    public void EveryViewBuildMustScaleRowZeroByPixelAspectY()
    {
        var two = Code();
        Place(two, SpareWord, [SourceRowZero]);
        Place(two, SpareWord + SourceRowDistance, ViewBuild(AspectYOffset, AspectXOffset));
        Assert.Equal(new PsxSpriteExpansion(10485, 4096, 6553), PsxSpriteExpansionReader.Read(Image(two), out _));

        var swapped = Code();
        Place(swapped, ViewWord, ViewBuild(AspectXOffset, AspectYOffset));
        Assert.Null(PsxSpriteExpansionReader.Read(Image(swapped), out var reason));
        Assert.Equal($"The camera view build at 0x{Address(ViewWord):X8} scales row 0 by 0x80020100 and row 1 by " +
                     "0x80020104, not by the pixel aspect globals 0x80020104 and 0x80020100.", reason);

        // The source pointer at the inverse's second row (+90) is not the build of row 0.
        var otherRow = Code();
        otherRow[ViewWord - SourceRowDistance] = 0x26B0005A;
        Assert.Null(PsxSpriteExpansionReader.Read(Image(otherRow), out reason));
        Assert.Equal("The executable has no camera view build.", reason);
    }

    /// <summary>gp must be set, and to one value only, for the view build's globals to be known.</summary>
    [Fact]
    public void GpMustBeSetToOneValue()
    {
        var unset = Code();
        Clear(unset, GpWord, 2);
        Assert.Null(PsxSpriteExpansionReader.Read(Image(unset), out var reason));
        Assert.Equal("The executable never sets gp.", reason);

        var again = Code();
        Place(again, SpareWord, [0x3C1C8002, 0x279C0000]);
        Assert.Equal(new PsxSpriteExpansion(10485, 4096, 6553), PsxSpriteExpansionReader.Read(Image(again), out _));

        var other = Code();
        Place(other, SpareWord, [0x3C1C8003, 0x379C0010]);
        Assert.Null(PsxSpriteExpansionReader.Read(Image(other), out reason));
        Assert.Equal("The executable sets gp to both 0x80020000 and 0x80030010.", reason);
    }

    /// <summary>
    ///     An image that is not a PS-X EXE gives nothing, and a port's executable is never read for the expansion, even
    ///     when it holds the code.
    /// </summary>
    [Fact]
    public void OnlyAPlayStationExecutableIsRead()
    {
        Assert.Null(PsxSpriteExpansionReader.Read(Image(Code(), "XBEH"), out var reason));
        Assert.Equal("The file is not a PS-X EXE image.", reason);
        Assert.Null(PsxSpriteExpansionReader.Read(Image(Code())[..HeaderSize], out _));
        Assert.Null(PsxEngineProfile.ReadPort(Image(Code())).SpriteExpansion);
        Assert.Null(PsxEngineProfile.Unknown.SpriteExpansion);
    }

    /// <summary>
    ///     Every PlayStation executable on hand. Spider-Man final, the Spider-Man 2 NTSC prototype and rev1, THPS2
    ///     final, THPS3 and THPS4 run levels at 512x240 and the Spider-Man 2 PAL final at 512x256. Every other build
    ///     calls SetResolution with registers somewhere, has no SetResolution, or has no sprite branch.
    /// </summary>
    /// <param name="build">The build folder.</param>
    /// <param name="executable">The executable's path below the build folder.</param>
    /// <param name="pixelAspectY">The expected PixelAspectY, or null for no expansion.</param>
    /// <param name="refusal">Text the reason must contain when there is no expansion.</param>
    [CorpusTheory]
    [InlineData("Spider-Man (2000-9-1, PSX - Final)", "SLUS_008.75", 6553, null)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-13, PSX - Prototype)", "SLUS_013.78", 6553, null)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)", "SLES_036.23", 6144, null)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)", "SLUS_013.78", 6553, null)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", "SLUS_010.66", 6553, null)]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)", "SLUS_014.19", 6553, null)]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)", "SLUS_014.85", 6553, null)]
    [InlineData("Apocalypse (1998-10-13, PSX - Final)", "SLUS_003.73", null, "no SetResolution body")]
    [InlineData("Spider-Man (1999-12-15, PSX - Prototype)", "PSX.EXE", null, "called at 0x80096278 without")]
    [InlineData("Spider-Man (2000-2-4, PSX - Prototype)", "SCED_026.36", null, "no BlockVertices sprite branch")]
    [InlineData("Spider-Man (2000-2-4, PSX - Prototype)", "HARNESS.EXE", null, "called at 0x80084618 without")]
    [InlineData("Spider-Man (2000-4-29, PSX - Prototype)", "PSX.EXE", null, "called at 0x800777DC without")]
    [InlineData("Spider-Man (2000-6-12, PSX - Prototype)", "PSX.EXE", null, "called at 0x80078F5C without")]
    [InlineData("Tony Hawk's Pro Skater (1999-1-4, PSX - Prototype)", "PSX.EXE", null, "called at 0x80040110 without")]
    [InlineData("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "SLUS_008.60", null, "called at 0x8006B180 without")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-3-29, PSX - Prototype)", "SLUS_900.86", null, "called at 0x80093794 without")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-5-9, PSX - Demo)", "PSX.EXE", null, "called at 0x80094B90 without")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-6-2, PSX - Prototype)", "SLUS_900.86", null, "called at 0x80093794 without")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", "BMX/X.EXE", null, "no BlockVertices sprite branch")]
    public void ShippedExecutablesGiveTheirSpriteExpansion(string build, string executable, int? pixelAspectY,
        string? refusal)
    {
        var path = paths.SampleBuildsDir is null
            ? null
            : Path.Combine([paths.SampleBuildsDir, build, .. executable.Split('/')]);
        Assert.SkipWhen(path is null || !File.Exists(path), $"{build} {executable} is not available.");

        var expansion = PsxSpriteExpansionReader.Read(File.ReadAllBytes(path!), out var reason);

        if (pixelAspectY is { } aspectY)
        {
            Assert.Equal(new PsxSpriteExpansion(10485, 4096, aspectY), expansion);
            Assert.Equal(string.Empty, reason);
            return;
        }

        Assert.Null(expansion);
        Assert.Contains(refusal!, reason, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Spider-Man final reads each constant from its place: R11 from the handler at 0x8007C090 (its immediate at
    ///     0x8007C098), the mode from the one caller of SetResolution (0x80074B20) at 0x80074A9C, and the globals from
    ///     the view build at 0x800761A4. Changing any one of those words changes the result.
    /// </summary>
    [CorpusFact]
    public void SpiderManFinalReadsEachConstantFromItsPlace()
    {
        var path = paths.SampleBuildsDir is null
            ? null
            : Path.Combine(paths.SampleBuildsDir, "Spider-Man (2000-9-1, PSX - Final)", "SLUS_008.75");
        Assert.SkipWhen(path is null || !File.Exists(path), "Spider-Man final SLUS_008.75 is not available.");
        var original = File.ReadAllBytes(path!);
        Assert.Equal(0x240828F5u, WordAt(original, 0x8007C098));
        Assert.Equal(0x240500F0u, WordAt(original, 0x80074AA0));
        Assert.Equal(0x8F8C1140u, WordAt(original, 0x800761BC));

        var r11 = Patched(original, 0x8007C098, 0x24082000); // addiu t0,zero,8192
        Assert.Equal(new PsxSpriteExpansion(8192, 4096, 6553), PsxSpriteExpansionReader.Read(r11, out _));

        var pal = Patched(original, 0x80074AA0, 0x24050100); // addiu a1,zero,256 in the delay slot
        Assert.Equal(new PsxSpriteExpansion(10485, 4096, 6144), PsxSpriteExpansionReader.Read(pal, out _));

        var swapped = Patched(original, 0x800761BC, 0x8F8C113C); // lw t4,4412(gp): row 0 by PixelAspectX
        Assert.Null(PsxSpriteExpansionReader.Read(swapped, out var reason));
        Assert.Contains("view build at 0x800761A4 scales row 0 by 0x800B5930", reason, StringComparison.Ordinal);
    }

    /// <summary>The hand-assembled code: gp, the caller, SetResolution, the branch, the handler and the view build.</summary>
    /// <param name="width">The width the caller passes.</param>
    /// <param name="height">The height the caller passes.</param>
    /// <param name="r11">The handler's immediate.</param>
    /// <returns>The code words, no-ops between the pieces.</returns>
    private static uint[] Code(short width = 512, short height = 240, short r11 = 10485)
    {
        var code = new uint[CodeWords];
        Place(code, GpWord, GpSetup);
        Place(code, CallerWord, Caller(width, height));
        Place(code, BodyWord, SetResolutionBody());
        Place(code, BranchWord, SpriteBranch(BranchWord, HandlerWord));
        Place(code, HandlerWord, SpriteHandler(r11));
        Place(code, ViewWord - SourceRowDistance, [SourceRowZero]);
        Place(code, ViewWord, ViewBuild(AspectYOffset, AspectXOffset));
        return code;
    }

    /// <summary><c>addiu a0,zero,width; jal SetResolution; addiu a1,zero,height</c>.</summary>
    private static uint[] Caller(short width, short height) =>
        [0x24040000u | (ushort)width, Jal(BodyWord), 0x24050000u | (ushort)height];

    /// <summary>
    ///     SetResolution storing W at 0x800200F8, H at 0x800200FC, PixelAspectX at 0x80020100 and PixelAspectY at
    ///     0x80020104.
    /// </summary>
    private static uint[] SetResolutionBody() =>
    [
        0x00041040, 0x00443021, 0x3C018002, 0xAC2400F8, 0x00052080, 0x0086182B, 0x3C018002, 0xAC2500FC,
        0x1060000B, 0x00051380, 0x00061300, 0x0044001B, 0x00001012, 0x24031000, 0x3C018002, 0xAC230100,
        0x3C018002, 0xAC220104, 0x03E00008, Nop, 0x0046001B, 0x00001012, 0x24031000, 0x3C018002,
        0xAC230104, 0x3C018002, 0xAC220100, 0x03E00008, Nop
    ];

    /// <summary><c>lh t0,6(a0); addiu a0,8; addiu a1,-1; RTPS; andi t0,0x10; bnez t0,handler</c>.</summary>
    private static uint[] SpriteBranch(int at, int handler) =>
    [
        0x84880006, 0x24840008, 0x24A5FFFF, 0x4A180001, 0x31080010,
        0x15000000u | (ushort)(short)(handler - (at + 6))
    ];

    /// <summary>The handler's first eleven words, loading diag(r11, 4096, 4096) and a zero screen offset.</summary>
    private static uint[] SpriteHandler(short r11) =>
    [
        0x2484FFF8, 0x24A50001, 0x24080000u | (ushort)r11, 0x48C80000, 0x48C00800, 0x24081000, 0x48C81000,
        0x48C01800, 0x48C82000, 0x48C0C000, 0x48C0C800
    ];

    /// <summary>The view build with base s5, scaling row 0 and row 1 by the globals at the given gp offsets.</summary>
    private static uint[] ViewBuild(short rowZero, short rowOne) =>
    [
        0x00005021, 0x26A90080, 0x26A80060, 0x26A7007A, 0x26A6005A, 0x26A50074,
        0x8F8C0000 | (ushort)rowZero, 0x8F8B0000 | (ushort)rowOne,
        0x86020000, Nop, 0x004C0018, 0x00001012, 0x00021303, 0xA4A20000, 0x84C30000, Nop, 0x006B0018,
        0x26100002, 0x254A0001, 0x24C60002, 0x24A50002, 0x29420003, 0x00001812, 0x00031B03, 0xA4E30000,
        0x95040000, 0x25080002, 0x24E70002, 0xA5240000, 0x1440FFEA, 0x25290002
    ];

    private static uint Jal(int word) => 0x0C000000 | ((Address(word) >> 2) & 0x03FFFFFF);

    private static uint Address(int word) => LoadAddress + (uint)word * 4;

    private static void Place(uint[] code, int at, uint[] words) => words.CopyTo(code, at);

    private static void Clear(uint[] code, int at, int count) => Array.Clear(code, at, count);

    /// <summary>A PS-X EXE image: the magic, the load address and the code words.</summary>
    private static byte[] Image(uint[] code, string magic = "PS-X EXE")
    {
        var image = new byte[HeaderSize + code.Length * 4];
        Encoding.ASCII.GetBytes(magic).CopyTo(image, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(LoadAddressField), LoadAddress);
        for (var index = 0; index < code.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(HeaderSize + index * 4), code[index]);
        }

        return image;
    }

    /// <summary>The word at an address of an executable loaded at 0x80010000.</summary>
    private static uint WordAt(byte[] image, uint address) =>
        BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(HeaderSize + (int)(address - LoadAddress)));

    /// <summary>A copy of an executable loaded at 0x80010000 with one word changed.</summary>
    private static byte[] Patched(byte[] image, uint address, uint word)
    {
        var copy = image.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(HeaderSize + (int)(address - LoadAddress)), word);
        return copy;
    }
}
