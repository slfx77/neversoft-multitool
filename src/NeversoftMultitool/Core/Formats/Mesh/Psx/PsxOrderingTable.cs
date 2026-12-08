// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>The scratch bias slot a face's flags select in ProcessPolys.</summary>
internal enum PsxOrderingSlot : byte
{
    /// <summary>Flags &amp; 0x6000 is zero: the face's depth is not biased.</summary>
    None,

    /// <summary>Slot A (scratch 0x1F8002B4; Apocalypse 0x1F800204): the item's +0x18 byte, else the 0xA6 global.</summary>
    First,

    /// <summary>Slot B (scratch 0x1F8002C4; Apocalypse 0x1F800214): the item's +0x1A byte, else the 0xA9 global.</summary>
    Second,

    /// <summary>Slot C (scratch 0x1F800344) of a three-slot build: the item's +0x19 byte, else a global no level sets.</summary>
    Third
}

/// <summary>
///     How one PlayStation build places a face in its ordering table, read from its executable by
///     <see cref="PsxOrderingTableReader" />.
/// </summary>
/// <remarks>
///     <para>
///         Every build on hand draws its 3D through one table of 4096 entries, cleared with ClearOTagR and drawn from
///         the top, so entry 4095 is drawn first and entry 0 last; inside an entry the packet inserted last is drawn
///         first. ProcessPolys takes a face's depth as the largest camera-space IR3 of its four corners (a triangle's
///         loader copies its third index into the fourth slot), adds the bias its flags select when flags &amp; 0x6000
///         is not zero, and inserts the packet at entry min(depth, 0x3FFF) &gt;&gt; 2 (THPS2 SLUS_900.86 0x80099F80-
///         0x80099FBC). A background vertex stores depth 0x7FFF.
///     </para>
///     <para>
///         The three facts differ between builds. Apocalypse, the THPS1 1999-1-4 prototype and final, the Spider-Man
///         1999-12-15, 2000-2-4 (HARNESS.EXE) and 2000-4-29 prototypes, the THPS2 SLUS_900.86 prototypes and its 2000-5-9
///         demo give flags 0x6000 slot A, as 0x2000; Spider-Man 2000-6-12 and final, THPS2 final, every Spider-Man 2 build
///         and THPS3 and THPS4 give it a third slot. Apocalypse and the THPS1 prototype skip the negative clamp, so an
///         unsigned compare sends a negative biased depth to the last entry; the others clamp it to 0. Apocalypse and the
///         THPS1 prototype fill the slots from the two globals alone; the others first from the item's signed bytes.
///     </para>
/// </remarks>
/// <param name="ThirdSlot">Whether flags 0x6000 select a third slot rather than slot A.</param>
/// <param name="ClampsNegativeDepth">
///     Whether a negative biased depth goes to entry 0; otherwise it goes to <see cref="LastEntry" />.
/// </param>
/// <param name="ItemBiasBytes">
///     Whether an item's signed bytes (+0x18 for slot A, +0x1A for B, +0x19 for C), shifted left by 5 when not zero,
///     replace the globals while the item is drawn.
/// </param>
internal sealed record PsxOrderingTable(bool ThirdSlot, bool ClampsNegativeDepth, bool ItemBiasBytes)
{
    /// <summary>The 3D entries of one viewport's table.</summary>
    internal const int EntryCount = 4096;

    /// <summary>The entry drawn first: the farthest, and the one every background face goes to.</summary>
    internal const int LastEntry = EntryCount - 1;

    /// <summary>The depth the background vertex routine stores for every vertex of a sky layer.</summary>
    internal const int BackgroundDepth = 0x7FFF;

    /// <summary>The largest biased depth that keeps its own entry; anything larger goes to <see cref="LastEntry" />.</summary>
    private const int LargestDepth = 0x3FFF;

    /// <summary>The raw depth units one entry spans, as a shift.</summary>
    private const int EntryShift = 2;

    /// <summary>The bias slot a face's flags select in this build.</summary>
    /// <param name="faceFlags">The face's loaded flags.</param>
    /// <returns>The slot, or <see cref="PsxOrderingSlot.None" /> when flags &amp; 0x6000 is zero.</returns>
    internal PsxOrderingSlot Slot(ushort faceFlags) => (faceFlags & 0x6000) switch
    {
        0 => PsxOrderingSlot.None,
        0x4000 => PsxOrderingSlot.Second,
        0x6000 when ThirdSlot => PsxOrderingSlot.Third,
        _ => PsxOrderingSlot.First
    };

    /// <summary>The entry ProcessPolys inserts a face at.</summary>
    /// <param name="depth">The face's depth: the largest of its corners' saturated IR3 (<see cref="Depth" />).</param>
    /// <param name="bias">The bias its slot holds, in raw units, or 0 when it selects none.</param>
    /// <returns>The entry, 0 to <see cref="LastEntry" />.</returns>
    internal int Entry(int depth, int bias)
    {
        var biased = depth + bias;
        if (biased < 0)
        {
            // sltiu compares unsigned: without the clamp a negative depth is past every entry.
            return ClampsNegativeDepth ? 0 : LastEntry;
        }

        return Math.Min(biased, LargestDepth) >> EntryShift;
    }

    /// <summary>
    ///     A corner's IR3 from its depth along the camera's forward axis in raw model units: truncated toward minus
    ///     infinity as the GTE shifts it, then saturated to a signed halfword.
    /// </summary>
    /// <param name="rawDepth">The view depth in raw units (document units times the level's translation divisor).</param>
    /// <returns>The corner's depth, -0x8000 to 0x7FFF.</returns>
    internal static int Depth(double rawDepth)
    {
        var floored = Math.Floor(rawDepth);
        return floored <= short.MinValue ? short.MinValue : floored >= short.MaxValue ? short.MaxValue : (int)floored;
    }
}
