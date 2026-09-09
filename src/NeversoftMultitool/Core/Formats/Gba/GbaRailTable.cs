using System.Buffers.Binary;
using JetBrains.Annotations;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>
///     THPS2's rails — the grindable lines the engine simulates, read from the
///     cartridge's own rail tables rather than fitted to anything.
///     <para>
///         <b>Where the engine keeps them.</b> A collision material's vtable
///         record has five slots (<see cref="GbaCollisionSurface.MaterialSlot" />), and
///         the grindable materials are the ones whose slot 3 is the rail handler at
///         <c>0x0800AB84</c> (or a wrapper that calls it): materials 25-29, 32 and 33
///         duplicate ordinary materials' height functions and add that handler. The
///         handler reads the cell record's word 1 bit 20 to choose whether the
///         <b>rail-set index</b> is the u32 at record <c>+0x18</c> (set) or <c>+0x1C</c>
///         (clear), and walks the 64-byte record at <see cref="SetTable" /> that index
///         names: 16-byte <b>placements</b>
///         <c>
///             {u32 axis, u32 flags, u32 offset,
///             u32 profile*}
///         </c>
///         walked until a null profile pointer — the loop has NO cap,
///         so set 51's four full placements make the engine read set 52's first as a
///         fifth, and this reader does the same. A <b>profile</b> is 32
///         bytes:
///         <c>
///             {u32 start, u32 end, u32 cross, u8 id, 3, u32 c3, u32 c2, u32 c1,
///             u32 c0}
///         </c>
///         .
///     </para>
///     <para>
///         <b>What a placement means,</b> in the cell's shape-transformed
///         coordinates (the dispatcher at <c>0x08023810</c> applies the record's D4
///         shape to the in-cell offset exactly as the height query does, and hands the
///         handler the pair <c>(a, b)</c>). Axis <c>0x10</c>/<c>0x20</c> run along
///         <c>b</c> with <c>a</c> fixed at <c>cross</c> / <c>0x2FFE - cross</c>;
///         <c>0x40</c>/<c>0x80</c> run along <c>a</c> with <c>b</c> fixed the same way —
///         the mirror is the low bit of each pair (<c>0x20</c>, <c>0x80</c>).
///         The profile parameter is <c>t = along + offset</c>, or
///         <c>0x3000 + offset - along</c> when flag bit 1 mirrors it, and the rail
///         exists for <c>start &lt;= t &lt; end</c> — a profile longer than one cell is
///         placed in each cell it crosses with a different offset, which is how a
///         six-cell handrail stays one continuous line. Its height is the cubic
///         <c>c0 + c1·t/S + c2·(t/S)² + c3·(t/S)³</c> with <c>S = 0x3000</c>, evaluated
///         in the engine's own 32-bit integer arithmetic: each product goes through
///         <c>0x08037950</c>, a <c>bx</c> into the IWRAM routine the slot at
///         <c>0x03001E9C</c> names, which is <c>(x × 0x15555556) &gt;&gt; 42</c> — a
///         floor of <c>x / 0x3000</c>, reproduced here verbatim rather than as a
///         divide. The value is an absolute 20.12 height; on a match the handler
///         snaps the skater's cross position to the line and the height to the
///         polynomial plus an axis-dependent <c>±0xC0</c>, and writes the profile's id
///         byte to <c>0x030039FC</c>. Material 30's own handler also falls through to
///         the rail handler when its ledge slots fail and record byte 3 is 8.
///     </para>
///     <para>
///         <b>Verified against the level data with controls.</b> Grind-gap
///         records come in pairs (flag <c>0x8000</c> start, <c>0xC000</c> end) and 25 of
///         143 grind-gap ends lie within 1/8 world unit of a decoded rail line against
///         0.22% for random points, 1 of 158 air gaps and 0 of 28 manual gaps; every
///         decode mutation (axis rule swapped, mirror on all axes, the other index
///         field, shuffled set indices, cross read from the wrong field) collapses it
///         to 0-5 of 143. Adjacent cells sharing a profile evaluate the same height at
///         their shared edge from their own frames (15 of 18 exact, 17 within a unit).
///         This is ONE of the cartridge's grind mechanisms: most other materials'
///         slot-3 handlers derive a grindable edge from the cell's own shape
///         (ledges, copings), which is where School II's handrails live.
///     </para>
///     <para>
///         <b>Census.</b> 83 set records (82 non-empty), 67 distinct profiles at
///         <c>0x0874F4E4</c>-<c>0x0874FDA4</c>; <c>c3</c> is zero in every one and
///         <c>c2</c> non-zero in one.
///     </para>
/// </summary>
public static class GbaRailTable
{
    /// <summary>Which shape-space coordinate a placement runs along, and whether its cross position is mirrored.</summary>
    public enum Axis
    {
        // Read from native axis words and recognized by Enum.IsDefined.
        [UsedImplicitly(ImplicitUseKindFlags.Access)]
        AlongB = 0x10,
        AlongBMirrored = 0x20,
        AlongA = 0x40,
        AlongAMirrored = 0x80
    }

