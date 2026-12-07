// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads <see cref="PsxSpriteExpansion" /> from a PlayStation executable by matching, in its own code, the three
///     places that establish it: the sprite branch of BlockVertices with its handler, SetResolution with its callers,
///     and the camera's view build. No value is searched for by itself.
/// </summary>
/// <remarks>
///     <para>
///         The branch is <c>lh t0,6(a0); addiu a0,8; addiu a1,-1; RTPS; andi t0,0x10; bnez t0,H</c> and must occur
///         exactly once. At H the handler must start <c>addiu a0,-8; addiu a1,1; addiu t0,zero,R11; ctc2 t0,$0;
///         ctc2 zero,$1; addiu t0,zero,4096; ctc2 t0,$2; ctc2 zero,$3; ctc2 t0,$4; ctc2 zero,$24; ctc2 zero,$25</c>
///         (Spider-Man final: branch 0x8007C37C, handler 0x8007C090). Every PS1 executable of every build on hand
///         that has the branch holds R11 = 10485.
///     </para>
///     <para>
///         SetResolution(W, H) stores W and H, then, when 4H &lt; 3W, PixelAspectX = 4096 and
///         PixelAspectY = (3W &lt;&lt; 12) / 4H, and otherwise PixelAspectY = 4096 and
///         PixelAspectX = (H &lt;&lt; 14) / 3W (Spider-Man final 0x80074B20). Its 29 words must occur once. Every
///         jal to it must load W with <c>addiu a0,zero,W</c> just before and H with <c>addiu a1,zero,H</c> in the
///         delay slot, and all callers must agree, or the mode the game draws levels in is not established. That
///         refuses the Spider-Man prototypes of 1999-12-15, 2000-4-29 and 2000-6-12 and HARNESS.EXE of 2000-2-4,
///         THPS2's SLUS_900.86 and demo PSX.EXE (each with a caller passing registers) and THPS1 and its prototype
///         (a caller passing 480 lines through a register). Apocalypse has no such body.
///     </para>
///     <para>
///         The view build copies the camera's inverse rows at +84, +90 and +96 to +116, +122 and +128, multiplying
///         the first by one global and the second by another, both loaded gp-relative (Spider-Man final
///         0x800761A4-0x8007621C, with <c>addiu s0,base,84</c> eight words before it). gp is the one value the code
///         sets with <c>lui gp</c> followed by <c>addiu gp</c> or <c>ori gp</c>. At least one view build must be found,
///         and every one must multiply row 0 by the global SetResolution writes as PixelAspectY and row 1 by the one
///         it writes as PixelAspectX. THPS2 final, THPS3 and THPS4 each have two, which agree.
///     </para>
/// </remarks>
internal static class PsxSpriteExpansionReader
{
    /// <summary>The PS-X EXE header size; the code and data of the image start here.</summary>
    private const int CodeOffset = 0x800;

    /// <summary>The header field holding the address the image is loaded at.</summary>
    private const int LoadAddressOffset = 0x18;

    /// <summary>Fixed-point one: the handler's middle diagonal, and the PixelAspectX the corner rule needs.</summary>
    private const int FixedOne = 4096;

    private const uint Exact = 0xFFFFFFFF;

    /// <summary>Keeps an instruction's opcode and registers and ignores its 16-bit immediate.</summary>
    private const uint AnyImmediate = 0xFFFF0000;

    /// <summary>Clears an I-type instruction's rs field, the base register of the view build's pointers.</summary>
    private const uint AnyBaseRegister = 0xFC1FFFFF;

    private const uint JalOpcode = 0x0C000000;
    private const uint JumpTargetMask = 0x03FFFFFF;
    private const uint LoadA0Immediate = 0x24040000;
    private const uint LoadA1Immediate = 0x24050000;
    private const uint LuiGp = 0x3C1C0000;
    private const uint AddiuGp = 0x279C0000;
    private const uint OriGp = 0x379C0000;

    /// <summary><c>addu t2,zero,zero</c>: the view build's row counter.</summary>
    private const uint ViewRowCounter = 0x00005021;

    /// <summary><c>addiu s0,base,84</c> without its base register: the source pointer at the inverse's first row.</summary>
    private const uint ViewSourceRowZero = 0x24100054;

