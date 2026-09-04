using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>One entry of the cartridge's gap table: a named trick gap, or the
///     category header that introduces a run of them.</summary>
/// <param name="Offset">Where the record sits in the ROM.</param>
/// <param name="Flags">The record's leading word. Read, not decoded.</param>
/// <param name="Id">The gap id the level's entity records carry, or
///     <see cref="CategoryId" /> for a category header.</param>
/// <param name="Score">The gap's score. Meaningless on a category header.</param>
/// <param name="Name">The gap's name exactly as the ROM spells it.</param>
public readonly record struct GbaGap(int Offset, uint Flags, int Id, int Score, string Name)
{
    public bool IsCategory => Id == GbaGapTable.CategoryId;
}

/// <summary>
///     The cartridge's trick-gap table — the names the game shows when a gap is
///     landed, and the ids a level's entity records reference.
///
///     <para><b>Found by following the engine, not by guessing.</b> A read watch on a
///     level's entity table (level record <c>+0x150</c>) fires at
///     <c>0x08014342</c>, inside the walk at <c>0x08014304</c>: it reads the record
///     count, allocates one pointer per record, and for each 16-byte record reads
///     the word at <c>+0x0C</c> and dispatches on it. A NEGATIVE word goes to
///     <c>0x0801033C</c>, which masks it with <c>0x3FFFFFFF</c> and searches this
///     table for a record whose signed halfword at <c>+4</c> equals that id. So the
///     record's last four bytes are ONE type word — a fact that supersedes reading
///     them as a separate id and orientation — and its low bits are a gap id.</para>
///
///     <para><b>Layout</b>, 12 bytes, walked until the terminator:
///     <c>{u32 flags, i16 id, u16 score, char* name}</c>. Id <see cref="CategoryId" />
///     (-2) marks a category header whose name is a heading rather than a gap
///     ("AIR GAPS", "GRIND GAPS", "MANUAL GAPS", "LIP GAPS", "LINES", "OTHER GAPS"),
///     and -1 ends the table.</para>
///
///     <para><b>Located by content.</b> The table is not addressed by any literal a
///     scan could anchor on, so it is found by its own shape: a 12-byte-strided run
///     that starts on a category header, whose every name pointer resolves to a
///     printable NUL-terminated string inside the ROM, ending on the terminator.
///     THPS2 yields one such run — 215 entries, 41 categories, 174 named gaps, ids
///     0 to 7400 — and all 388 gap entities across its 14 level records resolve in
///     it with nothing left over.</para>
///
///     <para><b>The later cartridges are not claimed.</b> This exact layout is found
///     only in THPS2. That is NOT evidence that THPS3 onward ship no gaps: those
///     carts route their assets through their own compression dispatcher, so a
///     plaintext search cannot see a table that is stored compressed, and only 7, 1
///     and 2 bracketed names are in the clear in THPS3, THPS4 and THUG at all.</para>
/// </summary>
public static class GbaGapTable
{
    /// <summary>The id a category header carries instead of a gap id.</summary>
    public const int CategoryId = -2;

    /// <summary>The id that ends the table.</summary>
    public const int TerminatorId = -1;

    public const int RecordBytes = 12;

    /// <summary>The mask the gap constructor applies to the entity's type word.</summary>
    public const uint IdMask = 0x3FFFFFFF;

    private const uint RomBase = 0x08000000;

    /// <summary>How many entries a candidate run needs before it is believed.</summary>
    private const int MinimumEntries = 20;

    private const int MaximumNameLength = 64;

    /// <summary>
    ///     The cartridge's gap table, or an empty list when this ROM carries none in
    ///     this layout.
    /// </summary>
    public static IReadOnlyList<GbaGap> Find(ReadOnlySpan<byte> rom)
    {
        var best = Array.Empty<GbaGap>();
        for (var offset = 0; offset + RecordBytes <= rom.Length; offset += 4)
        {
            // Anchor on a category header: it is the shape a run always opens with.
            if (BinaryPrimitives.ReadInt16LittleEndian(rom.Slice(offset + 4, 2)) != CategoryId)
                continue;
            var run = TryWalk(rom, offset);
            if (run.Count > best.Length)
                best = [.. run];
        }

        return best.Length >= MinimumEntries ? best : [];
    }

    /// <summary>The named gaps by id, ignoring the category headers.</summary>
    public static IReadOnlyDictionary<int, GbaGap> ByIdOf(IReadOnlyList<GbaGap> table)
    {
        var map = new Dictionary<int, GbaGap>();
        foreach (var gap in table)
        {
            if (!gap.IsCategory)
                map.TryAdd(gap.Id, gap);
        }

        return map;
    }

    /// <summary>
    ///     The category a gap belongs to: the header most recently passed before it.
    ///     Null for a gap that precedes every header, and for a header itself.
    /// </summary>
    public static IReadOnlyDictionary<int, string> CategoriesOf(IReadOnlyList<GbaGap> table)
    {
        var map = new Dictionary<int, string>();
        string? current = null;
        foreach (var gap in table)
        {
            if (gap.IsCategory)
                current = gap.Name;
            else if (current != null)
                map.TryAdd(gap.Id, current);
        }

        return map;
    }

    private static List<GbaGap> TryWalk(ReadOnlySpan<byte> rom, int start)
    {
        var records = new List<GbaGap>();
        for (var at = start; at + RecordBytes <= rom.Length; at += RecordBytes)
        {
            var id = BinaryPrimitives.ReadInt16LittleEndian(rom.Slice(at + 4, 2));
            if (id == TerminatorId)
                break;
            if (id < CategoryId)
                return records;

            var pointer = BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(at + 8, 4));
            var name = TryReadName(rom, pointer);
            if (name == null)
                return records;

            records.Add(new GbaGap(
                at,
                BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(at, 4)),
                id,
                BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(at + 6, 2)),
                name));
        }

        return records;
    }

    private static string? TryReadName(ReadOnlySpan<byte> rom, uint pointer)
    {
        if (pointer < RomBase || pointer - RomBase >= (uint)rom.Length)
            return null;
        var at = (int)(pointer - RomBase);
        var length = 0;
        while (at + length < rom.Length && length <= MaximumNameLength)
        {
            var b = rom[at + length];
            if (b == 0)
                break;
            if (b is < 0x20 or > 0x7E)
                return null;
            length++;
        }

        if (length == 0 || length > MaximumNameLength || at + length >= rom.Length || rom[at + length] != 0)
            return null;
        return Encoding.ASCII.GetString(rom.Slice(at, length));
    }
}
