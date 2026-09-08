using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>
///     The rail system THPS3, THPS4, THUG, THUG2 and American Sk8land share —
///     the grindable lines the engine simulates, read from the cartridge's own
///     rail records rather than fitted to anything.
///     <para>
///         <b>How the engine reaches a rail.</b> A cell record's u16 at
///         <c>+8</c> (THPS3's "detail" word) is an index into a pool of 8-byte
///         <c>{rail*, next*}</c> linked-list nodes, or <c>0xFFFF</c> for a cell with
///         none; the pool sits at the collision header's <c>+0x1C</c> pointer on
///         THPS4-Sk8land and at the level record's <c>+0x48</c> on THPS3. The walker
///         (THPS4 <c>0x0800D5D4</c>, THPS3 <c>0x080082C8</c>, THUG <c>0x0803F37A</c>,
///         THUG2 <c>0x0804F41A</c>, Sk8land <c>0x0804D79A</c>) computes the cell from
///         the skater's position, follows the list, gates each rail on a runtime
///         enable byte indexed by <c>flags &gt;&gt; 8</c>, and calls the rail's own
///         <b>snap handler</b> through a <c>bx r4</c> thunk. A rail is 48 bytes:
///         <c>{snapHandler, tangentHandler, u32 flags, P0.xyz, P1.xyz, C.xyz}</c>, the
///         points signed 20.12 world units (<c>0x3000</c> per cell).
///     </para>
///     <para>
///         <b>What the handler pairs are</b>, read from THPS4's code and
///         confirmed by per-cart geometry: a straight segment <c>P0-P1</c> whose third
///         point is authoring residue equal to the midpoint (1805 of 1806 THPS3 lines,
///         2267 of 2267 THUG); a quarter-ellipse arc from <c>P0</c> to <c>P1</c> around
///         the corner <c>C = (P1.x, P0.y)</c> or <c>(P0.x, P1.y)</c> (422 of 423 THPS3
///         arcs, 217 of 217 THUG); a ground-following line whose height comes from the
///         collision query; a gated line (flags 4) and, in THUG2 and Sk8land, a
///         snap-to-point rail at <c>C</c> (flags 5, the hydrant gaps). The pairs are
///         tabled per cart by the cartridge's game code and every record is
///         classified by the pair it names; an unknown pair is counted and skipped.
///     </para>
///     <para>
///         <b>Closure.</b> In every level of all five carts the node pool is
///         exactly <c>maxIndex + 1</c> contiguous nodes, all of which the cells'
///         lists walk, every rail pointer lands in ROM and every endpoint inside its
///         grid — 2,270 / 2,139 / 2,501 / 2,427 / 3,153 rails. Grind-gap trigger
///         volumes sit a median 0.12-0.31 world units from a rail against 2.1-4.1 for
///         random points.
///     </para>
/// </summary>
public static class GbaLaterRailNetwork
{
    /// <summary>What a rail's handler pair makes it.</summary>
    public enum RailKind
    {
        Unknown,
        Line,
        Arc,
        GroundLine,
        GatedLine,
        Point,
        ArcVariant
    }

    /// <summary>One cell in the rail records' units.</summary>
    public const int CellSpan = 0x3000;

    /// <summary>The cell word that says "no rails".</summary>
    public const int NoRails = 0xFFFF;

    public const int NodeBytes = 8;
    public const int RailBytes = 48;

    /// <summary>The later carts' header pointer to the node pool.</summary>
    public const int LaterHeaderNodePoolField = 0x1C;

    /// <summary>THPS3's level-record pointer to the node pool.</summary>
    public const int Thps3LevelRecordNodePoolField = 0x48;

    /// <summary>How far a line's stored third point may sit from the true midpoint (1/4 unit).</summary>
    public const int MidpointSlack = 0x400;

    private const uint RomBase = 0x08000000;
    private const int GameCodeOffset = 0xAC;
    private const int MaxListLength = 256;

    public static readonly HandlerTable Thps3 =
        new("AT3E", 0x08006251, 0x08006559, 0x080069B9, 0x08006C19, 0, 0x08006749);

    public static readonly HandlerTable Thps4 =
        new("AT6E", 0x0800B5A5, 0x0800B8AD, 0x0800BCC9, 0, 0, 0);

