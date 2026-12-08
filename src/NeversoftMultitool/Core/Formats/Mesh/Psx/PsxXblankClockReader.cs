// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads how a build steps the counter that M3d_RenderSetup latches as XblanksNow, from the latch and from the
///     code that writes the counter.
/// </summary>
/// <remarks>
///     <para>
///         The render setup is the routine that holds the run of pulse and wibble calls. Before its first call it runs
///         <c>XblanksThen = XblanksNow; XblanksNow = Xblanks</c>: one global (XblanksNow) loaded and stored to a
///         second (XblanksThen), and a third (Xblanks) loaded and stored to the first. Exactly one such triple must be
///         found in the routine.
///     </para>
///     <para>
///         Every store to Xblanks in the image is then read. <c>lw r,Xblanks; addiu r,r,1; sw r,Xblanks</c> is a
///         plain counter, one Xblank (256/256) per call; <c>addiu r,r,K; sw r,acc; lw q,acc; srl s,q,8;
///         sw s,Xblanks</c> keeps Xblanks as the top 24 bits of an accumulator, K/256 per call. At least one store
///         must have one of these shapes, and all that do must agree; otherwise the clock is not read.
///     </para>
///     <para>
///         That the code holding the store runs once per vertical blank is not read here. The hand reading of
///         2026-12-07 found it in each executable's vertical-blank callback (Apocalypse 0x80066490, THPS2 prototype
///         0x800485EC, Spider-Man 2 PAL 0x80069144 and the others in compare.txt), and the Python mirror of this
///         reader finds the same Xblanks word in all sixteen executables on hand.
///     </para>
/// </remarks>
internal static class PsxXblankClockReader
{
    /// <summary>The most words a render setup's start may lie before its first pulse call (THPS2 prototype: 328).</summary>
    private const int MaximumLatchWords = 1024;

    private const int IncrementWords = 2;
    private const int CounterLoadWords = 3;
    private const int ShiftWords = 2;
    private const int AccumulatorLoadWords = 3;
    private const int AccumulatorStoreWords = 7;
    private const int StepShift = 8;

    /// <summary>Reads the clock behind the render setup whose first pulse call is at a word.</summary>
    /// <param name="code">The image.</param>
    /// <param name="firstCall">The render setup's first call to the pulse routine.</param>
    /// <param name="step">The step per call in 256ths of an Xblank.</param>
    /// <param name="accumulates">Whether Xblanks is the top of an accumulator.</param>
    /// <returns>Whether the latch and one consistent counter were found.</returns>
    internal static bool TryRead(in PsxMipsCode code, int firstCall, out int step, out bool accumulates)
    {
        step = PsxSurfaceEffectProfile.WholeXblank;
        accumulates = false;
        return TryReadLatch(in code, firstCall, out var xblanks) &&
               TryReadCounter(in code, xblanks, out step, out accumulates);
    }

    /// <summary>Finds the one <c>XblanksThen = XblanksNow; XblanksNow = Xblanks</c> of the render setup.</summary>
    private static bool TryReadLatch(in PsxMipsCode code, int firstCall, out uint xblanks)
    {
        xblanks = 0;
        var routineReturn = code.PreviousReturn(firstCall, MaximumLatchWords);
        if (routineReturn < 0)
        {
            return false;
        }

        var start = routineReturn + 2;
        var triples = new HashSet<(uint Now, uint Then, uint Counter)>();
        for (var store = start; store < firstCall; store++)
        {
            var stored = code[store];
            if (stored >> 26 != PsxMipsCode.SwOpcode || code.DataAddress(store) is not { } now ||
                LastLoad(in code, start, store, PsxMipsCode.Field(stored, 16)) is not { } counter || counter == now)
            {
                continue;
            }

            for (var load = start; load < store; load++)
            {
                var loaded = code[load];
                if (loaded >> 26 == PsxMipsCode.LwOpcode && code.DataAddress(load) == now &&
                    NextStore(in code, load, firstCall, PsxMipsCode.Field(loaded, 16)) is { } then && then != now &&
                    then != counter)
                {
                    triples.Add((now, then, counter));
                }
            }
        }

        if (triples.Count != 1)
        {
            return false;
        }

        xblanks = triples.First().Counter;
        return true;
    }