    /// <summary>The 64-byte rail-set records.</summary>
    public const uint SetTable = 0x0874E024;

    /// <summary>The first profile follows the last set record.</summary>
    public const uint ProfileTable = 0x0874F4E4;

    public const int SetBytes = 64;
    public const int PlacementBytes = 16;
    public const int PlacementsPerSet = 4;
    public const int ProfileBytes = 32;

    /// <summary>Material 30 reaches the rail handler only when its record byte 3 is this.</summary>
    public const int LedgeMaterial = 30;

    public const int LedgeMaterialRailByte = 8;

    /// <summary>A bound on the uncapped placement walk, well past any real set.</summary>
    private const int MaxPlacementsWalked = 16;

    /// <summary>The engine's divide-by-cell: a magic multiply that floors <c>x / 0x3000</c>.</summary>
    private const long DivideMagic = 0x15555556;

    private const int DivideShift = 42;

    /// <summary>One cell in the profile parameter's units (20.12 world, 3 units).</summary>
    public const int CellSpan = GbaThumbCpu.CellSpan;

    /// <summary>What a mirrored axis subtracts the cross position from.</summary>
    public const int CrossMirror = 0x2FFE;

    /// <summary>Cell record word 1 bit that selects which word holds the set index.</summary>
    public const uint SetIndexSelectBit = 0x100000;

    public const int SetIndexFieldWhenSet = 0x18;
    public const int SetIndexFieldWhenClear = 0x1C;

    /// <summary>Placement flag bit 1: the along-axis runs backwards.</summary>
    public const int MirrorAlongFlag = 2;

    private const uint RomBase = 0x08000000;
    private const int RailSlot = 3;

    /// <summary>
    ///     The slot-3 functions that reach the rail table: the handler itself
    ///     (materials 25-29, 32), material 33's wrapper, and material 34's, which
    ///     calls both the slot-3 and slot-4 rail functions.
    /// </summary>
    public static readonly uint[] RailHandlers = [0x0800AB85, 0x0800C009, 0x0800BF8D];

    /// <summary>Reads every set record between the table and the first profile.</summary>
    public static Table Read(ReadOnlySpan<byte> rom)
    {
        var setCount = (int)((ProfileTable - SetTable) / SetBytes);
        var profiles = new Dictionary<uint, Profile>();
        var sets = new List<IReadOnlyList<Placement>>(setCount);
        for (var i = 0; i < setCount; i++)
        {
            var placements = new List<Placement>();
            var at = (int)(SetTable - RomBase) + i * SetBytes;
            for (var k = 0; k < MaxPlacementsWalked; k++)
            {
                var p = at + k * PlacementBytes;
                if (p + PlacementBytes > rom.Length)
                {
                    break;
                }

                var axis = (int)ReadU32(rom, p);
                var pointer = ReadU32(rom, p + 12);
                if (pointer == 0 || !Enum.IsDefined(typeof(Axis), axis))
                {
                    break;
                }

                if (!profiles.TryGetValue(pointer, out var profile))
                {
                    profile = ReadProfile(rom, pointer);
                    profiles[pointer] = profile;
                }

                placements.Add(new Placement(
                    (Axis)axis, (int)ReadU32(rom, p + 4), (int)ReadU32(rom, p + 8), profile));
            }

            sets.Add(placements);
        }

        return new Table(sets, profiles.Values.OrderBy(p => p.Address).ToArray());
    }

    /// <summary>True when the material's slot 3 is a rail handler.</summary>
    public static bool IsRailMaterial(ReadOnlySpan<byte> rom, int material)
    {
        return material >= 0 && material < GbaCollisionSurface.MaterialTableCount
                             && Array.IndexOf(RailHandlers,
                                 GbaCollisionSurface.MaterialSlot(rom, material, RailSlot)) >= 0;
    }

    /// <summary>
    ///     True when this cell's handler reaches the rail table: a rail material, or
    ///     material 30 with the record byte its handler tests before falling through.
    /// </summary>
    public static bool IsRailCell(ReadOnlySpan<byte> rom, GbaCollisionSurface.GbaCollisionCell cell,
        ReadOnlySpan<byte> record)
    {
        return IsRailMaterial(rom, cell.Material)
               || (cell.Material == LedgeMaterial && record[3] == LedgeMaterialRailByte);
    }

    /// <summary>The rail-set index a cell record names, by the handler's own bit rule.</summary>
    public static int SetIndexOf(ReadOnlySpan<byte> cellRecord)
    {
        var word1 = BinaryPrimitives.ReadUInt32LittleEndian(cellRecord.Slice(4, 4));
        var field = (word1 & SetIndexSelectBit) != 0 ? SetIndexFieldWhenSet : SetIndexFieldWhenClear;
        return BinaryPrimitives.ReadInt32LittleEndian(cellRecord.Slice(field, 4));
    }