    public static readonly HandlerTable Thug =
        new("BTOE", 0x0802EC39, 0x0802EF79, 0x0802F459, 0x0802F6B9, 0, 0x0802F1BD);

    public static readonly HandlerTable Thug2 =
        new("B2TE", 0x0803DAED, 0x0803DE2D, 0x0803E321, 0x0803E5E5, 0x0803E5A1, 0);

    public static readonly HandlerTable Sk8land =
        new("BH9E", 0x08039931, 0x08039C79, 0x0803A179, 0x0803A451, 0x0803A405, 0x08039EC1);

    public static readonly IReadOnlyList<HandlerTable> Tables = [Thps3, Thps4, Thug, Thug2, Sk8land];

    /// <summary>The handler table for this ROM's game code, or null.</summary>
    public static HandlerTable? TableFor(ReadOnlySpan<byte> rom)
    {
        if (rom.Length < GameCodeOffset + 4)
        {
            return null;
        }

        var code = Encoding.ASCII.GetString(rom.Slice(GameCodeOffset, 4));
        return Tables.FirstOrDefault(t => t.GameCode == code);
    }

    /// <summary>A THPS4-Sk8land level's rails, from its collision header.</summary>
    public static Network? Read(ReadOnlySpan<byte> rom, GbaLaterCollisionSurface.Grid grid)
    {
        var pointerAt = grid.HeaderOffset + LaterHeaderNodePoolField;
        return Read(rom, pointerAt, grid.Width, grid.Height, grid.RailListIndexAt);
    }

    /// <summary>A THPS3 level's rails, from its level record.</summary>
    public static Network? Read(ReadOnlySpan<byte> rom, GbaThps3CollisionSurface.Grid grid)
    {
        var pointerAt = grid.LevelRecordOffset + Thps3LevelRecordNodePoolField;
        return Read(rom, pointerAt, grid.Width, grid.Height, (x, y) => grid.CellAt(x, y).Detail);
    }

