// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads what one store to a region's global word writes, from the shape of the code before it: -1, the region of a
///     name just compared, or the return of a load given a name (<see cref="PsxSurfaceEffectRegionReader" />).
/// </summary>
/// <remarks>
///     <para>
///         A store of -1 clears the region (Spider-Man final's ClearRegion likeness 0x800695D0). A store after a name
///         compare names the compared string: within nine words before it, a <c>jal</c> whose a1 is
///         <c>lui a1,hi; addiu a1,a1,lo</c>, then <c>beqz v0</c> past the store (the region loader 0x80069A60 stores
///         expgrnd, fire, firedome and firering so, fire after one more call). A store of a load's return names the
///         loaded string: within eight words before it, a <c>jal</c> whose a0 is <c>lui a0,hi; addiu a0,a0,lo</c> and
///         whose v0 reaches the stored register, directly or through one copy (the boot load of ring at
///         0x8006C2C4-0x8006C2E0).
///     </para>
///     <para>
///         Each shape also needs a straight line: no branch or <c>j</c> of the image may land inside the stretch the shape
///         reads, so that no other path reaches the store with another value.
///     </para>
/// </remarks>
internal static class PsxRegionStoreReader
{
    /// <summary>How far before a store the compare that names it may start.</summary>
    private const int ComparedNameWords = 9;

    /// <summary>How far before a store the load whose return it stores may be.</summary>
    private const int LoadedNameWords = 8;

    /// <summary>How far before a call its string argument's two halves may be set.</summary>
    private const int ArgumentWords = 8;

    /// <summary>How far before a store of -1 the -1 may be set.</summary>
    private const int ClearedRegionWords = 256;

    /// <summary>The longest name read.</summary>
    private const int MaximumNameLength = 32;

    /// <summary><c>addiu r,zero,-1</c> without its target register.</summary>
    private const uint LoadMinusOne = 0x2400FFFF;

    /// <summary>The <c>addu</c> and <c>or</c> functions, either of which copies a register with zero.</summary>
    private const uint AdduFunction = 0x21;

    private const uint OrFunction = 0x25;

