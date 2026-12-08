// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads from a PS-X EXE image how its build runs colour pulses and texture wibbles, by the structure of the code
///     rather than by addresses, so that every build of the same engine is read the same way.
/// </summary>
/// <remarks>
///     <para>
///         The pulse routine (M3d_PreprocessPulsingColours in the THPS2 prototype) is the only code that runs the
///         GTE's GPL with sf=1 (<c>0x4BA8003E</c>) and stores the colour FIFO with <c>swc2 $22</c> within the next
///         eight words. It starts after the <c>jr ra</c> that ends the routine before it, which is the wibble routine
///         (M3d_PreprocessWibblyTextures); that one starts after the <c>jr ra</c> before it and calls exactly two
///         helpers (uWibble and vWibble) four times each. In every executable on hand the two routines are adjacent,
///         each with one return.
///     </para>
///     <para>
///         The wibble routine caps its two tile-wrap loops when it holds two <c>slti n,16</c> tests. Both routines
///         return on region 255 when their first 20 words hold <c>addiu r,zero,255</c> directly followed by
///         <c>beq a0,r</c>; the two must agree.
///     </para>
///     <para>
///         The render setup is the one run of calls to the two routines, each within 12 words of the last, that is
///         three or four pulse calls followed by one or two wibble calls: the environment regions, the object region
///         and, with a fourth pulse call, the items region; the second wibble call is the items region's. Its latch
///         and the counter behind it are read by <see cref="PsxXblankClockReader" />, and the display's video mode by
///         <see cref="PsxVideoModeReader" />; either left unread leaves the whole profile unread. The calls outside the
///         run, and the named files they pass, are read by <see cref="PsxSurfaceEffectRegionReader" />.
///     </para>
///     <para>
///         M3dAsm_ProcessPolys draws an engine-lit Gouraud corner through a helper that loads the corner's colour-table
///         entry and multiplies it by the light stored for the corner's normal: <c>DCPL; andi t0,t0,0x3FC;
///         addu t0,t0,s4; lw t0,0(t0)</c> with <c>mtc2 t0,$6</c> within four words, s4 holding pColourTable (THPS2
///         prototype 0x8009A6D4, s4 loaded from pColourTable 0x800DC5E8 at 0x8009998C). The same helper is in every
///         executable on hand except Apocalypse's, and in each of them s4 is loaded from the pColourTable the pulse
///         routine writes (checked by hand on 2026-12-07). A flat face's colour is its own word +8 (0x80099BD4), not a
///         table entry.
///     </para>
///     <para>
///         Checked on all sixteen PlayStation executables on hand (Apocalypse, Spider-Man 1999-12-15 to 2000-9-1 and
///         HARNESS.EXE, Spider-Man 2 x3, THPS1 x2, THPS2 x4, THPS3, THPS4) with a Python mirror: each gives the
///         routines, caps, region-255 tests, render-setup calls and clocks the hand reading of 2026-12-07 found, and
///         the video mode and lit helper read on the same day.
///     </para>
/// </remarks>
internal static class PsxSurfaceEffectReader
{
    private const int CodeOffset = 0x800;

    /// <summary><c>cop2 0x1A8003E</c>: GPL with sf=1, the interpolation the pulse routine runs.</summary>
    private const uint GplShifted = 0x4BA8003E;

    private const int ColourFifoRegister = 22;
    private const int StoreSearchWords = 8;
    private const int MaximumPulseWords = 160;
    private const int MaximumWibbleWords = 400;
    private const int EntryWords = 20;
    private const int TileWrapCap = 16;
    private const int RegionTest = 255;
    private const int HelperCalls = 4;
    private const int RunGapWords = 12;

    /// <summary><c>mtc2 t0,$6</c>: the lit helper moves the entry into the GTE's colour register.</summary>
    private const uint EntryToColourRegister = 0x48883000;

