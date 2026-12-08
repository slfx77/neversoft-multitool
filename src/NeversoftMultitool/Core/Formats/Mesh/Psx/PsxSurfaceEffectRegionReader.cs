// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads from an executable's code which named files its build passes to the colour-pulse and texture-wibble routines
///     outside the render setup, and whether every call to the two routines is accounted for, by the shape of the code
///     rather than by addresses.
/// </summary>
/// <remarks>
///     <para>
///         Every call outside the render setup's run must take its region from a global word: the last write to a0
///         before the call, within four words, is <c>lw a0,off(gp)</c> or <c>lw a0,lo(a0)</c> after its <c>lui</c>,
///         with no branch landing between that load and the call, so that no other path reaches the call. A global that
///         one of the render setup's first two pulse calls loads (within 24 words: Apocalypse loads it 17 words before)
///         is an environment region, and the calls on it are M3d_Render's pair; any other global is a named region.
///     </para>
///     <para>
///         Every store to a named region's global must write -1, the region of a name just compared, or the return of a
///         load given a name (<see cref="PsxRegionStoreReader" />); the name gets the routines whose calls read the
///         global. A call whose region is not read, a global with a store of any other shape, a byte store into it or no
///         named store leaves <c>everyCallRead</c> false, and the names read so far are kept.
///     </para>
///     <para>
///         Checked with a Python mirror on all sixteen PlayStation executables on hand (2026-12-08). SLUS_008.75 gives
///         expgrnd and ring for the wibble routine and fire, firedome and firering for both, with every call read; so
///         does the 2000-6-12 prototype, and the 2000-4-29 prototype gives expgrnd and ring alone. Apocalypse, THPS1 and
///         its prototype, and the THPS2 prototypes and demo pass nothing outside the render setup and M3d_Render, so
///         every call is read and nothing is named. Not every call is read in the Spider-Man 1999-12-15 and 2000-2-4
///         builds (the webdome object's region byte), Spider-Man 2 (an object list, and a pulse call two branches
///         share) or THPS2 final, THPS3 and THPS4 (c_taxi and c_bull by a lookup).
///     </para>
///     <para>
///         Not read: calls from the CD overlays, linked at 0 and loaded over the executable's free memory (Spider-Man
///         final's torch.bin wibbles its own item's region, torch.psx, and shell.bin the front-end viewer's object
///         and the fire region), jumps through a register (a switch table can reach a call unseen), and accesses to a
///         global through a computed address.
///     </para>
/// </remarks>
internal static class PsxSurfaceEffectRegionReader
{
    /// <summary>How far before a call outside the render setup the load of its region is looked for.</summary>
    private const int CallLoadWords = 4;

    /// <summary>How far before one of the render setup's pulse calls the load of its region is looked for.</summary>
    private const int SetupLoadWords = 24;

    /// <summary>How many of the render setup's pulse calls are on the environment regions.</summary>
    private const int EnvironmentPulseCalls = 2;

    /// <summary>How far before a load its <c>lui</c> may be, as <see cref="PsxMipsCode.DataAddress" /> looks.</summary>
    private const int UpperSearchWords = 8;

    /// <summary>Reads the named regions and whether every call is accounted for.</summary>
    /// <param name="code">The executable's code.</param>
    /// <param name="wibble">The wibble routine's first word.</param>
    /// <param name="pulse">The pulse routine's first word.</param>
    /// <param name="setupStart">The render setup run's first call.</param>
    /// <param name="setupEnd">The render setup run's last call.</param>
    /// <param name="everyCallRead">Whether every call to the two routines is accounted for.</param>
    /// <returns>The named regions, which may be partial when not every call is read.</returns>
    internal static PsxSurfaceEffectNamedRegions Read(in PsxMipsCode code, int wibble, int pulse, int setupStart,
        int setupEnd, out bool everyCallRead)
    {
        var entries = BranchEntries(in code);
        var callWibble = code.Call(wibble);
        var callPulse = code.Call(pulse);
        var environment = new HashSet<uint>();
        var setupPulses = 0;
        for (var word = setupStart; word <= setupEnd && setupPulses < EnvironmentPulseCalls; word++)
        {
            if (code[word] != callPulse)
            {
                continue;
            }

            setupPulses++;
            if (TryReadRegionGlobal(in code, entries, word, SetupLoadWords, out var region))
            {
                environment.Add(region);
            }
        }

        everyCallRead = true;
        var reads = new Dictionary<uint, PsxSurfaceEffectKinds>();
        for (var word = 0; word < code.Words; word++)
        {
            var instruction = code[word];
            if ((instruction != callWibble && instruction != callPulse) || (word >= setupStart && word <= setupEnd))
            {
                continue;
            }

            if (!TryReadRegionGlobal(in code, entries, word, CallLoadWords, out var region))
            {
                everyCallRead = false;
                continue;
            }

            if (!environment.Contains(region))
            {
                reads[region] = reads.GetValueOrDefault(region) |
                                (instruction == callWibble ? PsxSurfaceEffectKinds.Wibbles : PsxSurfaceEffectKinds.Pulses);
            }
        }

        var names = new List<KeyValuePair<string, PsxSurfaceEffectKinds>>();
        if (reads.Count != 0)
        {
            everyCallRead &= ReadNames(in code, entries, reads, names);
        }

        return PsxSurfaceEffectNamedRegions.Create(names);
    }

