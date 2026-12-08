// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads, for <see cref="PsxSpriteExpansionReader" />, the display mode a game draws levels in from its calls to
///     SetResolution: the width each <c>jal</c> passes in a0 and the height it passes in a1.
/// </summary>
/// <remarks>
///     <para>
///         An argument is the immediate of <c>addiu a0,zero,W</c> just before the jal, or of <c>addiu a1,zero,H</c>
///         in its delay slot. Otherwise it is the immediate of the nearest such load at most 32 words before the jal,
///         found by going back through straight-line code. The caller is refused when, before that load, the scan
///         meets another instruction that writes the register or any branch or jump; when the load itself sits in the
///         delay slot of a branch or jump; when any branch or jump of the image targets a word after the load up to
///         and including the jal, since another path could then reach the jal without the load; or when the jal's
///         delay slot writes the register. THPS1 final (SLUS_008.60) loads 640 for its front end at 0x8006B15C, nine
///         words before its jal at 0x8006B180, with 480 in the delay slot; the Spider-Man prototypes load both
///         arguments four and six words back.
///     </para>
///     <para>
///         A caller passing more than 256 lines sets an interlaced mode: the 640x480 front end of THPS1 and of its
///         1999-1-4 prototype. Every build on hand draws its levels in a non-interlaced mode of 240 or 256 lines, so
///         when at least one caller passes 256 lines or fewer the callers passing more are left out, and the rest
///         must agree. That is a rule drawn from the builds on hand, not a property of the code: the code does not
///         say which caller sets the mode levels are drawn in. A game whose only callers are interlaced keeps them,
///         and its mode is then the one they agree on. HARNESS.EXE of the 2000-2-4 Spider-Man disc is still refused,
///         because its callers pass 512x256 (0x800834F4) and 512x240 (0x80084618).
///     </para>
/// </remarks>
internal static class PsxSetResolutionCallers
{
    /// <summary>How many words before a jal an argument's load is looked for.</summary>
    private const int ScanWords = 32;

    /// <summary>The most lines a non-interlaced mode has; every level display on hand has 240 or 256.</summary>
    private const int NonInterlacedLines = 256;

    /// <summary><c>addiu rt,zero,imm</c> without its target register and immediate.</summary>
    private const uint LoadImmediate = 0x24000000;

    /// <summary>Keeps an instruction's opcode and registers and ignores its 16-bit immediate.</summary>
    private const uint UpperHalf = 0xFFFF0000;

    /// <summary>The register that carries the height.</summary>
    private const int A1 = 5;

    private const uint RegisterImmediateOpcode = 0x01;
    private const uint JumpOpcode = 0x02;
    private const uint LastBranchOpcode = 0x07;
    private const uint FirstCoprocessorOpcode = 0x10;
    private const uint LastCoprocessorOpcode = 0x13;

    /// <summary>The rs field of a coprocessor's BCzF and BCzT.</summary>
    private const int CoprocessorBranch = 8;

    private const uint JrFunction = 0x08;
    private const uint JalrFunction = 0x09;
    private const uint JumpIndexMask = 0x03FFFFFF;
    private const uint JumpRegionMask = 0xF0000000;