    /// <summary>How many words before the view build's row counter its source pointer is set.</summary>
    private const int ViewSourceRowDistance = 8;

    /// <summary>The word of the sprite handler that loads R11.</summary>
    private const int HandlerR11Word = 2;

    /// <summary>The lui of SetResolution's store of 4096 to PixelAspectX when 4H &lt; 3W.</summary>
    private const int BodyAspectXWord = 14;

    /// <summary>The lui of SetResolution's store of the quotient to PixelAspectY when 4H &lt; 3W.</summary>
    private const int BodyAspectYWord = 16;

    /// <summary>The lui of SetResolution's store of 4096 to PixelAspectY otherwise.</summary>
    private const int BodyOtherAspectYWord = 23;

    /// <summary>The lui of SetResolution's store of the quotient to PixelAspectX otherwise.</summary>
    private const int BodyOtherAspectXWord = 25;

    /// <summary><c>lh t0,6(a0); addiu a0,8; addiu a1,-1; RTPS; andi t0,0x10; bnez t0,H</c>.</summary>
    private static readonly CodeWord[] SpriteBranch =
    [
        new(0x84880006, Exact), new(0x24840008, Exact), new(0x24A5FFFF, Exact), new(0x4A180001, Exact),
        new(0x31080010, Exact), new(0x15000000, AnyImmediate)
    ];

    /// <summary>The sprite handler's first eleven words; the third loads R11.</summary>
    private static readonly CodeWord[] SpriteHandler =
    [
        new(0x2484FFF8, Exact), new(0x24A50001, Exact), new(0x24080000, AnyImmediate), new(0x48C80000, Exact),
        new(0x48C00800, Exact), new(0x24081000, Exact), new(0x48C81000, Exact), new(0x48C01800, Exact),
        new(0x48C82000, Exact), new(0x48C0C000, Exact), new(0x48C0C800, Exact)
    ];

    /// <summary><c>sll v0,a0,1; addu a2,v0,a0; lui at; sw a0,(at); sll a0,a1,2; sltu v1,a0,a2</c>.</summary>
    private static readonly CodeWord[] SetResolutionStart =
    [
        new(0x00041040, Exact), new(0x00443021, Exact), new(0x3C010000, AnyImmediate), new(0xAC240000, AnyImmediate),
        new(0x00052080, Exact), new(0x0086182B, Exact)
    ];

    /// <summary>SetResolution's whole body, with the global addresses of its lui/sw pairs left open.</summary>
    private static readonly CodeWord[] SetResolutionBody =
    [
        .. SetResolutionStart,
        new(0x3C010000, AnyImmediate), new(0xAC250000, AnyImmediate), new(0x1060000B, Exact), new(0x00051380, Exact),
        new(0x00061300, Exact), new(0x0044001B, Exact), new(0x00001012, Exact), new(0x24031000, Exact),
        new(0x3C010000, AnyImmediate), new(0xAC230000, AnyImmediate), new(0x3C010000, AnyImmediate),
        new(0xAC220000, AnyImmediate), new(0x03E00008, Exact), new(0x00000000, Exact), new(0x0046001B, Exact),
        new(0x00001012, Exact), new(0x24031000, Exact), new(0x3C010000, AnyImmediate), new(0xAC230000, AnyImmediate),
        new(0x3C010000, AnyImmediate), new(0xAC220000, AnyImmediate), new(0x03E00008, Exact), new(0x00000000, Exact)
    ];

    /// <summary>
    ///     <c>addiu t1,base,128; addiu t0,base,96; addiu a3,base,122; addiu a2,base,90; addiu a1,base,116</c> without
    ///     their shared base register.
    /// </summary>
    private static readonly uint[] ViewRowPointers = [0x24090080, 0x24080060, 0x2407007A, 0x2406005A, 0x24050074];

