using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>
///     The per-level entity table at level-record <c>+0x150</c>: a <c>u32</c> count
///     followed by that many 16-byte records.
/// </summary>
/// <remarks>
///     Found while establishing that a level's rails are NOT in the collision
///     heightfield — that grid's cell is three world units, and a handrail is a pipe a
///     few centimetres across, so it cannot be represented there at all. This table is
///     where the placed content lives. It is READ but NOT DECODED: see
///     <see cref="GbaLevelEntity" /> for exactly which fields are established.
///     <para>
///         No geometry is emitted from it. A fitted layout that draws a convincing
///         picture is not a decode — joining each id pair as a line puts a segment
///         straight down School II's staircase handrail, which looks like the answer
///         and is not, because that staircase has two parallel rails and joining one
///         end of each draws the same line.
///     </para>
/// </remarks>
public static class GbaLevelEntityTable
{
    /// <summary>The table pointer's offset inside the level record.</summary>
    public const int TableField = 0x150;

    /// <summary>Bytes per entity record.</summary>
    public const int RecordBytes = 16;

    /// <summary>
    ///     Raw units per collision cell in the entity table's coordinate space. A
    ///     cell spans three world units, so this is 16 raw units per world unit.
    /// </summary>
    public const int RawUnitsPerCell = 48;

    private const uint RomBase = 0x08000000;

    /// <summary>
    ///     The loader addresses a level record 0x144 bytes before the address the art
    ///     scanner reports, so the two views of the table differ by this constant.
    /// </summary>
    private const int ScanRecordDelta = 0x144;

    private const int LevelRecordStride = GbaLevelCarver.LevelRecordSize;

    /// <summary>
    ///     Read one level's entity table, or null when the record's pointer or count
    ///     does not resolve inside the ROM.
    /// </summary>
    public static IReadOnlyList<GbaLevelEntity>? TryRead(ReadOnlySpan<byte> rom, int trueRecordOffset)
    {
        if (trueRecordOffset < 0 || trueRecordOffset + TableField + 4 > rom.Length)
        {
            return null;
        }

        var pointer = BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(trueRecordOffset + TableField, 4));
        if (pointer < RomBase || pointer - RomBase > (uint)rom.Length)
        {
            return null;
        }

        var at = (int)(pointer - RomBase);
        if (at + 4 > rom.Length)
        {
            return null;
        }

        var count = BinaryPrimitives.ReadInt32LittleEndian(rom.Slice(at, 4));
        if (count < 0 || at + 4 + (long)count * RecordBytes > rom.Length)
        {
            return null;
        }

        var entities = new GbaLevelEntity[count];
        for (var i = 0; i < count; i++)
        {
            var o = at + 4 + i * RecordBytes;
            entities[i] = new GbaLevelEntity(
                BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(o, 2)),
                BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(o + 2, 2)),
                BinaryPrimitives.ReadInt16LittleEndian(rom.Slice(o + 4, 2)),
                BinaryPrimitives.ReadInt16LittleEndian(rom.Slice(o + 6, 2)),
                BinaryPrimitives.ReadInt16LittleEndian(rom.Slice(o + 8, 2)),
                BinaryPrimitives.ReadInt16LittleEndian(rom.Slice(o + 10, 2)),
                BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(o + 12, 2)),
                BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(o + 14, 2)));
        }

        return entities;
    }

    /// <summary>Where a level's table sits in the ROM, for adjacency checks.</summary>
    public static int TableOffset(ReadOnlySpan<byte> rom, int trueRecordOffset)
    {
        var pointer = BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(trueRecordOffset + TableField, 4));
        return (int)(pointer - RomBase);
    }

    /// <summary>
    ///     Every level record in the ROM's table, INCLUDING the ones
    ///     <see cref="GbaLevelImages.FindLevels" /> drops.
    /// </summary>
    /// <remarks>
    ///     That method deduplicates by <c>(objectList, elementLibrary)</c> because it
    ///     renders art, and variants of one level share their art. Each variant still
    ///     carries its OWN entity table, so anything counting entities must walk the
    ///     raw table, or it silently loses those records.
    /// </remarks>
    public static IReadOnlyList<int> FindLevelRecordOffsets(ReadOnlySpan<byte> rom)
    {
        var levels = GbaLevelImages.FindLevels(rom);
        if (levels.Count == 0)
        {
            return [];
        }

        // FindLevels always keeps the first record, so its address is the table start.
        var start = (int)(levels[0].RecordAddress - RomBase) - ScanRecordDelta;
        var offsets = new List<int>();
        for (var rec = start; rec + LevelRecordStride <= rom.Length; rec += LevelRecordStride)
        {
            // Same validation FindLevels applies, on the same two fields.
            var scan = rec + ScanRecordDelta;
            if (scan + 12 > rom.Length)
            {
                break;
            }

            var objectList = BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(scan + 4, 4));
            var elementLib = BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(scan + 8, 4));
            if (!IsRomPointer(rom, objectList) || !IsRomPointer(rom, elementLib))
            {
                break;
            }

            offsets.Add(rec);
        }

        return offsets;
    }

    private static bool IsRomPointer(ReadOnlySpan<byte> rom, uint value)
    {
        return value >= RomBase && value - RomBase < (uint)rom.Length;
    }
}
