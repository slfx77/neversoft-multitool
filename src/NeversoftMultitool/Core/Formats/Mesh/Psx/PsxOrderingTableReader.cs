// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads <see cref="PsxOrderingTable" /> from a PlayStation executable by matching, in its own code, the bias
///     selection and entry clamp of ProcessPolys and the code that fills the bias slots. No value is searched for by
///     itself.
/// </summary>
/// <remarks>
///     <para>
///         A selection starts <c>andi r,f,0x6000; beq r,zero,J; andi r,f,0x2000</c>. A two-slot build continues
///         <c>bnez r,+2; load v,A(s); load v,B(s); nop; addu z,z,v</c>, a three-slot build
///         <c>beqz r,+5; load v,B(s); andi r,f,0x4000; beqz r,+2; load v,A(s); load v,C(s); nop; addu z,z,v</c>, each
///         load <c>lh</c> or (Apocalypse) <c>lw</c>. Then comes either the negative clamp
///         <c>bgez z,+2; nop; addu z,zero,zero</c> or nothing, and J must be the word after it, where the path without
///         bias rejoins. The entry clamp <c>sltiu x,z,0x4000; bnez x,+2; andi x,z,0xFFFC; addiu x,zero,0x3FFC</c> must
///         follow at J or one word later. Every build on hand has two such selections (the full and the fast
///         ProcessPolys) or six (with the four of the near-plane split); at least one must be found, and all must agree
///         on the slot layout, the clamp and the slot offsets (Spider-Man final 0x8007CB1C, Apocalypse 0x80082030).
///     </para>
///     <para>
///         The item bytes fill a slot through <c>lbu v,N(item); nop; beqz v,+4; sll v,v,24; sra v,v,19;
///         lui at,0x1F80; sh v,slot(at)</c>, with N = 0x18 for slot A, 0x1A for B and 0x19 for C (THPS1 final
///         0x800842AC, Spider-Man final 0x80076D50). The build reads item bytes when every slot of its layout has such
///         a fill, and reads none when no slot has one and every <c>lui at,0x1F80</c> store to slot A or B stores a
///         register last loaded gp-relative within the 16 straight-line words before it (Apocalypse 0x8007ED18,
///         THPS1 1999-1-4 prototype 0x80051D2C). Anything between is not read.
///     </para>
/// </remarks>
internal static class PsxOrderingTableReader
{
    private const uint AndiOpcode = 0x0C;
    private const uint BneOpcode = 0x05;
    private const uint LhOpcode = 0x21;
    private const uint LbuOpcode = 0x24;
    private const uint LhuOpcode = 0x25;
    private const uint SltiuOpcode = 0x0B;
    private const uint RegimmOpcode = 0x01;
    private const uint AdduFunction = 0x21;
    private const uint SllFunction = 0x00;
    private const uint SraFunction = 0x03;
    private const int At = 1;

    /// <summary><c>lui at,0x1F80</c>: the scratch pad's upper half.</summary>
    private const uint LuiScratch = 0x3C011F80;

    /// <summary>The words a selection, its clamps and its rejoin span at most.</summary>
    private const int SelectionWords = 20;

    /// <summary>How far back a slot store's register is followed to the gp-relative load that sets it.</summary>
    private const int GlobalCopyWords = 16;

    /// <summary>Reads the ordering-table facts from one executable image.</summary>
    /// <param name="executable">The whole executable file.</param>
    /// <param name="reason">Why there are no facts, naming the place that failed; empty when they are read.</param>
    /// <returns>The facts, or null when the image is not a PS-X EXE or a place is not matched.</returns>
    internal static PsxOrderingTable? Read(ReadOnlySpan<byte> executable, out string reason)
    {
        if (!PsxEngineProfile.HasMagic(executable) || executable.Length <= 0x800)
        {
            reason = "The file is not a PS-X EXE image.";
            return null;
        }

        var code = new PsxMipsCode(executable);
        Selection? agreed = null;
        for (var word = 0; word + SelectionWords < code.Words; word++)
        {
            if (TryReadSelection(code, word) is not { } selection)
            {
                continue;
            }

            if (agreed is { } first && first != selection)
            {
                reason = $"The bias selections at 0x{Address(code, first.Word):X8} and 0x{Address(code, word):X8} " +
                         "disagree.";
                return null;
            }

            agreed ??= selection;
        }

        if (agreed is not { } layout)
        {
            reason = "The executable has no ProcessPolys bias selection followed by the entry clamp.";
            return null;
        }

        if (!TryReadItemBytes(code, layout, out var itemBytes, out reason))
        {
            return null;
        }

        reason = string.Empty;
        return new PsxOrderingTable(layout.Third is not null, layout.Clamps, itemBytes);
    }