    /// <summary>
    ///     <c>lw t4,(gp); lw t3,(gp)</c>, then the loop: row 0 times t4 and row 1 times t3, each shifted right by 12,
    ///     and row 2 copied, three halfwords each.
    /// </summary>
    private static readonly CodeWord[] ViewRowLoop =
    [
        new(0x8F8C0000, AnyImmediate), new(0x8F8B0000, AnyImmediate),
        new(0x86020000, Exact), new(0x00000000, Exact), new(0x004C0018, Exact), new(0x00001012, Exact),
        new(0x00021303, Exact), new(0xA4A20000, Exact), new(0x84C30000, Exact), new(0x00000000, Exact),
        new(0x006B0018, Exact), new(0x26100002, Exact), new(0x254A0001, Exact), new(0x24C60002, Exact),
        new(0x24A50002, Exact), new(0x29420003, Exact), new(0x00001812, Exact), new(0x00031B03, Exact),
        new(0xA4E30000, Exact), new(0x95040000, Exact), new(0x25080002, Exact), new(0x24E70002, Exact),
        new(0xA5240000, Exact), new(0x1440FFEA, Exact), new(0x25290002, Exact)
    ];

    /// <summary>Reads the sprite expansion constants from one executable image.</summary>
    /// <param name="executable">The whole executable file.</param>
    /// <param name="reason">Why there is no expansion, naming the place that failed; empty when one is read.</param>
    /// <returns>The constants, or null when the image is not a PS-X EXE or any of the three places is not matched.</returns>
    internal static PsxSpriteExpansion? Read(ReadOnlySpan<byte> executable, out string reason)
    {
        if (!PsxEngineProfile.HasMagic(executable) || executable.Length <= CodeOffset)
        {
            reason = "The file is not a PS-X EXE image.";
            return null;
        }

        var loadAddress = BinaryPrimitives.ReadUInt32LittleEndian(executable[LoadAddressOffset..]);
        var code = executable[CodeOffset..];
        if (!TryReadR11(code, loadAddress, out var r11, out reason) ||
            !TryReadDisplayMode(code, loadAddress, out var mode, out reason) ||
            !TryMatchViewBuilds(code, loadAddress, mode, out reason))
        {
            return null;
        }

        return new PsxSpriteExpansion(r11, FixedOne, mode.PixelAspectY);
    }