    /// <summary>Names each region global from its stores; false when a store is not understood or a global has no name.</summary>
    private static bool ReadNames(in PsxMipsCode code, bool[] entries, Dictionary<uint, PsxSurfaceEffectKinds> reads,
        List<KeyValuePair<string, PsxSurfaceEffectKinds>> names)
    {
        var understood = true;
        var named = new HashSet<uint>();
        for (var word = 0; word < code.Words; word++)
        {
            var instruction = code[word];
            var width = StoreWidth(instruction);
            if (width == 0 || code.DataAddress(word) is not { } address)
            {
                continue;
            }

            foreach (var (region, kinds) in reads)
            {
                if ((long)address + width <= region || address >= (long)region + 4)
                {
                    continue;
                }

                var stored = PsxMipsCode.Field(instruction, 16);
                if (instruction >> 26 != PsxMipsCode.SwOpcode || address != region)
                {
                    understood = false;
                    continue;
                }

                // A cleared region names nothing: both routines return at once on -1.
                if (PsxRegionStoreReader.StoresNoRegion(in code, word, stored))
                {
                    continue;
                }

                if (PsxRegionStoreReader.TryReadName(in code, entries, word, stored, out var name))
                {
                    names.Add(new KeyValuePair<string, PsxSurfaceEffectKinds>(name, kinds));
                    named.Add(region);
                }
                else
                {
                    understood = false;
                }
            }
        }

        return understood && named.Count == reads.Count;
    }

    /// <summary>The global word a call's a0 is loaded from, when one load reaches the call on every path.</summary>
    private static bool TryReadRegionGlobal(in PsxMipsCode code, bool[] entries, int call, int window, out uint region)
    {
        region = 0;
        if (call + 1 < code.Words && PsxMipsCode.Writes(code[call + 1], PsxMipsCode.A0))
        {
            return false;
        }

        for (var word = call - 1; word >= Math.Max(0, call - window); word--)
        {
            var instruction = code[word];
            if (PsxMipsCode.Transfers(instruction))
            {
                return false;
            }

            if (!PsxMipsCode.Writes(instruction, PsxMipsCode.A0))
            {
                continue;
            }

            if (instruction >> 26 != PsxMipsCode.LwOpcode || PsxMipsCode.Field(instruction, 16) != PsxMipsCode.A0 ||
                code.DataAddress(word) is not { } address ||
                PsxRegionStoreReader.Entered(entries, UpperWord(in code, word), call))
            {
                return false;
            }

            region = address;
            return true;
        }

        return false;
    }

    /// <summary>The word that starts a load's address: its <c>lui</c>, or the load itself when it is gp-relative.</summary>
    private static int UpperWord(in PsxMipsCode code, int access)
    {
        var baseRegister = PsxMipsCode.Field(code[access], 21);
        if (baseRegister == PsxMipsCode.Gp)
        {
            return access;
        }

        for (var word = access - 1; word >= Math.Max(0, access - UpperSearchWords); word--)
        {
            if (PsxMipsCode.IsLui(code[word], baseRegister))
            {
                return word;
            }
        }

        return access;
    }

    /// <summary>The bytes a store writes, or 0 for any other instruction.</summary>
    private static int StoreWidth(uint instruction) => (instruction >> 26) switch
    {
        PsxMipsCode.SbOpcode => 1,
        PsxMipsCode.ShOpcode => 2,
        PsxMipsCode.SwlOpcode or PsxMipsCode.SwOpcode or PsxMipsCode.SwrOpcode or PsxMipsCode.Swc2Opcode => 4,
        _ => 0
    };

    /// <summary>Marks every word a branch or <c>j</c> of the image lands on.</summary>
    private static bool[] BranchEntries(in PsxMipsCode code)
    {
        var entries = new bool[code.Words];
        for (var word = 0; word < code.Words; word++)
        {
            if (code.BranchTarget(word) is >= 0 and var target)
            {
                entries[target] = true;
            }
        }

        return entries;
    }
}
