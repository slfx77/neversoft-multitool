// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>One grid cell of a park: up to five stacked pieces.</summary>
/// <param name="Pieces">Five save-table piece numbers, bottom first; -1 for an empty slot.</param>
/// <param name="Rotations">The five slots' quarter-turn rotations, 0 to 3.</param>
/// <param name="UsedSlots">How many slots the editor treats as used.</param>
internal sealed record ThpsParkCell(IReadOnlyList<int> Pieces, IReadOnlyList<int> Rotations, int UsedSlots);

/// <summary>One end of a park gap.</summary>
/// <param name="X">The grid column.</param>
/// <param name="Slot">The stacking slot.</param>
/// <param name="Z">The grid row.</param>
/// <param name="Side">The two bits the file stores for the end.</param>
/// <param name="First">The first of the two four-bit values the file stores for the end.</param>
/// <param name="Second">The second of the two four-bit values the file stores for the end.</param>
internal sealed record ThpsParkGapEnd(int X, int Slot, int Z, int Side, int First, int Second);

/// <summary>One gap a park defines.</summary>
/// <param name="Name">The gap's name.</param>
/// <param name="Start">Where the gap starts.</param>
/// <param name="End">Where the gap ends.</param>
/// <param name="Kind">The eight bits the file stores after the ends' side bits.</param>
/// <param name="Value">The byte the file stores before the name.</param>
internal sealed record ThpsParkGap(string Name, ThpsParkGapEnd Start, ThpsParkGapEnd End, int Kind, int Value);

/// <summary>A park from THPS2's, THPS3's or THPS4's PlayStation park editor.</summary>
/// <param name="Version">The file's magic: 0x4E25 for the retail games, 0x4E22 for THPS2's May demo, 0 for a headerless grid.</param>
/// <param name="SizeClass">The park size choice; null for a headerless grid.</param>
/// <param name="Theme">The theme choice, 0 to 3; null for a headerless grid.</param>
/// <param name="Width">The grid width in cells.</param>
/// <param name="Height">The grid height in cells.</param>
/// <param name="Cells">The cells, row by row.</param>
/// <param name="Gaps">The gaps in use, in file order.</param>
internal sealed record ThpsPark(
    int Version, int? SizeClass, int? Theme, int Width, int Height, IReadOnlyList<ThpsParkCell> Cells,
    IReadOnlyList<ThpsParkGap> Gaps);

/// <summary>Reads PlayStation park files (park<i>N</i>.prk).</summary>
/// <remarks>
///     <para>
///         The retail editors (THPS2 edmod.bin 0xA700 writes, 0xA1EC reads) store {u32 0x4E25, u32 size class, u32
///         theme}, then one 8-byte record per cell: five piece bytes (save-table numbers, 0xFF empty), a byte left
///         unwritten, and a u16 holding the used-slot count in its low three bits and two rotation bits per slot
///         above. The size class indexes the executable's table of grid sizes. Ten 36-byte gap records follow: the
///         two ends' X, slot and Z bytes in pairs, a u16 of four-bit values (two per end), a u16 of side bits (two
///         per end) under the gap's kind, a value byte and a NUL-terminated name. A kind of 0x80 marks a gap not in
///         use. Eight 8-byte records the loader copies elsewhere close the data, and the buffer is the data plus
///         0x22F bytes rounded down to 128.
///     </para>
///     <para>
///         THPS2's May 2000 demo writes 0x4E22 with the same header and cells and no gaps, rounded up to 128 bytes.
///         The March 2000 prototype saves the editor's grid as it is in memory: 24 by 24 cells of five s16 piece
///         numbers, five rotation bytes and a used-slot byte (LevelGenerator::LoadMap).
///     </para>
/// </remarks>
internal static class ThpsParkFile
{
    internal const int RetailVersion = 0x4E25;
    internal const int DemoVersion = 0x4E22;
    internal const int Slots = 5;
    internal const int GapCount = 10;
    internal const int GapSize = 36;
    internal const int TrailerSize = 64;
    private const int HeaderSize = 12;
    private const int CellSize = 8;
    private const int EmptyPiece = 0xFF;
    private const int UnusedGap = 0x80;
    private const int PrototypeSide = 24;
    private const int PrototypeCellSize = 16;
    private const int PrototypeLength = PrototypeSide * PrototypeSide * PrototypeCellSize;

    /// <summary>The length the retail editor saves for a grid of <paramref name="cells" /> cells.</summary>
    internal static int RetailLength(int cells) => ((cells * CellSize) + 0x22F) & ~0x7F;

    /// <summary>The length the May demo saves for a grid of <paramref name="cells" /> cells.</summary>
    internal static int DemoLength(int cells) => (HeaderSize + (cells * CellSize) + 0x7F) & ~0x7F;

