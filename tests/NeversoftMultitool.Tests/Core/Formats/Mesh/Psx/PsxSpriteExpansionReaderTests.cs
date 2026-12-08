// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;
using static NeversoftMultitool.Tests.Core.Formats.Mesh.Psx.PsxSpriteExpansionImage;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads the sprite expansion constants from PS-X EXE images: hand-assembled code first, holding the sprite branch
///     and handler, SetResolution with its caller, gp and the camera view build at fixed places, or the fixed 8/5 view
///     build of a game without SetResolution, then the shipped executables of every PlayStation build on hand.
///     <see cref="PsxSetResolutionCallersTests" /> covers how the callers' arguments are read.
/// </summary>
public sealed class PsxSpriteExpansionReaderTests(TestPaths paths)
{
    /// <summary>The handler, the branch to it, SetResolution(512,240) and the view build give the NTSC constants.</summary>
    [Fact]
    public void ReadsTheConstantsFromTheThreePlaces()
    {
        var image = Image(Code());

        var expansion = PsxSpriteExpansionReader.Read(image, out var reason);

        Assert.Equal(new PsxSpriteExpansion(10485, 6553, 4096), expansion);
        Assert.Equal(string.Empty, reason);
        Assert.Equal(1.600031f, expansion!.CornerScale, 5);
        Assert.Equal(1.599854f, expansion.AspectScale, 5);
        Assert.Equal(expansion, PsxEngineProfile.Read(image).SpriteExpansion);
    }

    /// <summary>
    ///     The mode is computed as SetResolution computes it: the quotient goes to the global of the shorter side. A
    ///     mode whose PixelAspectX is not 4096 gives no expansion, because the corner rule holds only for 4096. A lone
    ///     interlaced caller is kept: 640x480 gives PixelAspectX = PixelAspectY = 4096.
    /// </summary>
    /// <param name="width">The width the caller passes.</param>
    /// <param name="height">The height the caller passes.</param>
    /// <param name="pixelAspectY">The expected PixelAspectY, or null for no expansion.</param>
    [Theory]
    [InlineData(512, 240, 6553)]
    [InlineData(512, 256, 6144)]
    [InlineData(320, 240, 4096)]
    [InlineData(640, 480, 4096)]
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