    /// <summary>Finds the one sprite branch of BlockVertices and reads R11 from the handler it leads to.</summary>
    private static bool TryReadR11(ReadOnlySpan<byte> code, uint loadAddress, out int r11, out string reason)
    {
        r11 = 0;
        var branches = FindAll(code, SpriteBranch);
        if (branches.Count != 1)
        {
            reason = branches.Count == 0
                ? "The executable has no BlockVertices sprite branch."
                : $"The executable has {branches.Count} BlockVertices sprite branches, not one.";
            return false;
        }

        var branch = branches[0] + SpriteBranch.Length - 1;
        var handler = branch + 1 + (short)(Word(code, branch) & 0xFFFF);
        if (!Matches(code, handler, SpriteHandler))
        {
            reason = $"The BlockVertices sprite branch at 0x{Address(loadAddress, branch):X8} does not lead to the " +
                     "sprite handler.";
            return false;
        }

        r11 = (short)(Word(code, handler + HandlerR11Word) & 0xFFFF);
        if (r11 <= 0)
        {
            reason = $"The sprite handler at 0x{Address(loadAddress, handler):X8} loads R11 = {r11}.";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>
    ///     Finds the one SetResolution body, the mode all its callers pass, and the two pixel aspect globals it writes,
    ///     and computes them as the body does.
    /// </summary>
    private static bool TryReadDisplayMode(ReadOnlySpan<byte> code, uint loadAddress, out DisplayMode mode,
        out string reason)
    {
        mode = default;
        var starts = FindAll(code, SetResolutionStart);
        if (starts.Count != 1)
        {
            reason = starts.Count == 0
                ? "The executable has no SetResolution body."
                : $"The executable has {starts.Count} SetResolution bodies, not one.";
            return false;
        }

        var body = starts[0];
        var entry = Address(loadAddress, body);
        if (!Matches(code, body, SetResolutionBody))
        {
            reason = $"SetResolution at 0x{entry:X8} does not have the body that writes the two pixel aspect globals.";
            return false;
        }

        var aspectX = GlobalAddress(code, body + BodyAspectXWord);
        var aspectY = GlobalAddress(code, body + BodyAspectYWord);
        if (aspectX == aspectY || GlobalAddress(code, body + BodyOtherAspectXWord) != aspectX ||
            GlobalAddress(code, body + BodyOtherAspectYWord) != aspectY)
        {
            reason = $"SetResolution at 0x{entry:X8} does not write PixelAspectX and PixelAspectY to two globals " +
                     "consistently in its two branches.";
            return false;
        }

        if (!TryReadCallerMode(code, loadAddress, entry, out var width, out var height, out reason))
        {
            return false;
        }

        // As the body computes it: the quotient goes to the global of the shorter side, 4096 to the other.
        var threeWidth = 3 * width;
        var fourHeight = 4 * height;
        var pixelAspectX = fourHeight < threeWidth ? FixedOne : (height << 14) / threeWidth;
        var pixelAspectY = fourHeight < threeWidth ? (threeWidth << 12) / fourHeight : FixedOne;
        if (pixelAspectX != FixedOne)
        {
            reason = $"SetResolution at 0x{entry:X8} is called with {width}x{height}, which gives PixelAspectX " +
                     $"{pixelAspectX}; the sprite corner rule holds only for 4096.";
            return false;
        }

        mode = new DisplayMode(aspectX, aspectY, pixelAspectY);
        return true;
    }

    /// <summary>Reads the mode every jal to SetResolution passes as immediates.</summary>
    private static bool TryReadCallerMode(ReadOnlySpan<byte> code, uint loadAddress, uint entry, out int width,
        out int height, out string reason)
    {
        width = 0;
        height = 0;
        var call = JalOpcode | ((entry >> 2) & JumpTargetMask);
        var wordCount = WordCount(code);
        var calls = 0;
        for (var word = 0; word < wordCount; word++)
        {
            if (Word(code, word) != call)
            {
                continue;
            }

            // A jal at either end of the image has no word before it or no delay slot, so it reads as no immediate.
            var before = word > 0 ? Word(code, word - 1) : 0;
            var delay = word + 1 < wordCount ? Word(code, word + 1) : 0;
            if ((before & AnyImmediate) != LoadA0Immediate || (delay & AnyImmediate) != LoadA1Immediate)
            {
                reason = $"SetResolution at 0x{entry:X8} is called at 0x{Address(loadAddress, word):X8} without " +
                         "immediate arguments, so the mode the game draws levels in is not established.";
                return false;
            }

            int callWidth = (short)(before & 0xFFFF);
            int callHeight = (short)(delay & 0xFFFF);
            if (calls > 0 && (callWidth != width || callHeight != height))
            {
                reason = $"SetResolution at 0x{entry:X8} is called with {width}x{height} and, at " +
                         $"0x{Address(loadAddress, word):X8}, with {callWidth}x{callHeight}.";
                return false;
            }

            width = callWidth;
            height = callHeight;
            calls++;
        }

        if (calls == 0 || width <= 0 || height <= 0)
        {
            reason = calls == 0
                ? $"SetResolution at 0x{entry:X8} is never called with jal."
                : $"SetResolution at 0x{entry:X8} is called with {width}x{height}.";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>
    ///     Checks that the executable has at least one camera view build and that every one scales row 0 by the
    ///     PixelAspectY global and row 1 by the PixelAspectX global.
    /// </summary>
    private static bool TryMatchViewBuilds(ReadOnlySpan<byte> code, uint loadAddress, DisplayMode mode,
        out string reason)
    {
        if (!TryReadGp(code, out var gp, out reason))
        {
            return false;
        }

        var wordCount = WordCount(code);
        var builds = 0;
        for (var word = ViewSourceRowDistance;
             word + 1 + ViewRowPointers.Length + ViewRowLoop.Length <= wordCount;
             word++)
        {
            if (!IsViewBuild(code, word))
            {
                continue;
            }

            builds++;
            var loop = word + 1 + ViewRowPointers.Length;
            var rowZeroScale = GpAddress(gp, Word(code, loop));
            var rowOneScale = GpAddress(gp, Word(code, loop + 1));
            if (rowZeroScale != mode.PixelAspectYAddress || rowOneScale != mode.PixelAspectXAddress)
            {
                reason = $"The camera view build at 0x{Address(loadAddress, word):X8} scales row 0 by " +
                         $"0x{rowZeroScale:X8} and row 1 by 0x{rowOneScale:X8}, not by the pixel aspect globals " +
                         $"0x{mode.PixelAspectYAddress:X8} and 0x{mode.PixelAspectXAddress:X8}.";
                return false;
            }
        }

        reason = builds == 0 ? "The executable has no camera view build." : string.Empty;
        return builds > 0;
    }

    /// <summary>Whether the camera view build starts at a word: its row counter, five row pointers and the loop.</summary>
    private static bool IsViewBuild(ReadOnlySpan<byte> code, int word)
    {
        if (Word(code, word) != ViewRowCounter)
        {
            return false;
        }

        var baseRegister = Word(code, word + 1) & ~AnyBaseRegister;
        for (var row = 0; row < ViewRowPointers.Length; row++)
        {
            if (Word(code, word + 1 + row) != (ViewRowPointers[row] | baseRegister))
            {
                return false;
            }
        }

        return Word(code, word - ViewSourceRowDistance) == (ViewSourceRowZero | baseRegister) &&
               Matches(code, word + 1 + ViewRowPointers.Length, ViewRowLoop);
    }

    /// <summary>Reads the value the code sets gp to; every <c>lui gp</c> with its low half must agree.</summary>
    private static bool TryReadGp(ReadOnlySpan<byte> code, out uint gp, out string reason)
    {
        uint? found = null;
        var wordCount = WordCount(code);
        for (var word = 0; word + 1 < wordCount; word++)
        {
            var upper = Word(code, word);
            var lower = Word(code, word + 1);
            var lowerOpcode = lower & AnyImmediate;
            if ((upper & AnyImmediate) != LuiGp || (lowerOpcode != AddiuGp && lowerOpcode != OriGp))
            {
                continue;
            }

            var value = lowerOpcode == AddiuGp
                ? unchecked((upper << 16) + (uint)(short)(lower & 0xFFFF))
                : (upper << 16) | (lower & 0xFFFF);
            if (found is { } other && other != value)
            {
                gp = 0;
                reason = $"The executable sets gp to both 0x{other:X8} and 0x{value:X8}.";
                return false;
            }

            found = value;
        }

        gp = found ?? 0;
        reason = found is null ? "The executable never sets gp." : string.Empty;
        return found is not null;
    }

    /// <summary>Every word at which a pattern starts.</summary>
    private static List<int> FindAll(ReadOnlySpan<byte> code, CodeWord[] pattern)
    {
        var found = new List<int>();
        var last = WordCount(code) - pattern.Length;
        for (var word = 0; word <= last; word++)
        {
            if (Matches(code, word, pattern))
            {
                found.Add(word);
            }
        }

        return found;
    }

    /// <summary>Whether a pattern starts at a word; false when it would leave the image.</summary>
    private static bool Matches(ReadOnlySpan<byte> code, int word, CodeWord[] pattern)
    {
        if (word < 0 || word > WordCount(code) - pattern.Length)
        {
            return false;
        }

        for (var index = 0; index < pattern.Length; index++)
        {
            if ((Word(code, word + index) & pattern[index].Mask) != pattern[index].Value)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The address a <c>lui at,hi; sw r,lo(at)</c> pair stores to.</summary>
    private static uint GlobalAddress(ReadOnlySpan<byte> code, int lui) =>
        unchecked((Word(code, lui) << 16) + (uint)(short)(Word(code, lui + 1) & 0xFFFF));

    /// <summary>The address a gp-relative load reads.</summary>
    private static uint GpAddress(uint gp, uint load) => unchecked(gp + (uint)(short)(load & 0xFFFF));

    private static uint Address(uint loadAddress, int word) => unchecked(loadAddress + (uint)word * 4);

    private static int WordCount(ReadOnlySpan<byte> code) => code.Length / 4;

    private static uint Word(ReadOnlySpan<byte> code, int word) =>
        BinaryPrimitives.ReadUInt32LittleEndian(code.Slice(word * 4, 4));

    /// <summary>One instruction of a pattern: the bits that must equal <see cref="Value" /> under <see cref="Mask" />.</summary>
    private readonly record struct CodeWord(uint Value, uint Mask);

    /// <summary>The two pixel aspect globals SetResolution writes, and the PixelAspectY its callers' mode gives.</summary>
    private readonly record struct DisplayMode(uint PixelAspectXAddress, uint PixelAspectYAddress, int PixelAspectY);
}