    /// <summary>
    ///     The placements that reach into one cell: none unless the material is
    ///     grindable and the record's set index names a set.
    /// </summary>
    public static IReadOnlyList<Placement> PlacementsInCell(
        ReadOnlySpan<byte> rom, Table table, GbaCollisionSurface.Grid grid, int x, int y)
    {
        var cell = grid.CellAt(x, y);
        var record = grid.RecordAt(x, y).Span;
        if (!IsRailCell(rom, cell, record))
        {
            return [];
        }

        var index = SetIndexOf(record);
        if (index < 0 || index >= table.Sets.Count)
        {
            return [];
        }

        return table.Sets[index].Where(p => p.ParameterRange() != null).ToArray();
    }

    private static Profile ReadProfile(ReadOnlySpan<byte> rom, uint address)
    {
        var at = (int)(address - RomBase);
        return new Profile(
            address,
            (int)ReadU32(rom, at),
            (int)ReadU32(rom, at + 4),
            (int)ReadU32(rom, at + 8),
            rom[at + 12],
            (int)ReadU32(rom, at + 16),
            (int)ReadU32(rom, at + 20),
            (int)ReadU32(rom, at + 24),
            (int)ReadU32(rom, at + 28));
    }

    private static uint ReadU32(ReadOnlySpan<byte> rom, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(offset, 4));
    }

    /// <summary>One rail profile: its parameter range, cross position and height cubic.</summary>
    public readonly record struct Profile(
        uint Address,
        int Start,
        int End,
        int Cross,
        byte Id,
        int C3,
        int C2,
        int C1,
        int C0)
    {
        /// <summary>
        ///     The rail's absolute height (20.12) at parameter <paramref name="t" />,
        ///     in the handler's own arithmetic: 32-bit products, each divided by the
        ///     cell span, truncating toward zero.
        /// </summary>
        public int HeightAt(int t)
        {
            var h = C0;
            if (C1 != 0)
            {
                h += DivideByCell(unchecked(C1 * t));
            }

            if (C2 != 0)
            {
                h += DivideByCell(unchecked(DivideByCell(unchecked(C2 * t)) * t));
            }

            if (C3 != 0)
            {
                h += DivideByCell(unchecked(DivideByCell(unchecked(DivideByCell(unchecked(C3 * t)) * t)) * t));
            }

            return h;
        }

        // 0x03001AB8: smull by 0x15555556, asr #10 of the high word — a floor, not
        // a truncation, which matters for the profiles with negative coefficients.
        internal static int DivideByCell(int value)
        {
            return (int)((value * DivideMagic) >> DivideShift);
        }
    }

    /// <summary>One placement of a profile inside a cell.</summary>
    public readonly record struct Placement(Axis Axis, int Flags, int Offset, Profile Profile)
    {
        public bool MirrorAlong => (Flags & MirrorAlongFlag) != 0;

        /// <summary>True when the rail runs along the shape-space <c>a</c> coordinate.</summary>
        public bool AlongA => Axis is Axis.AlongA or Axis.AlongAMirrored;

        /// <summary>The fixed cross-axis coordinate the skater is snapped to.</summary>
        public int CrossPosition => Axis is Axis.AlongBMirrored or Axis.AlongAMirrored
            ? CrossMirror - Profile.Cross
            : Profile.Cross;

        /// <summary>
        ///     The profile parameters this placement covers inside its cell, or null
        ///     when the profile's range and the cell's do not meet. The along-axis
        ///     coordinate runs 0..<c>CellSpan - 1</c>; the profile applies for
        ///     <c>Start &lt;= t &lt; End</c>.
        /// </summary>
        public (int T0, int T1)? ParameterRange()
        {
            var (low, high) = MirrorAlong
                ? (Offset + 1, Offset + CellSpan)
                : (Offset, Offset + CellSpan - 1);
            var t0 = Math.Max(low, Profile.Start);
            var t1 = Math.Min(high, Profile.End - 1);
            return t0 <= t1 ? (t0, t1) : null;
        }

        /// <summary>The along-axis coordinate at parameter <paramref name="t" />.</summary>
        public int AlongAt(int t)
        {
            return MirrorAlong ? CellSpan + Offset - t : t - Offset;
        }

        /// <summary>The shape-space point and absolute height at parameter <paramref name="t" />.</summary>
        public (int A, int B, int Height) PointAt(int t)
        {
            var along = AlongAt(t);
            var cross = CrossPosition;
            return AlongA ? (along, cross, Profile.HeightAt(t)) : (cross, along, Profile.HeightAt(t));
        }
    }

    /// <summary>The whole table: every set's placements, and every profile they name.</summary>
    public sealed record Table(IReadOnlyList<IReadOnlyList<Placement>> Sets, IReadOnlyList<Profile> Profiles);
}