    /// <summary>Reads the one mode the callers of SetResolution pass, once interlaced callers are set aside.</summary>
    /// <param name="code">The executable's code.</param>
    /// <param name="entry">SetResolution's address.</param>
    /// <param name="width">The width every remaining caller passes.</param>
    /// <param name="height">The height every remaining caller passes.</param>
    /// <param name="reason">Why the mode is not established, naming the caller; empty when it is.</param>
    /// <returns>True when every caller's arguments are established and the remaining callers agree.</returns>
    internal static bool TryReadMode(PsxMipsCode code, uint entry, out int width, out int height, out string reason)
    {
        width = 0;
        height = 0;
        var call = (PsxMipsCode.JalOpcode << 26) | ((entry >> 2) & JumpIndexMask);
        bool[]? targets = null;
        var modes = new List<CallerMode>();
        for (var word = 0; word < code.Words; word++)
        {
            if (code[word] != call)
            {
                continue;
            }

            targets ??= BranchTargets(code);
            if (!TryReadArgument(code, word, PsxMipsCode.A0, targets, out var callWidth) ||
                !TryReadArgument(code, word, A1, targets, out var callHeight))
            {
                reason = $"SetResolution at 0x{entry:X8} is called at 0x{Address(code, word):X8} without " +
                         "immediate arguments, so the mode the game draws levels in is not established.";
                return false;
            }

            modes.Add(new CallerMode(word, callWidth, callHeight));
        }

        if (modes.Count == 0)
        {
            reason = $"SetResolution at 0x{entry:X8} is never called with jal.";
            return false;
        }

        // An interlaced mode is the front end's; levels use a non-interlaced one whenever a caller sets one.
        if (modes.Exists(static mode => mode.Height <= NonInterlacedLines))
        {
            modes.RemoveAll(static mode => mode.Height > NonInterlacedLines);
        }

        var first = modes[0];
        foreach (var mode in modes)
        {
            if (mode.Width != first.Width || mode.Height != first.Height)
            {
                reason = $"SetResolution at 0x{entry:X8} is called with {first.Width}x{first.Height} and, at " +
                         $"0x{Address(code, mode.Word):X8}, with {mode.Width}x{mode.Height}.";
                return false;
            }
        }

        width = first.Width;
        height = first.Height;
        if (width <= 0 || height <= 0)
        {
            reason = $"SetResolution at 0x{entry:X8} is called with {width}x{height}.";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>Reads the immediate an argument register holds at a jal.</summary>
    /// <param name="code">The executable's code.</param>
    /// <param name="call">The jal.</param>
    /// <param name="register">a0 for the width, a1 for the height.</param>
    /// <param name="targets">Every word a branch or jump of the image targets.</param>
    /// <param name="value">The immediate, when it is established.</param>
    /// <returns>True when one load of an immediate reaches the jal on every path.</returns>
    private static bool TryReadArgument(PsxMipsCode code, int call, int register, bool[] targets, out int value)
    {
        value = 0;
        if (call + 1 >= code.Words)
        {
            return false;
        }

        var load = LoadImmediate | ((uint)register << 16);
        var delay = code[call + 1];
        var expected = register == PsxMipsCode.A0 ? call - 1 : call + 1;
        if (expected >= 0 && (code[expected] & UpperHalf) == load)
        {
            value = PsxMipsCode.Immediate(code[expected]);
            // The delay slot runs before SetResolution, so a write to a0 there replaces the width.
            return expected == call + 1 || !PsxMipsCode.Writes(delay, register);
        }

        if (PsxMipsCode.Writes(delay, register))
        {
            return false;
        }

        for (var word = call - 1; word >= Math.Max(0, call - ScanWords); word--)
        {
            var instruction = code[word];
            if ((instruction & UpperHalf) == load)
            {
                value = PsxMipsCode.Immediate(instruction);
                return (word == 0 || !IsBranchOrJump(code[word - 1])) && !IsTargetAfter(targets, word, call);
            }

            if (PsxMipsCode.Writes(instruction, register) || IsBranchOrJump(instruction))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>Whether a branch or jump of the image targets a word after a load, up to and including the jal.</summary>
    private static bool IsTargetAfter(bool[] targets, int load, int call)
    {
        for (var word = load + 1; word <= call; word++)
        {
            if (targets[word])
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Marks every word of the image that a branch, <c>j</c> or <c>jal</c> targets.</summary>
    /// <remarks>
    ///     Every word is decoded, data included, so a data word that reads as a branch can only refuse a caller. The
    ///     targets of <c>jr</c> and <c>jalr</c> are not known.
    /// </remarks>
    private static bool[] BranchTargets(PsxMipsCode code)
    {
        var targets = new bool[code.Words];
        for (var word = 0; word < code.Words; word++)
        {
            var instruction = code[word];
            var opcode = instruction >> 26;
            long target;
            if (opcode is JumpOpcode or PsxMipsCode.JalOpcode)
            {
                var next = unchecked(code.LoadAddress + (uint)word * 4 + 4);
                var address = (next & JumpRegionMask) | ((instruction & JumpIndexMask) << 2);
                target = address < code.LoadAddress ? -1L : (address - code.LoadAddress) / 4L;
            }
            else if (IsConditionalBranch(instruction))
            {
                target = word + 1L + PsxMipsCode.Immediate(instruction);
            }
            else
            {
                continue;
            }

            if (target >= 0 && target < code.Words)
            {
                targets[target] = true;
            }
        }

        return targets;
    }

    /// <summary>Whether an instruction is a branch, a jump or a jump through a register.</summary>
    private static bool IsBranchOrJump(uint instruction)
    {
        var opcode = instruction >> 26;
        return IsConditionalBranch(instruction) || opcode is JumpOpcode or PsxMipsCode.JalOpcode ||
               (opcode == 0 && (instruction & 0x3F) is JrFunction or JalrFunction);
    }

    /// <summary>Whether an instruction is a conditional branch: bltz and its kin, beq, bne, blez, bgtz, or BCzF/BCzT.</summary>
    private static bool IsConditionalBranch(uint instruction)
    {
        var opcode = instruction >> 26;
        return opcode == RegisterImmediateOpcode || opcode is >= PsxMipsCode.BeqOpcode and <= LastBranchOpcode ||
               (opcode is >= FirstCoprocessorOpcode and <= LastCoprocessorOpcode &&
                PsxMipsCode.Field(instruction, 21) == CoprocessorBranch);
    }

    private static uint Address(PsxMipsCode code, int word) => unchecked(code.LoadAddress + (uint)word * 4);

    /// <summary>The mode one jal passes.</summary>
    private readonly record struct CallerMode(int Word, int Width, int Height);
}
