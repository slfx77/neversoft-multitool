// SPDX-License-Identifier: 0BSD

using static NeversoftMultitool.Core.Formats.Mesh.Psx.PsxSpiderManViewerLightRule;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads the type switch that follows the lit-face rule in the Spider-Man character viewer's figure constructor,
///     for the figure types the viewer lights whatever their faces.
/// </summary>
/// <remarks>
///     Right after the rule (<see cref="PsxSpiderManViewerLightRule" />) the constructor switches on the item's type
///     (<c>lhu type,0x34(item)</c>, then pairs <c>addiu k,zero,K; beq type,k,case</c>). In Enter Electro one case
///     lights its figure whatever its faces: type 334, the mercenary, ORs 0x480 into the flags with no lit-face test
///     and keeps the default light (prototype and final shell+0x372C-0x374C, rev1 shell+0x3770-0x3790). The final's
///     and the 2000-6-12 prototype's switches (shell+0x53DC and shell+0x20E0) have no such case. Only a case reached
///     by an equality comparison is read; a case reached by a range test is not.
/// </remarks>
internal static class PsxSpiderManViewerTypeSwitch
{
    /// <summary>The item's 16-bit figure type, which the constructor switches on after the light store.</summary>
    private const int ItemTypeOffset = 0x34;

    /// <summary>How many words after the light store's block the type may be loaded.</summary>
    private const int TypeLoadWindowWords = 4;

    /// <summary>How many words after the type load the switch's comparisons may run.</summary>
    private const int SwitchWindowWords = 96;

    /// <summary>The most words a case block is read for its flag store.</summary>
    private const int CaseWindowWords = 16;

    /// <summary>The first of the branch and jump opcodes: bltz and bgez; j, jal, beq, bne and blez follow.</summary>
    private const uint RegimmOpcode = 0x01;

    private const uint JalOpcode = 0x03;

    /// <summary>The last of the branch and jump opcodes.</summary>
    private const uint BgtzOpcode = 0x07;

    /// <summary>The first of the opcodes that compute into rt from an immediate; lui is the last.</summary>
    private const uint AddiOpcode = 0x08;

    /// <summary>The first of the opcodes that load into rt.</summary>
    private const uint LbOpcode = 0x20;

    /// <summary>The last of the opcodes that load into rt.</summary>
    private const uint LwrOpcode = 0x26;

    private const uint JrFunction = 0x08;
    private const uint JalrFunction = 0x09;

    /// <summary>
    ///     The figure types whose case loads the item flags, ORs 0x480 into them and stores them back before any branch
    ///     or jump.
    /// </summary>
    /// <param name="shell">The whole shell.bin.</param>
    /// <param name="item">The register that holds the item at the rule's site.</param>
    /// <param name="blockEnd">The word the rule's guarded light store ends at.</param>
    /// <returns>The types in ascending order; none when the switch is not found or no case lights its figure.</returns>
    internal static int[] ReadAlwaysLitTypes(ReadOnlySpan<byte> shell, int item, int blockEnd)
    {
        var words = shell.Length / 4;
        var typeLoad = None;
        for (var word = blockEnd; word < Math.Min(words, blockEnd + TypeLoadWindowWords); word++)
        {
            var instruction = Word(shell, word);
            if (Opcode(instruction) == LhuOpcode && (int)Rs(instruction) == item &&
                SignedImmediate(instruction) == ItemTypeOffset)
            {
                typeLoad = word;
                break;
            }
        }

        if (typeLoad == None)
        {
            return [];
        }

        var type = Rt(Word(shell, typeLoad));
        var firstCase = words;
        var types = new SortedSet<int>();
        for (var word = typeLoad + 1;
             word + 1 < words && word < typeLoad + 1 + SwitchWindowWords && word < firstCase;
             word++)
        {
            var compare = Word(shell, word);
            if (Writes(compare, type))
            {
                break;
            }

            var branch = Word(shell, word + 1);
            if (Opcode(compare) != AddiuOpcode || Rs(compare) != 0 || Rt(compare) == type ||
                Opcode(branch) != BeqOpcode || !Compares(branch, type, Rt(compare)))
            {
                continue;
            }

            var target = word + 2 + SignedImmediate(branch);
            if (target <= word + 1 || target >= words)
            {
                continue;
            }

            // The case blocks follow the comparisons, so the first case ends them.
            firstCase = Math.Min(firstCase, target);
            if (LightsTheItem(shell, words, target, item))
            {
                types.Add(SignedImmediate(compare));
            }
        }

        return [.. types];
    }

    /// <summary>
    ///     Whether a case block loads the item flags, ORs 0x480 into them and stores them back before its first branch
    ///     or jump, so no test of the lit flag stands in the way.
    /// </summary>
    /// <param name="shell">The whole shell.bin.</param>
    /// <param name="words">The file's length in words.</param>
    /// <param name="first">The block's first word, a comparison's branch target.</param>
    /// <param name="item">The item's register.</param>
    private static bool LightsTheItem(ReadOnlySpan<byte> shell, int words, int first, int item)
    {
        Span<int> loadedFrom = stackalloc int[32];
        Span<int> raisedFrom = stackalloc int[32];
        loadedFrom.Fill(None);
        raisedFrom.Fill(None);
        var end = Math.Min(words, first + CaseWindowWords);
        for (var word = first; word < end; word++)
        {
            var instruction = Word(shell, word);
            var rs = (int)Rs(instruction);
            var rt = (int)Rt(instruction);
            switch (Opcode(instruction))
            {
                case LhuOpcode when SignedImmediate(instruction) == ItemFlagsOffset:
                    loadedFrom[rt] = rs;
                    break;
                case OriOpcode when Immediate(instruction) == LitItemFlags && loadedFrom[rs] != None:
                    raisedFrom[rt] = loadedFrom[rs];
                    break;
                case ShOpcode when SignedImmediate(instruction) == ItemFlagsOffset && rs == item &&
                                   raisedFrom[rt] == item:
                    return true;
            }

            if (IsBranchOrJump(instruction))
            {
                // The block ends with the delay slot of its first branch or jump.
                end = Math.Min(end, word + 2);
            }
        }

        return false;
    }

    /// <summary>Whether a branch compares the two registers, in either order.</summary>
    private static bool Compares(uint branch, uint first, uint second) =>
        (Rs(branch) == first && Rt(branch) == second) || (Rs(branch) == second && Rt(branch) == first);

    /// <summary>Whether an instruction is a branch or a jump.</summary>
    private static bool IsBranchOrJump(uint instruction)
    {
        var opcode = Opcode(instruction);
        var function = instruction & 0x3F;
        return opcode is >= RegimmOpcode and <= BgtzOpcode ||
               (opcode == SpecialOpcode && function is JrFunction or JalrFunction);
    }

    /// <summary>Whether an instruction computes or loads into a register.</summary>
    private static bool Writes(uint instruction, uint register)
    {
        if (register == 0)
        {
            return false;
        }

        var opcode = Opcode(instruction);
        if (opcode == SpecialOpcode)
        {
            // jr, syscall, break, mthi, mtlo and the multiplies and divides write no general register.
            var function = instruction & 0x3F;
            return function is not (JrFunction or 0x0C or 0x0D or 0x11 or 0x13 or 0x18 or 0x19 or 0x1A or 0x1B) &&
                   Field(instruction, 11) == register;
        }

        if (opcode == JalOpcode)
        {
            return register == 31;
        }

        var writesRt = opcode is (>= AddiOpcode and <= LuiOpcode) or (>= LbOpcode and <= LwrOpcode);
        return writesRt && Rt(instruction) == register;
    }
}
