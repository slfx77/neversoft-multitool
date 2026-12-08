// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;
using static NeversoftMultitool.Tests.Core.Formats.Mesh.Psx.PsxSpriteExpansionImage;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads the mode the callers of SetResolution pass in hand-assembled images: arguments loaded in place or a few
///     words before the jal on straight-line code, the scans that are refused, and interlaced callers left out beside
///     non-interlaced ones. The image's own caller at <see cref="PsxSpriteExpansionImage.CallerWord" /> passes 512x240
///     unless a test clears it; the caller under test sits at <see cref="PsxSpriteExpansionImage.SpareWord" />.
/// </summary>
public sealed class PsxSetResolutionCallersTests
{
    /// <summary><c>addu a0,s0,zero</c>: a write to a0 that is not an immediate.</summary>
    private const uint MoveA0 = 0x02002021;

    /// <summary>
    ///     THPS1 final's shape: W loaded nine words before the jal, H in the delay slot. As the only caller its mode
    ///     is the one read, and the reader gives the expansion of that mode.
    /// </summary>
    [Fact]
    public void AWidthLoadedWordsBeforeTheJalIsRead()
    {
        var code = Code();
        Clear(code, CallerWord, 3);
        // addiu a0,zero,512; lui at; sw v0,(at); lw v1,168(s5); addiu v0,zero,-1; lui at; sw v1,(at); lui at;
        // sw v0,(at); jal SetResolution; addiu a1,zero,256
        Place(code, SpareWord,
        [
            LoadA0(512), 0x3C018002, 0xAC220100, 0x8EA300A8, 0x2402FFFF, 0x3C018002, 0xAC2300FC, 0x3C018002,
            0xAC2200F8, Jal(BodyWord), LoadA1(256)
        ]);

        Assert.Equal("512x256", Mode(code, out var reason));
        Assert.Equal(string.Empty, reason);
        Assert.Equal(new PsxSpriteExpansion(10485, 6144, 4096), PsxSpriteExpansionReader.Read(Image(code), out _));
    }

    /// <summary>
    ///     The Spider-Man prototypes' shape: W six words and H four words before the jal, with a store of an unrelated
    ///     register in the delay slot.
    /// </summary>
    [Fact]
    public void BothArgumentsLoadedBeforeTheJalAreRead()
    {
        var code = Code();
        Clear(code, CallerWord, 3);
        // addiu a0,zero,512; lhu v1,3276(gp); addiu a1,zero,240; sw s5,3300(gp); sw s4,3296(gp); sw a2,3340(gp);
        // jal SetResolution; sh v1,10(s4)
        Place(code, SpareWord,
            [LoadA0(512), 0x97830CCC, LoadA1(240), 0xAF950CE4, 0xAF940CE0, 0xAF860D0C, Jal(BodyWord), 0xA683000A]);

        Assert.Equal("512x240", Mode(code, out _));
    }