    /// <summary>Reads a park.</summary>
    /// <param name="data">The whole file.</param>
    /// <param name="sizes">The game's grid sizes by size class, from its executable.</param>
    /// <returns>The park, or null when the data is not a park of a known layout and exact length.</returns>
    internal static ThpsPark? Read(ReadOnlySpan<byte> data, IReadOnlyList<(int Width, int Height)> sizes)
    {
        if (data.Length == PrototypeLength && !IsHeadered(data))
        {
            return ReadPrototype(data);
        }

        if (data.Length < HeaderSize)
        {
            return null;
        }

        var version = BinaryPrimitives.ReadInt32LittleEndian(data);
        var sizeClass = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        var theme = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
        if (version is not (RetailVersion or DemoVersion) || (uint)sizeClass >= (uint)sizes.Count || theme is < 0 or > 3)
        {
            return null;
        }

        var (width, height) = sizes[sizeClass];
        var cells = width * height;
        var expected = version == RetailVersion ? RetailLength(cells) : DemoLength(cells);
        if (data.Length != expected || HeaderSize + (cells * CellSize) +
            (version == RetailVersion ? (GapCount * GapSize) + TrailerSize : 0) > data.Length)
        {
            return null;
        }

        var grid = new ThpsParkCell[cells];
        for (var i = 0; i < cells; i++)
        {
            var cell = data.Slice(HeaderSize + (i * CellSize), CellSize);
            var packed = BinaryPrimitives.ReadUInt16LittleEndian(cell[6..]);
            var pieces = new int[Slots];
            var rotations = new int[Slots];
            for (var slot = 0; slot < Slots; slot++)
            {
                pieces[slot] = cell[slot] == EmptyPiece ? -1 : cell[slot];
                rotations[slot] = (packed >> (3 + (slot * 2))) & 3;
            }

            grid[i] = new ThpsParkCell(pieces, rotations, packed & 7);
        }

        var gaps = version == RetailVersion ? ReadGaps(data.Slice(HeaderSize + (cells * CellSize), GapCount * GapSize)) : [];
        return new ThpsPark(version, sizeClass, theme, width, height, grid, gaps);
    }

    /// <summary>Reads the names of the shipped parks from cdparks.txt: lines of a park number, a tab and "$name".</summary>
    /// <returns>The names by park number; lines of another shape are skipped.</returns>
    internal static IReadOnlyDictionary<int, string> ReadNames(string text)
    {
        var names = new Dictionary<int, string>();
        foreach (var line in text.Split('\n'))
        {
            var tab = line.IndexOf('\t');
            if (tab > 0 && int.TryParse(line.AsSpan(0, tab), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var number) &&
                line.AsSpan(tab + 1).TrimEnd('\r') is ['$', .. var name])
            {
                names.TryAdd(number, name.ToString());
            }
        }

        return names;
    }

    private static bool IsHeadered(ReadOnlySpan<byte> data) =>
        BinaryPrimitives.ReadInt32LittleEndian(data) is RetailVersion or DemoVersion;

    private static ThpsPark? ReadPrototype(ReadOnlySpan<byte> data)
    {
        var grid = new ThpsParkCell[PrototypeSide * PrototypeSide];
        for (var i = 0; i < grid.Length; i++)
        {
            var cell = data.Slice(i * PrototypeCellSize, PrototypeCellSize);
            var used = cell[15];
            if (used > Slots)
            {
                return null;
            }

            var pieces = new int[Slots];
            var rotations = new int[Slots];
            for (var slot = 0; slot < Slots; slot++)
            {
                pieces[slot] = BinaryPrimitives.ReadInt16LittleEndian(cell[(slot * 2)..]);
                rotations[slot] = cell[10 + slot];
                if (pieces[slot] < -1 || rotations[slot] > 3)
                {
                    return null;
                }
            }

            grid[i] = new ThpsParkCell(pieces, rotations, used);
        }

        return new ThpsPark(0, null, null, PrototypeSide, PrototypeSide, grid, []);
    }

    private static List<ThpsParkGap> ReadGaps(ReadOnlySpan<byte> records)
    {
        var gaps = new List<ThpsParkGap>();
        for (var i = 0; i < GapCount; i++)
        {
            var record = records.Slice(i * GapSize, GapSize);
            var values = BinaryPrimitives.ReadUInt16LittleEndian(record[6..]);
            var sides = BinaryPrimitives.ReadUInt16LittleEndian(record[8..]);
            var kind = (sides >> 4) & 0xFF;
            if (kind == UnusedGap)
            {
                continue;
            }

            var name = record[11..];
            var length = name.IndexOf((byte)0);
            gaps.Add(new ThpsParkGap(Encoding.Latin1.GetString(length < 0 ? name : name[..length]),
                End(record, 0, values, sides), End(record, 1, values, sides), kind, record[10]));
        }

        return gaps;
    }

    private static ThpsParkGapEnd End(ReadOnlySpan<byte> record, int end, int values, int sides) =>
        new(record[end], record[2 + end], record[4 + end], (sides >> (end * 2)) & 3, (values >> (end * 8)) & 0xF,
            (values >> ((end * 8) + 4)) & 0xF);
}