    /// <summary>
    ///     Whether a store writes -1: the last write of its register before it, back to the routine's start, is
    ///     <c>addiu r,zero,-1</c>, no call that may change the register comes between, and no branch from before that
    ///     write lands between it and the store.
    /// </summary>
    /// <param name="code">The executable's code.</param>
    /// <param name="store">The store's word.</param>
    /// <param name="register">The stored register.</param>
    /// <returns>Whether it does.</returns>
    internal static bool StoresNoRegion(in PsxMipsCode code, int store, int register)
    {
        for (var word = store - 1; word >= Math.Max(0, store - ClearedRegionWords); word--)
        {
            var instruction = code[word];
            if (instruction == PsxMipsCode.ReturnToCaller ||
                (PsxMipsCode.IsCall(instruction) && PsxMipsCode.IsCallerSaved(register)))
            {
                return false;
            }

            if (!PsxMipsCode.Writes(instruction, register))
            {
                continue;
            }

            if (instruction != (LoadMinusOne | ((uint)register << 16)))
            {
                return false;
            }

            var routineReturn = code.PreviousReturn(word, ClearedRegionWords);
            for (var earlier = routineReturn < 0 ? Math.Max(0, word - ClearedRegionWords) : routineReturn + 2;
                 earlier < word;
                 earlier++)
            {
                var target = code.BranchTarget(earlier);
                if (target > word && target <= store)
                {
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    /// <summary>The name a store gives its region, after a name compare or from a named load's return.</summary>
    /// <param name="code">The executable's code.</param>
    /// <param name="entries">The words a branch or <c>j</c> of the image lands on.</param>
    /// <param name="store">The store's word.</param>
    /// <param name="stored">The stored register.</param>
    /// <param name="name">The name as the executable spells it, or null.</param>
    /// <returns>Whether the store has one of the two shapes and the string is read.</returns>
    internal static bool TryReadName(in PsxMipsCode code, bool[] entries, int store, int stored,
        [NotNullWhen(true)] out string? name) =>
        TryReadComparedName(in code, entries, store, out name) ||
        TryReadLoadedName(in code, entries, store, stored, out name);

    /// <summary>Whether a branch lands on a word after the first and up to the last, where the straight line would be entered.</summary>
    /// <param name="entries">The words a branch or <c>j</c> of the image lands on.</param>
    /// <param name="first">The stretch's first word, which may be entered.</param>
    /// <param name="last">The stretch's last word.</param>
    /// <returns>Whether one is.</returns>
    internal static bool Entered(bool[] entries, int first, int last)
    {
        for (var word = first + 1; word <= last && word < entries.Length; word++)
        {
            if (entries[word])
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     The string a store's guarding compare names: a <c>jal</c> with the string in a1, then <c>beqz v0</c> to a
    ///     word past the store, with no other path into the stretch from the branch to the store.
    /// </summary>
    private static bool TryReadComparedName(in PsxMipsCode code, bool[] entries, int store, [NotNullWhen(true)] out string? name)
    {
        name = null;
        for (var call = Math.Max(0, store - ComparedNameWords); call + 2 < store; call++)
        {
            var test = code[call + 2];
            if (code[call] >> 26 != PsxMipsCode.JalOpcode || test >> 26 != PsxMipsCode.BeqOpcode ||
                PsxMipsCode.Field(test, 21) != PsxMipsCode.V0 || PsxMipsCode.Field(test, 16) != 0 ||
                call + 3L + PsxMipsCode.Immediate(test) <= store || Entered(entries, call + 2, store))
            {
                continue;
            }

            if (TryReadStringArgument(in code, entries, call, PsxMipsCode.A1, out var address) &&
                code.TryReadString(address, MaximumNameLength, out name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     The string a stored load return names: a <c>jal</c> with the string in a0 whose v0, directly or through one
    ///     copy, is the stored register at the store, with no other path into the stretch from the call to the store.
    /// </summary>
    private static bool TryReadLoadedName(in PsxMipsCode code, bool[] entries, int store, int stored,
        [NotNullWhen(true)] out string? name)
    {
        name = null;
        for (var call = Math.Max(0, store - LoadedNameWords); call < store; call++)
        {
            if (code[call] >> 26 != PsxMipsCode.JalOpcode || !ReceivesReturn(in code, call, store, stored) ||
                Entered(entries, call, store))
            {
                continue;
            }

            if (TryReadStringArgument(in code, entries, call, PsxMipsCode.A0, out var address) &&
                code.TryReadString(address, MaximumNameLength, out name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a call's return value is in the stored register when the store runs.</summary>
    private static bool ReceivesReturn(in PsxMipsCode code, int call, int store, int stored)
    {
        var holder = PsxMipsCode.V0;
        for (var word = call + 2; word < store; word++)
        {
            var instruction = code[word];
            if (holder == PsxMipsCode.V0 && stored != PsxMipsCode.V0 && Copies(instruction, PsxMipsCode.V0, stored))
            {
                holder = stored;
                continue;
            }

            // A return or jump between them leaves the store off the call's straight line.
            if (instruction == PsxMipsCode.ReturnToCaller || instruction >> 26 == PsxMipsCode.JOpcode ||
                PsxMipsCode.Writes(instruction, holder) ||
                (PsxMipsCode.IsCall(instruction) && PsxMipsCode.IsCallerSaved(holder)))
            {
                return false;
            }
        }

        return holder == stored;
    }

    /// <summary>
    ///     The address a call's argument register holds: its last write before the call runs (the delay slot first) is
    ///     <c>addiu r,r,lo</c> or <c>ori r,r,lo</c> after a <c>lui r,hi</c>, or that <c>lui</c> alone, with no other path
    ///     into the stretch from the <c>lui</c> to the last write.
    /// </summary>
    private static bool TryReadStringArgument(in PsxMipsCode code, bool[] entries, int call, int register, out uint address)
    {
        address = 0;
        var last = -1;
        if (call + 1 < code.Words && PsxMipsCode.Writes(code[call + 1], register))
        {
            last = call + 1;
        }
        else
        {
            for (var word = call - 1; word >= Math.Max(0, call - ArgumentWords) && last < 0; word--)
            {
                if (PsxMipsCode.Transfers(code[word]))
                {
                    return false;
                }

                if (PsxMipsCode.Writes(code[word], register))
                {
                    last = word;
                }
            }
        }

        if (last < 0)
        {
            return false;
        }

        var low = code[last];
        if (PsxMipsCode.IsLui(low, register))
        {
            address = low << 16;
            return true;
        }

        var opcode = low >> 26;
        if ((opcode != PsxMipsCode.AddiuOpcode && opcode != PsxMipsCode.OriOpcode) ||
            PsxMipsCode.Field(low, 21) != register || PsxMipsCode.Field(low, 16) != register)
        {
            return false;
        }

        for (var word = last - 1; word >= Math.Max(0, last - ArgumentWords); word--)
        {
            var instruction = code[word];
            if (word != call && PsxMipsCode.Transfers(instruction))
            {
                return false;
            }

            if (!PsxMipsCode.Writes(instruction, register))
            {
                continue;
            }

            if (!PsxMipsCode.IsLui(instruction, register) || Entered(entries, word, last))
            {
                return false;
            }

            address = opcode == PsxMipsCode.AddiuOpcode
                ? PsxMipsCode.UpperAddress(instruction, low)
                : (instruction << 16) | (low & 0xFFFF);
            return true;
        }

        return false;
    }

    /// <summary>Whether an instruction copies one register into another with zero: <c>addu</c>, <c>or</c> or <c>addiu 0</c>.</summary>
    private static bool Copies(uint instruction, int source, int target)
    {
        var opcode = instruction >> 26;
        if (opcode == 0 && (instruction & 0x3F) is AdduFunction or OrFunction && PsxMipsCode.Field(instruction, 11) == target)
        {
            var left = PsxMipsCode.Field(instruction, 21);
            var right = PsxMipsCode.Field(instruction, 16);
            return (left == source && right == 0) || (left == 0 && right == source);
        }

        return opcode == PsxMipsCode.AddiuOpcode && PsxMipsCode.Field(instruction, 21) == source &&
               PsxMipsCode.Field(instruction, 16) == target && (instruction & 0xFFFF) == 0;
    }
}