    /// <summary>
    ///     A load reached through straight-line code within 32 words is read. A write to the register, a branch or
    ///     jump between the load and the jal, a load in a branch's delay slot, a delay slot that writes the register,
    ///     and a load further back than 32 words each refuse the caller.
    /// </summary>
    /// <param name="shape">The words placed at the spare word, named.</param>
    /// <param name="accepted">Whether the caller's arguments are established.</param>
    [Theory]
    [InlineData("straight", true)]
    [InlineData("thirty-two-back", true)]
    [InlineData("write-between", false)]
    [InlineData("branch-between", false)]
    [InlineData("load-in-delay-slot", false)]
    [InlineData("delay-slot-writes-width", false)]
    [InlineData("width-in-place-delay-slot-writes-it", false)]
    [InlineData("thirty-three-back", false)]
    public void OnlyAStraightLineLoadIsRead(string shape, bool accepted)
    {
        uint[] words = shape switch
        {
            "straight" => [LoadA0(512), Nop, Nop, Nop, Jal(BodyWord), LoadA1(240)],
            "thirty-two-back" => [LoadA0(512), .. Enumerable.Repeat(Nop, 31), Jal(BodyWord), LoadA1(240)],
            "write-between" => [LoadA0(512), MoveA0, Nop, Nop, Jal(BodyWord), LoadA1(240)],
            // bnez t0,+4 with a no-op in its delay slot
            "branch-between" => [LoadA0(512), 0x15000004, Nop, Nop, Jal(BodyWord), LoadA1(240)],
            // bnez t0,+8 with the load in its delay slot
            "load-in-delay-slot" => [0x15000008, LoadA0(512), Nop, Nop, Jal(BodyWord), LoadA1(240)],
            "delay-slot-writes-width" => [LoadA0(512), LoadA1(240), Nop, Jal(BodyWord), MoveA0],
            "width-in-place-delay-slot-writes-it" => [LoadA1(240), LoadA0(512), Jal(BodyWord), MoveA0],
            "thirty-three-back" => [LoadA0(512), .. Enumerable.Repeat(Nop, 32), Jal(BodyWord), LoadA1(240)],
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
        var code = Code();
        Place(code, SpareWord, words);
        var call = SpareWord + Array.IndexOf(words, Jal(BodyWord));

        var mode = Mode(code, out var reason);

        if (accepted)
        {
            Assert.Equal("512x240", mode);
            return;
        }

        Assert.Null(mode);
        Assert.Contains($"is called at 0x{Address(call):X8} without immediate arguments", reason,
            StringComparison.Ordinal);
    }

    /// <summary>
    ///     A branch or jump anywhere in the image that targets a word after the load, up to and including the jal,
    ///     lets another path reach the jal without the load, so the caller is refused. One that targets the load
    ///     itself does not.
    /// </summary>
    /// <param name="targetOffset">The target, in words after the load; 3 is the jal.</param>
    /// <param name="jump">Whether the far transfer is <c>j</c> rather than <c>beq zero,zero</c>.</param>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(0, true)]
    [InlineData(2, true)]
    public void ALabelBetweenTheLoadAndTheJalRefusesTheCaller(int targetOffset, bool jump)
    {
        const int Far = SpareWord + 10;
        var code = Code();
        Place(code, SpareWord, [LoadA0(512), Nop, Nop, Jal(BodyWord), LoadA1(240)]);
        var target = SpareWord + targetOffset;
        code[Far] = jump
            ? 0x08000000u | ((Address(target) >> 2) & 0x03FFFFFF)
            : 0x10000000u | (ushort)(short)(target - (Far + 1));

        var mode = Mode(code, out var reason);

        if (targetOffset == 0)
        {
            Assert.Equal("512x240", mode);
            return;
        }

        Assert.Null(mode);
        Assert.Contains($"is called at 0x{Address(SpareWord + 3):X8} without immediate arguments", reason,
            StringComparison.Ordinal);
    }

    /// <summary>
    ///     A caller passing more than 256 lines, such as THPS1's 640x480 front end, is left out beside callers of a
    ///     non-interlaced mode, wherever it sits, and the level mode is read.
    /// </summary>
    /// <param name="interlacedFirst">Whether the 640x480 caller comes before the 512x240 ones.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInterlacedCallerBesideLevelModesIsLeftOut(bool interlacedFirst)
    {
        var code = interlacedFirst ? Code(640, 480) : Code();
        Place(code, SpareWord, interlacedFirst ? Caller(512, 240) : Caller(640, 480));
        Place(code, SpareWord + 8, Caller(512, 240));

        Assert.Equal("512x240", Mode(code, out _));
        Assert.Equal(new PsxSpriteExpansion(10485, 6553, 4096), PsxSpriteExpansionReader.Read(Image(code), out _));
    }

    /// <summary>The callers left once the interlaced ones are set aside must still agree.</summary>
    [Fact]
    public void TheLevelModesMustStillAgree()
    {
        var code = Code();
        Place(code, SpareWord, Caller(640, 480));
        Place(code, SpareWord + 8, Caller(512, 256));

        Assert.Null(Mode(code, out var reason));
        Assert.Equal($"SetResolution at 0x{Address(BodyWord):X8} is called with 512x240 and, at " +
                     $"0x{Address(SpareWord + 9):X8}, with 512x256.", reason);
    }

    /// <summary>
    ///     When every caller is interlaced none is left out. One 640x480 caller is read as such; it gives
    ///     PixelAspectX = PixelAspectY = 4096, so the reader gives an expansion with s = 1. One 512x480 caller gives
    ///     PixelAspectX 5120 and no expansion, and interlaced callers that disagree give none.
    /// </summary>
    [Fact]
    public void OnlyInterlacedCallersAreAllKept()
    {
        var frontEnd = Code(640, 480);
        Assert.Equal("640x480", Mode(frontEnd, out _));
        Assert.Equal(new PsxSpriteExpansion(10485, 4096, 4096), PsxSpriteExpansionReader.Read(Image(frontEnd), out _));

        Assert.Null(PsxSpriteExpansionReader.Read(Image(Code(512, 480)), out var reason));
        Assert.Contains("is called with 512x480, which gives PixelAspectX 5120", reason, StringComparison.Ordinal);

        var two = Code(640, 480);
        Place(two, SpareWord, Caller(512, 480));
        Assert.Null(Mode(two, out reason));
        Assert.Contains($"is called with 640x480 and, at 0x{Address(SpareWord + 1):X8}, with 512x480", reason,
            StringComparison.Ordinal);
    }

    /// <summary>Reads the mode of the image's SetResolution at <see cref="PsxSpriteExpansionImage.BodyWord" />.</summary>
    /// <param name="code">The code words.</param>
    /// <param name="reason">Why the mode is not established; empty when it is.</param>
    /// <returns>The mode as WxH, or null.</returns>
    private static string? Mode(uint[] code, out string reason)
    {
        var image = Image(code);
        return PsxSetResolutionCallers.TryReadMode(new PsxMipsCode(image), Address(BodyWord), out var width,
            out var height, out reason)
            ? $"{width}x{height}"
            : null;
    }
}