        Assert.Equal(new PsxSpriteExpansion(10485, aspectY, 4096), expansion);
    }

    /// <summary>R11 is the handler's immediate, whatever its value; it is never searched for by itself.</summary>
    [Fact]
    public void R11IsTheHandlersImmediate()
    {
        Assert.Equal(new PsxSpriteExpansion(8192, 6553, 4096),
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
    ///     another non-interlaced mode, leaves the mode the game draws levels in unknown.
    /// </summary>
    [Fact]
    public void EveryCallerMustPassTheSameImmediates()
    {
        var agreeing = Code();
        Place(agreeing, SpareWord, Caller(512, 240));
        Assert.Equal(new PsxSpriteExpansion(10485, 6553, 4096), PsxSpriteExpansionReader.Read(Image(agreeing), out _));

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

    /// <summary>
    ///     SetResolution must occur once, with the body that writes both globals. With no body at all, and no view
    ///     build that stretches row 0 by 8/5 either, there is no expansion.
    /// </summary>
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
        Assert.Equal("The executable has no SetResolution body and no camera view build that scales row 0 by 8/5.",
            reason);

        var cut = Code();
        cut[BodyWord + 20] = Nop; // the second branch's divu
        Assert.Null(PsxSpriteExpansionReader.Read(Image(cut), out reason));
        Assert.Contains("does not have the body", reason, StringComparison.Ordinal);
    }

    /// <summary>
    ///     A game without SetResolution reads the stretch from the one view build that multiplies row 0 by 8 and
    ///     divides it by 5 (Apocalypse): (R11, 8, 5), so s = 1.6 and c = 10485 / 6553.6, exactly 52425 / 32768.
    /// </summary>
    [Fact]
    public void AGameWithoutSetResolutionReadsTheFixedStretch()
    {
        var expansion = PsxSpriteExpansionReader.Read(Image(FixedStretchCode()), out var reason);

        Assert.Equal(new PsxSpriteExpansion(10485, 8, 5), expansion);
        Assert.Equal(string.Empty, reason);
        Assert.Equal(1.6f, expansion!.AspectScale);
        Assert.Equal(52425f / 32768f, expansion.CornerScale);
        Assert.Equal(1.599884f, expansion.CornerScale, 5);

        // The fixed view build is not read when the executable has SetResolution.
        var both = Code();
        Place(both, SpareWord, FixedRowZeroBuild());
        Assert.Equal(new PsxSpriteExpansion(10485, 6553, 4096), PsxSpriteExpansionReader.Read(Image(both), out _));
    }

    /// <summary>
    ///     The fixed view build counts only with its multiplier, 0x66666667 in a2, loaded just before it and not
    ///     changed in between, and only when it occurs once; the sprite branch is still required.
    /// </summary>
    [Fact]
    public void TheFixedStretchNeedsItsMultiplierAndOneLoop()
    {
        var withoutLui = FixedStretchCode();
        withoutLui[SpareWord] = Nop;
        Assert.Null(PsxSpriteExpansionReader.Read(Image(withoutLui), out var reason));
        Assert.Contains("no camera view build that scales row 0 by 8/5", reason, StringComparison.Ordinal);

        var overwritten = FixedStretchCode();
        overwritten[SpareWord + 2] = 0x00C03021; // addu a2,a2,zero in place of move a1,s7
        Assert.Null(PsxSpriteExpansionReader.Read(Image(overwritten), out reason));
        Assert.Contains("no camera view build that scales row 0 by 8/5", reason, StringComparison.Ordinal);

        var twice = FixedStretchCode();
        Place(twice, SpareWord + FixedRowZeroBuild().Length, FixedRowZeroBuild());
        Assert.Null(PsxSpriteExpansionReader.Read(Image(twice), out reason));
        Assert.Contains("2 camera view builds that scale row 0 by 8/5, not one", reason, StringComparison.Ordinal);

        var withoutBranch = FixedStretchCode();
        Clear(withoutBranch, BranchWord, 6);
        Assert.Null(PsxSpriteExpansionReader.Read(Image(withoutBranch), out reason));
        Assert.Equal("The executable has no BlockVertices sprite branch.", reason);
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
        Assert.Equal(new PsxSpriteExpansion(10485, 6553, 4096), PsxSpriteExpansionReader.Read(Image(two), out _));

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
        Assert.Equal(new PsxSpriteExpansion(10485, 6553, 4096), PsxSpriteExpansionReader.Read(Image(again), out _));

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
    ///     Every PlayStation executable on hand. Every build with SetResolution runs levels at 512x240 except the
    ///     Spider-Man 2 PAL final, at 512x256; THPS1 final and its prototype also set 640x480 for the front end, which is
    ///     left out, and the Spider-Man and THPS2 prototypes load a caller's arguments a few words before the jal.
    ///     Apocalypse has no SetResolution and stretches row 0 by 8/5. HARNESS.EXE of 2000-2-4 sets both 512x256 and
    ///     512x240; the 2000-2-4 launcher and THPS2's BMX executable have no sprite branch.
    /// </summary>
    /// <param name="build">The build folder.</param>
    /// <param name="executable">The executable's path below the build folder.</param>
    /// <param name="numerator">The expected row-0 stretch numerator, or null for no expansion.</param>
    /// <param name="denominator">The expected row-0 stretch denominator.</param>
    /// <param name="refusal">Text the reason must contain when there is no expansion.</param>
    [CorpusTheory]
    [InlineData("Spider-Man (2000-9-1, PSX - Final)", "SLUS_008.75", 6553, 4096, null)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-13, PSX - Prototype)", "SLUS_013.78", 6553, 4096, null)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)", "SLES_036.23", 6144, 4096, null)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)", "SLUS_013.78", 6553, 4096, null)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", "SLUS_010.66", 6553, 4096, null)]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)", "SLUS_014.19", 6553, 4096, null)]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)", "SLUS_014.85", 6553, 4096, null)]
    [InlineData("Apocalypse (1998-10-13, PSX - Final)", "SLUS_003.73", 8, 5, null)]
    [InlineData("Spider-Man (1999-12-15, PSX - Prototype)", "PSX.EXE", 6553, 4096, null)]
    [InlineData("Spider-Man (2000-2-4, PSX - Prototype)", "SCED_026.36", null, 4096, "no BlockVertices sprite branch")]
    [InlineData("Spider-Man (2000-2-4, PSX - Prototype)", "HARNESS.EXE", null, 4096,
        "is called with 512x256 and, at 0x80084618, with 512x240")]
    [InlineData("Spider-Man (2000-4-29, PSX - Prototype)", "PSX.EXE", 6553, 4096, null)]
    [InlineData("Spider-Man (2000-6-12, PSX - Prototype)", "PSX.EXE", 6553, 4096, null)]
    [InlineData("Tony Hawk's Pro Skater (1999-1-4, PSX - Prototype)", "PSX.EXE", 6553, 4096, null)]
    [InlineData("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "SLUS_008.60", 6553, 4096, null)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-3-29, PSX - Prototype)", "SLUS_900.86", 6553, 4096, null)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-5-9, PSX - Demo)", "PSX.EXE", 6553, 4096, null)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-6-2, PSX - Prototype)", "SLUS_900.86", 6553, 4096, null)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", "BMX/X.EXE", null, 4096, "no BlockVertices sprite branch")]
    public void ShippedExecutablesGiveTheirSpriteExpansion(string build, string executable, int? numerator,
        int denominator, string? refusal)
    {
        var path = paths.SampleBuildsDir is null
            ? null
            : Path.Combine([paths.SampleBuildsDir, build, .. executable.Split('/')]);
        Assert.SkipWhen(path is null || !File.Exists(path), $"{build} {executable} is not available.");

        var expansion = PsxSpriteExpansionReader.Read(File.ReadAllBytes(path!), out var reason);

        if (numerator is { } rowZero)
        {
            Assert.Equal(new PsxSpriteExpansion(10485, rowZero, denominator), expansion);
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
        Assert.Equal(new PsxSpriteExpansion(8192, 6553, 4096), PsxSpriteExpansionReader.Read(r11, out _));

        var pal = Patched(original, 0x80074AA0, 0x24050100); // addiu a1,zero,256 in the delay slot
        Assert.Equal(new PsxSpriteExpansion(10485, 6144, 4096), PsxSpriteExpansionReader.Read(pal, out _));

        var swapped = Patched(original, 0x800761BC, 0x8F8C113C); // lw t4,4412(gp): row 0 by PixelAspectX
        Assert.Null(PsxSpriteExpansionReader.Read(swapped, out var reason));
        Assert.Contains("view build at 0x800761A4 scales row 0 by 0x800B5930", reason, StringComparison.Ordinal);
    }
}
