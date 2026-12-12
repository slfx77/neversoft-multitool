using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>
///     The level objects of THPS4, THUG, THUG2 and American Sk8land — the things a
///     level places on its collision surface: collectible letters, goal markers and
///     the rest of the per-level furniture.
///
///     <para><b>Where it is.</b> The collision complex's 0x30-byte header carries
///     ten pointers and the surface reader consumes three of them (cell grid, cell
///     records, surface bank); the rail network takes a fourth at <c>+0x1C</c>.
///     <see cref="TableOffset" /> — header <c>+0x24</c> — is this table. It exists
///     in all four cartridges and in every playable level of each.</para>
///
///     <para><b>The record.</b> Twelve bytes:
///     <c>{u16 type, u16 group, u16 x, u16 y, s16 z, u16 0}</c>. The coordinates
///     count <see cref="RawUnitsPerCell" /> to a collision cell, the same 48 the
///     THPS2 entity table uses, so a level's objects land inside its own grid; the
///     table ends at the first record that breaks that (the trailing bytes are
///     unrelated data, usually text).</para>
///
///     <para><b>Z is stored here, and it is checked.</b> Unlike THPS2 — whose
///     entity constructor asks the collision surface for a height and stores the
///     answer — these records carry their own <c>z</c>. That makes the surface an
///     oracle rather than a substitute: a correctly decoded record should sit on or
///     just above the ground beneath it, and <see cref="GbaLaterObjectTable" />'s
///     tests measure exactly that against a shuffled control.</para>
///
///     <para><b>What a type or group MEANS is not decoded.</b> Ids 0-9 appear in
///     every playable level of every one of the four carts, which is the right
///     shape for the two five-letter words those games' goal text names
///     ("Collect the S-K-A-T-E letters", "all of the C-O-M-B-O letters"), but
///     nothing here proves which id is which letter, so nothing is labelled one.
///     Markers are named by the raw type id.</para>
/// </summary>
public static class GbaLaterObjectTable
{
    /// <summary>Offset of this table's pointer inside the collision header.</summary>
    public const int TableOffset = 0x24;

    /// <summary>Bytes per record.</summary>
    public const int RecordBytes = 12;

    /// <summary>Coordinate units in one collision cell.</summary>
    public const int RawUnitsPerCell = 48;

    /// <summary>The id an empty/terminating slot carries.</summary>
    public const ushort EmptyType = 0xFFFF;

    private const uint RomBase = 0x08000000;
    private const int MaxRecords = 512;

    /// <summary>One placed object.</summary>
    public readonly record struct GbaLaterObject(int Type, int Group, int X, int Y, int Z)
    {
        public int CellX => X / RawUnitsPerCell;
        public int CellY => Y / RawUnitsPerCell;

        /// <summary>True for the empty slot some levels end their table with.</summary>
        public bool IsEmpty => Type == EmptyType;
    }

    /// <summary>
    ///     Every object this level places, or an empty list when the grid carries no
    ///     table. The walk stops at the first record whose padding word is non-zero
    ///     or whose position leaves the grid.
    /// </summary>
    public static IReadOnlyList<GbaLaterObject> Read(
        ReadOnlySpan<byte> rom, GbaLaterCollisionSurface.Grid grid)
    {
        var pointer = grid.HeaderOffset + TableOffset;
        if (pointer < 0 || pointer + 4 > rom.Length)
            return [];

        var address = BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(pointer, 4));
        if (address < RomBase || address - RomBase >= (uint)rom.Length)
            return [];

        var at = (int)(address - RomBase);
        var limitX = grid.Width * RawUnitsPerCell;
        var limitY = grid.Height * RawUnitsPerCell;
        var objects = new List<GbaLaterObject>();
        for (var i = 0; i < MaxRecords; i++)
        {
            var offset = at + i * RecordBytes;
            if (offset + RecordBytes > rom.Length)
                break;

            var type = BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(offset, 2));
            var group = BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(offset + 2, 2));
            var x = BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(offset + 4, 2));
            var y = BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(offset + 6, 2));
            var z = BinaryPrimitives.ReadInt16LittleEndian(rom.Slice(offset + 8, 2));
            var pad = BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(offset + 10, 2));
            if (pad != 0 || x >= limitX || y >= limitY)
                break;

            objects.Add(new GbaLaterObject(type, group, x, y, z));
        }

        return objects;
    }
}