    /// <summary>Reads one bias selection with its clamps, or null when the words at <paramref name="word" /> are not one.</summary>
    private static Selection? TryReadSelection(PsxMipsCode code, int word)
    {
        var head = code[word];
        if (head >> 26 != AndiOpcode || (head & 0xFFFF) != 0x6000)
        {
            return null;
        }

        var test = PsxMipsCode.Field(head, 16);
        var flags = PsxMipsCode.Field(head, 21);
        if (!IsBranchOnZero(code[word + 1], PsxMipsCode.BeqOpcode, test) || !IsAndi(code[word + 2], flags, test, 0x2000))
        {
            return null;
        }

        var rejoin = code.BranchTarget(word + 1);
        int[] loads;
        int add;
        uint? third = null;
        var next = code[word + 3];
        if (IsBranchOnZero(next, BneOpcode, test) && PsxMipsCode.Immediate(next) == 2 && code[word + 6] == 0)
        {
            loads = [word + 4, word + 5];
            add = word + 7;
        }
        else if (IsBranchOnZero(next, PsxMipsCode.BeqOpcode, test) && PsxMipsCode.Immediate(next) == 5 &&
                 IsAndi(code[word + 5], flags, test, 0x4000) &&
                 IsBranchOnZero(code[word + 6], PsxMipsCode.BeqOpcode, test) &&
                 PsxMipsCode.Immediate(code[word + 6]) == 2 && code[word + 9] == 0)
        {
            // The first load sits in the delay slot taken without 0x2000: slot B. With 0x2000 the second, slot A,
            // stands unless 0x4000 is also set, when the third overwrites it.
            loads = [word + 7, word + 4, word + 8];
            add = word + 10;
        }
        else
        {
            return null;
        }

        var first = code[loads[0]];
        var value = PsxMipsCode.Field(first, 16);
        var scratch = PsxMipsCode.Field(first, 21);
        foreach (var load in loads)
        {
            var instruction = code[load];
            if (instruction >> 26 != first >> 26 || first >> 26 is not (LhOpcode or PsxMipsCode.LwOpcode) ||
                PsxMipsCode.Field(instruction, 16) != value || PsxMipsCode.Field(instruction, 21) != scratch)
            {
                return null;
            }
        }

        if (loads.Length == 3)
        {
            third = code[loads[2]] & 0xFFFF;
        }

        var sum = code[add];
        var depth = PsxMipsCode.Field(sum, 11);
        if (sum >> 26 != 0 || (sum & 0x7FF) != AdduFunction || PsxMipsCode.Field(sum, 21) != depth ||
            PsxMipsCode.Field(sum, 16) != value)
        {
            return null;
        }

        var after = add + 1;
        var clamps = code[after] == ((RegimmOpcode << 26) | ((uint)depth << 21) | (1u << 16) | 2) &&
                     code[after + 1] == 0 && code[after + 2] == (AdduFunction | ((uint)depth << 11));
        if (clamps)
        {
            after += 3;
        }

        if (rejoin != after)
        {
            return null;
        }

        // The path without bias rejoins here; one unrelated word may come before the entry clamp.
        var clamp = after;
        if (!IsEntryClamp(code, clamp, depth))
        {
            if (PsxMipsCode.Writes(code[clamp], depth) || !IsEntryClamp(code, ++clamp, depth))
            {
                return null;
            }
        }

        return new Selection(word, code[loads[0]] & 0xFFFF, code[loads[1]] & 0xFFFF, third, clamps);
    }

    /// <summary><c>sltiu x,z,0x4000; bnez x,+2; andi x,z,0xFFFC; addiu x,zero,0x3FFC</c> at a word.</summary>
    private static bool IsEntryClamp(PsxMipsCode code, int word, int depth)
    {
        if (word + 3 >= code.Words)
        {
            return false;
        }

        var compare = code[word];
        var entry = (uint)PsxMipsCode.Field(compare, 16);
        return compare >> 26 == SltiuOpcode && PsxMipsCode.Field(compare, 21) == depth &&
               (compare & 0xFFFF) == 0x4000 &&
               code[word + 1] == ((BneOpcode << 26) | (entry << 21) | 2) &&
               code[word + 2] == ((AndiOpcode << 26) | ((uint)depth << 21) | (entry << 16) | 0xFFFC) &&
               code[word + 3] == ((PsxMipsCode.AddiuOpcode << 26) | (entry << 16) | 0x3FFC);
    }