    /// <summary>Reads the step of every store to Xblanks; all that have a counter's shape must agree.</summary>
    private static bool TryReadCounter(in PsxMipsCode code, uint xblanks, out int step, out bool accumulates)
    {
        int? found = null;
        var foundAccumulates = false;
        step = PsxSurfaceEffectProfile.WholeXblank;
        accumulates = false;
        for (var store = 0; store < code.Words; store++)
        {
            var stored = code[store];
            if (stored >> 26 != PsxMipsCode.SwOpcode || code.DataAddress(store) != xblanks)
            {
                continue;
            }

            var register = PsxMipsCode.Field(stored, 16);
            int candidate;
            bool candidateAccumulates;
            if (IsIncrement(in code, store, register, xblanks))
            {
                (candidate, candidateAccumulates) = (PsxSurfaceEffectProfile.WholeXblank, false);
            }
            else if (AccumulatorStep(in code, store, register) is { } accumulator)
            {
                (candidate, candidateAccumulates) = (accumulator, true);
            }
            else
            {
                continue;
            }

            if (found is { } other && (other != candidate || foundAccumulates != candidateAccumulates))
            {
                return false;
            }

            (found, foundAccumulates) = (candidate, candidateAccumulates);
        }

        if (found is not { } read)
        {
            return false;
        }

        (step, accumulates) = (read, foundAccumulates);
        return true;
    }

    /// <summary>Whether a store to Xblanks ends <c>lw r,Xblanks; addiu r,r,1; sw r,Xblanks</c>.</summary>
    private static bool IsIncrement(in PsxMipsCode code, int store, int register, uint xblanks)
    {
        var add = code.Find(store - IncrementWords, IncrementWords, instruction => IsAddition(instruction, register));
        if (add < 0 || PsxMipsCode.Immediate(code[add]) != 1)
        {
            return false;
        }

        var load = code.Find(add - CounterLoadWords, CounterLoadWords, instruction =>
            instruction >> 26 == PsxMipsCode.LwOpcode && PsxMipsCode.Field(instruction, 16) == register);
        return load >= 0 && code.DataAddress(load) == xblanks;
    }

    /// <summary>The K of <c>addiu r,r,K; sw r,acc; lw q,acc; srl s,q,8; sw s,Xblanks</c> ending at a store, or null.</summary>
    private static int? AccumulatorStep(in PsxMipsCode code, int store, int register)
    {
        var shift = code.Find(store - ShiftWords, ShiftWords, instruction => instruction >> 26 == 0 &&
            (instruction & 0x3F) == PsxMipsCode.SrlFunction && PsxMipsCode.Field(instruction, 6) == StepShift &&
            PsxMipsCode.Field(instruction, 11) == register);
        if (shift < 0)
        {
            return null;
        }

        var shifted = PsxMipsCode.Field(code[shift], 16);
        var load = code.Find(shift - AccumulatorLoadWords, AccumulatorLoadWords, instruction =>
            instruction >> 26 == PsxMipsCode.LwOpcode && PsxMipsCode.Field(instruction, 16) == shifted);
        if (load < 0 || code.DataAddress(load) is not { } accumulator)
        {
            return null;
        }

        for (var accumulated = load - 1; accumulated >= Math.Max(0, load - AccumulatorStoreWords); accumulated--)
        {
            var instruction = code[accumulated];
            if (instruction >> 26 != PsxMipsCode.SwOpcode || code.DataAddress(accumulated) != accumulator)
            {
                continue;
            }

            var sum = PsxMipsCode.Field(instruction, 16);
            var add = code.Find(accumulated - IncrementWords, IncrementWords, candidate => IsAddition(candidate, sum));
            var step = add < 0 ? 0 : PsxMipsCode.Immediate(code[add]);
            return step > 1 ? step : null;
        }

        return null;
    }

    /// <summary>The address a register was last loaded from before a word, or null when it was set otherwise.</summary>
    private static uint? LastLoad(in PsxMipsCode code, int start, int before, int register)
    {
        for (var word = before - 1; word >= start; word--)
        {
            var instruction = code[word];
            if (instruction >> 26 == PsxMipsCode.LwOpcode && PsxMipsCode.Field(instruction, 16) == register)
            {
                return code.DataAddress(word);
            }

            if (PsxMipsCode.Writes(instruction, register))
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>The address a loaded register is next stored to before a word, or null when it is overwritten first.</summary>
    private static uint? NextStore(in PsxMipsCode code, int load, int end, int register)
    {
        for (var word = load + 1; word < end; word++)
        {
            var instruction = code[word];
            if (instruction >> 26 == PsxMipsCode.SwOpcode && PsxMipsCode.Field(instruction, 16) == register)
            {
                return code.DataAddress(word);
            }

            if (PsxMipsCode.Writes(instruction, register))
            {
                return null;
            }
        }

        return null;
    }

    private static bool IsAddition(uint instruction, int register) =>
        instruction >> 26 == PsxMipsCode.AddiuOpcode && PsxMipsCode.Field(instruction, 21) == register &&
        PsxMipsCode.Field(instruction, 16) == register;
}