    /// <summary>How many words after its table load the lit helper moves the entry.</summary>
    private const int EntryMoveWords = 4;

    /// <summary>
    ///     The lit helper's first four words: <c>DCPL</c>, <c>andi t0,t0,0x3FC</c>, <c>addu t0,t0,s4</c>,
    ///     <c>lw t0,0(t0)</c>.
    /// </summary>
    private static readonly uint[] LitEntryLoad = [0x4A680029, 0x310803FC, 0x01144021, 0x8D080000];

    /// <summary>Reads the surface-effect facts of one executable.</summary>
    /// <param name="executable">The whole PS-X EXE file.</param>
    /// <returns>
    ///     The facts, or null when the image is not a PS-X EXE or any routine, call run, clock or video mode is not
    ///     read.
    /// </returns>
    internal static PsxSurfaceEffectProfile? Read(ReadOnlySpan<byte> executable)
    {
        if (!PsxEngineProfile.HasMagic(executable) || executable.Length <= CodeOffset)
        {
            return null;
        }

        var code = new PsxMipsCode(executable);
        if (!TryFindRoutines(in code, out var wibble, out var pulse, out var caps, out var region255) ||
            !TryReadRenderSetup(in code, wibble, pulse, out var firstCall, out var lastCall, out var itemsPulse,
                out var itemsWibble) ||
            !PsxXblankClockReader.TryRead(in code, firstCall, out var step, out var accumulates) ||
            !PsxVideoModeReader.TryRead(in code, out var pal))
        {
            return null;
        }

        var named = PsxSurfaceEffectRegionReader.Read(in code, wibble, pulse, firstCall, lastCall, out var everyCallRead);
        return new PsxSurfaceEffectProfile(caps, region255, step, accumulates, pal, itemsPulse, itemsWibble,
            LightsColourTableEntries(in code))
        {
            NamedRegions = named,
            EveryCallRead = everyCallRead
        };
    }

    /// <summary>Finds the pulse routine by its GPL and colour store, then the wibble routine that ends where it starts.</summary>
    private static bool TryFindRoutines(in PsxMipsCode code, out int wibble, out int pulse, out bool caps,
        out bool region255)
    {
        wibble = pulse = -1;
        caps = region255 = false;
        var site = -1;
        for (var word = 0; word < code.Words; word++)
        {
            if (code[word] != GplShifted || !StoresColourFifo(in code, word))
            {
                continue;
            }

            if (site >= 0)
            {
                return false;
            }

            site = word;
        }

        if (site < 0)
        {
            return false;
        }

        var wibbleReturn = code.PreviousReturn(site, MaximumPulseWords);
        var before = wibbleReturn < 0 ? -1 : code.PreviousReturn(wibbleReturn, MaximumWibbleWords);
        if (before < 0)
        {
            return false;
        }

        pulse = wibbleReturn + 2;
        wibble = before + 2;
        if (!CallsTwoHelpersFourTimes(in code, wibble, pulse))
        {
            return false;
        }

        var capTests = 0;
        for (var word = wibble; word < pulse; word++)
        {
            var instruction = code[word];
            if (instruction >> 26 == PsxMipsCode.SltiOpcode && (instruction & 0xFFFF) == TileWrapCap)
            {
                capTests++;
            }
        }

        var wibbleTests = TestsRegion255(in code, wibble);
        if (capTests is not (0 or 2) || wibbleTests != TestsRegion255(in code, pulse))
        {
            return false;
        }

        caps = capTests == 2;
        region255 = wibbleTests;
        return true;
    }