    /// <summary>Decides whether the build fills its slots from the item's bytes, from neither, or is not read.</summary>
    private static bool TryReadItemBytes(PsxMipsCode code, Selection layout, out bool itemBytes, out string reason)
    {
        var fills = new HashSet<(uint ItemByte, uint Slot)>();
        var copies = new HashSet<uint>();
        var stores = new HashSet<uint>();
        for (var word = 1; word + 6 < code.Words; word++)
        {
            if (TryReadItemFill(code, word) is { } fill)
            {
                fills.Add(fill);
            }

            var store = code[word];
            if (code[word - 1] != LuiScratch || store >> 26 is not (PsxMipsCode.ShOpcode or PsxMipsCode.SwOpcode) ||
                PsxMipsCode.Field(store, 21) != At)
            {
                continue;
            }

            var slot = store & 0xFFFF;
            if (slot != layout.First && slot != layout.Second)
            {
                continue;
            }

            stores.Add(slot);
            if (IsGlobalCopy(code, word))
            {
                copies.Add(slot);
            }
            else
            {
                copies.Add(uint.MaxValue);
            }
        }

        var filled = new List<bool> { fills.Contains((0x18u, layout.First)), fills.Contains((0x1Au, layout.Second)) };
        if (layout.Third is { } third)
        {
            filled.Add(fills.Contains((0x19u, third)));
        }

        if (filled.All(static found => found))
        {
            itemBytes = true;
            reason = string.Empty;
            return true;
        }

        if (!filled.Any(static found => found) && copies.SetEquals([layout.First, layout.Second]) &&
            stores.Count == 2)
        {
            itemBytes = false;
            reason = string.Empty;
            return true;
        }

        itemBytes = false;
        reason = "The executable fills the bias slots neither from every item byte nor from the globals alone.";
        return false;
    }

    /// <summary><c>lbu v,N(item); nop; beqz v,+4; sll v,v,24; sra v,v,19; lui at,0x1F80; sh v,slot(at)</c>.</summary>
    private static (uint ItemByte, uint Slot)? TryReadItemFill(PsxMipsCode code, int word)
    {
        var load = code[word];
        if (load >> 26 != LbuOpcode)
        {
            return null;
        }

        var value = (uint)PsxMipsCode.Field(load, 16);
        var store = code[word + 6];
        return code[word + 1] == 0 && code[word + 2] == ((PsxMipsCode.BeqOpcode << 26) | (value << 21) | 4) &&
               code[word + 3] == ((value << 16) | (value << 11) | (24 << 6) | SllFunction) &&
               code[word + 4] == ((value << 16) | (value << 11) | (19 << 6) | SraFunction) &&
               code[word + 5] == LuiScratch && store >> 26 == PsxMipsCode.ShOpcode &&
               PsxMipsCode.Field(store, 21) == At && PsxMipsCode.Field(store, 16) == value
            ? (load & 0xFFFF, store & 0xFFFF)
            : null;
    }

    /// <summary>
    ///     Whether the register a slot store writes was last set, on the straight line before it, by a gp-relative
    ///     <c>lh</c>, <c>lhu</c> or <c>lw</c>.
    /// </summary>
    private static bool IsGlobalCopy(PsxMipsCode code, int store)
    {
        var value = PsxMipsCode.Field(code[store], 16);
        for (var word = store - 2; word >= Math.Max(0, store - 2 - GlobalCopyWords); word--)
        {
            var instruction = code[word];
            if (PsxMipsCode.Transfers(instruction))
            {
                return false;
            }

            if (PsxMipsCode.Writes(instruction, value))
            {
                return instruction >> 26 is LhOpcode or LhuOpcode or PsxMipsCode.LwOpcode &&
                       PsxMipsCode.Field(instruction, 21) == PsxMipsCode.Gp;
            }
        }

        return false;
    }

    private static bool IsBranchOnZero(uint instruction, uint opcode, int register) =>
        instruction >> 26 == opcode && PsxMipsCode.Field(instruction, 21) == register &&
        PsxMipsCode.Field(instruction, 16) == 0;

    private static bool IsAndi(uint instruction, int source, int target, uint mask) =>
        instruction >> 26 == AndiOpcode && PsxMipsCode.Field(instruction, 21) == source &&
        PsxMipsCode.Field(instruction, 16) == target && (instruction & 0xFFFF) == mask;

    private static uint Address(PsxMipsCode code, int word) => unchecked(code.LoadAddress + (uint)word * 4);

    /// <summary>
    ///     One bias selection: where it starts, the scratch offsets of slots A, B and (three-slot builds) C, and
    ///     whether a negative clamp follows the sum. Two selections agree when everything but the word agrees.
    /// </summary>
    private readonly record struct Selection(int Word, uint First, uint Second, uint? Third, bool Clamps)
    {
        public bool Equals(Selection other) =>
            First == other.First && Second == other.Second && Third == other.Third && Clamps == other.Clamps;

        public override int GetHashCode() => HashCode.Combine(First, Second, Third, Clamps);
    }
}