    /// <summary>
    ///     Walks every cell's list from the node pool the pointer at
    ///     <paramref name="poolPointerAt" /> names. Null when the ROM is not one of
    ///     the five carts or the pool pointer does not land in ROM; a list that
    ///     leaves ROM or cycles ends where it breaks.
    /// </summary>
    public static Network? Read(
        ReadOnlySpan<byte> rom, int poolPointerAt, int width, int height, Func<int, int, int> railListIndexAt)
    {
        var table = TableFor(rom);
        if (table == null || poolPointerAt < 0 || poolPointerAt + 4 > rom.Length)
        {
            return null;
        }

        var pool = ReadU32(rom, poolPointerAt);
        if (!IsRomPointer(rom, pool))
        {
            return null;
        }

        var poolOffset = (int)(pool - RomBase);

        var rails = new List<Rail>();
        var railIndexByOffset = new Dictionary<int, int>();
        var cellRails = new IReadOnlyList<int>[width * height];
        var maxNode = -1;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = railListIndexAt(x, y);
                if (index == NoRails)
                {
                    cellRails[y * width + x] = [];
                    continue;
                }

                var list = new List<int>();
                var visited = new HashSet<int>();
                var node = poolOffset + index * NodeBytes;
                while (node > 0 && node + NodeBytes <= rom.Length && visited.Add(node) && list.Count < MaxListLength)
                {
                    maxNode = Math.Max(maxNode, (node - poolOffset) / NodeBytes);
                    var railPointer = ReadU32(rom, node);
                    var next = ReadU32(rom, node + 4);
                    if (railPointer != 0 && IsRomPointer(rom, railPointer)
                                         && railPointer - RomBase + RailBytes <= (uint)rom.Length)
                    {
                        var offset = (int)(railPointer - RomBase);
                        if (!railIndexByOffset.TryGetValue(offset, out var railIndex))
                        {
                            railIndex = rails.Count;
                            railIndexByOffset[offset] = railIndex;
                            rails.Add(ReadRail(rom, offset, table));
                        }

                        list.Add(railIndex);
                    }

                    node = next == 0 ? 0 : IsRomPointer(rom, next) ? (int)(next - RomBase) : 0;
                }

                cellRails[y * width + x] = list;
            }
        }

        return new Network(table, rails, cellRails, width, height, maxNode + 1);
    }

    private static Rail ReadRail(ReadOnlySpan<byte> rom, int offset, HandlerTable table)
    {
        var snap = ReadU32(rom, offset);
        return new Rail(
            offset,
            snap,
            ReadU32(rom, offset + 4),
            ReadU32(rom, offset + 8),
            ReadPoint(rom, offset + 12),
            ReadPoint(rom, offset + 24),
            ReadPoint(rom, offset + 36),
            table.Classify(snap));
    }

    private static Point3 ReadPoint(ReadOnlySpan<byte> rom, int offset)
    {
        return new Point3(
            BinaryPrimitives.ReadInt32LittleEndian(rom.Slice(offset, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(rom.Slice(offset + 4, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(rom.Slice(offset + 8, 4)));
    }

    private static bool IsRomPointer(ReadOnlySpan<byte> rom, uint value)
    {
        return value >= RomBase && value - RomBase + 4 <= (uint)rom.Length;
    }

    private static uint ReadU32(ReadOnlySpan<byte> rom, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(offset, 4));
    }

    /// <summary>A 3D point in signed 20.12 world units.</summary>
    public readonly record struct Point3(int X, int Y, int Z);

    /// <summary>One 48-byte rail record.</summary>
    public readonly record struct Rail(
        int Offset,
        uint SnapHandler,
        uint TangentHandler,
        uint Flags,
        Point3 P0,
        Point3 P1,
        Point3 C,
        RailKind Kind)
    {
        /// <summary>The low byte the skater takes as its grind type.</summary>
        public int Type => (int)(Flags & 0xFF);

        /// <summary>The runtime enable-table index; 0 means always present.</summary>
        public int GateIndex => (int)(Flags >> 8);

        /// <summary>True when the rail's presence depends on runtime state.</summary>
        public bool IsConditional => GateIndex != 0 || Kind == RailKind.GatedLine;

        /// <summary>True for a line whose stored third point is its midpoint.</summary>
        public bool HasMidpoint =>
            Math.Abs(C.X - (P0.X + P1.X) / 2) <= MidpointSlack
            && Math.Abs(C.Y - (P0.Y + P1.Y) / 2) <= MidpointSlack
            && Math.Abs(C.Z - (P0.Z + P1.Z) / 2) <= MidpointSlack;

        /// <summary>True for an arc whose centre is the corner of its endpoints.</summary>
        public bool HasCornerCentre =>
            (C.X == P1.X && C.Y == P0.Y) || (C.X == P0.X && C.Y == P1.Y);
    }

    /// <summary>The snap-handler addresses (THUMB bit set, as stored) of one cart's pairs.</summary>
    public sealed record HandlerTable(
        string GameCode,
        uint Line,
        uint Arc,
        uint GroundLine,
        uint GatedLine,
        uint Point,
        uint ArcVariant)
    {
        public RailKind Classify(uint snapHandler)
        {
            if (snapHandler == Line)
            {
                return RailKind.Line;
            }

            if (snapHandler == Arc)
            {
                return RailKind.Arc;
            }

            if (snapHandler == GroundLine)
            {
                return RailKind.GroundLine;
            }

            if (snapHandler == GatedLine)
            {
                return RailKind.GatedLine;
            }

            if (snapHandler == Point && Point != 0)
            {
                return RailKind.Point;
            }

            if (snapHandler == ArcVariant && ArcVariant != 0)
            {
                return RailKind.ArcVariant;
            }

            return RailKind.Unknown;
        }
    }

    /// <summary>A level's rails: every distinct record, and which rails each cell lists.</summary>
    public sealed record Network(
        HandlerTable Handlers,
        IReadOnlyList<Rail> Rails,
        IReadOnlyList<IReadOnlyList<int>> CellRails,
        int Width,
        int Height,
        int NodeCount)
    {
        /// <summary>The rails cell (x, y) lists, as indices into <see cref="Rails" />.</summary>
        public IReadOnlyList<int> RailsAt(int x, int y)
        {
            return CellRails[y * Width + x];
        }
    }
}