    /// <summary>Reads which regions the render setup passes from its one run of pulse calls then wibble calls.</summary>
    private static bool TryReadRenderSetup(in PsxMipsCode code, int wibble, int pulse, out int firstCall,
        out int lastCall, out bool itemsPulse, out bool itemsWibble)
    {
        firstCall = lastCall = -1;
        itemsPulse = itemsWibble = false;
        var callWibble = code.Call(wibble);
        var callPulse = code.Call(pulse);
        var runs = 0;
        var pulses = 0;
        var wibbles = 0;
        var ordered = true;
        var last = -1;
        var runStart = -1;
        for (var word = 0; word <= code.Words; word++)
        {
            var instruction = word < code.Words ? code[word] : 0;
            var isCall = word < code.Words && (instruction == callWibble || instruction == callPulse);
            if (last >= 0 && (word == code.Words || (isCall && word - last > RunGapWords)))
            {
                if (ordered && pulses is 3 or 4 && wibbles is 1 or 2 && (pulses == 4 || wibbles == 1))
                {
                    runs++;
                    itemsPulse = pulses == 4;
                    itemsWibble = wibbles == 2;
                    firstCall = runStart;
                    lastCall = last;
                }

                pulses = wibbles = 0;
                ordered = true;
                runStart = -1;
            }

            if (!isCall)
            {
                continue;
            }

            if (runStart < 0)
            {
                runStart = word;
            }

            if (instruction == callPulse)
            {
                // A pulse call after a wibble call is not the render setup's pattern.
                ordered &= wibbles == 0;
                pulses++;
            }
            else
            {
                wibbles++;
            }

            last = word;
        }

        return runs == 1;
    }

    /// <summary>Whether ProcessPolys' lit helper, which reads a corner's colour-table entry, is in the image once.</summary>
    private static bool LightsColourTableEntries(in PsxMipsCode code)
    {
        var helpers = 0;
        for (var word = 0; word + LitEntryLoad.Length + EntryMoveWords <= code.Words; word++)
        {
            var matches = true;
            for (var index = 0; index < LitEntryLoad.Length && matches; index++)
            {
                matches = code[word + index] == LitEntryLoad[index];
            }

            if (matches && code.Find(word + LitEntryLoad.Length, EntryMoveWords,
                    static instruction => instruction == EntryToColourRegister) >= 0)
            {
                helpers++;
            }
        }

        return helpers == 1;
    }

    private static bool StoresColourFifo(in PsxMipsCode code, int word) =>
        code.Find(word + 1, StoreSearchWords, static instruction =>
            instruction >> 26 == PsxMipsCode.Swc2Opcode && PsxMipsCode.Field(instruction, 16) == ColourFifoRegister) >= 0;

    private static bool CallsTwoHelpersFourTimes(in PsxMipsCode code, int start, int end)
    {
        var targets = new Dictionary<uint, int>();
        for (var word = start; word < end; word++)
        {
            var instruction = code[word];
            if (instruction >> 26 == PsxMipsCode.JalOpcode)
            {
                targets[instruction & 0x3FFFFFF] = targets.GetValueOrDefault(instruction & 0x3FFFFFF) + 1;
            }
        }

        return targets.Count == 2 && targets.Values.All(static calls => calls == HelperCalls);
    }

    /// <summary>Whether a routine's first words load 255 into a register and branch out when a0 equals it.</summary>
    private static bool TestsRegion255(in PsxMipsCode code, int start)
    {
        for (var word = start; word < Math.Min(code.Words - 1, start + EntryWords); word++)
        {
            var load = code[word];
            if (load >> 26 != PsxMipsCode.AddiuOpcode || PsxMipsCode.Field(load, 21) != 0 ||
                (load & 0xFFFF) != RegionTest)
            {
                continue;
            }

            var register = PsxMipsCode.Field(load, 16);
            var branch = code[word + 1];
            var left = PsxMipsCode.Field(branch, 21);
            var right = PsxMipsCode.Field(branch, 16);
            if (branch >> 26 == PsxMipsCode.BeqOpcode &&
                ((left == PsxMipsCode.A0 && right == register) || (left == register && right == PsxMipsCode.A0)))
            {
                return true;
            }
        }

        return false;
    }
}
