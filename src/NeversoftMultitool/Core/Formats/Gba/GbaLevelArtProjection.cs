using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>
///     The engine's world → isometric-art transform, and the per-level origin it
///     needs.
/// </summary>
/// <remarks>
///     <code>
///     artX = X0 + 16·(wy − wx)
///     artY = Y0 +  8·(wx + wy) − 16·z      (world units; a collision cell = 3 units)
///     </code>
///     The 16/8/−16 pixels-per-world-unit constants are engine-wide; the origin
///     <c>(X0, Y0)</c> is stored per level in the record at <c>+0x64/+0x68</c> as
///     signed 24.8 fixed (every level decodes to whole pixels). Established
///     dynamically — skater world coordinates captured at the engine's collision
///     query (0x08023168) chained to the shadow sprite's OAM screen position across
///     three attract-demo levels, median residual ~1 px — then the origin was found
///     as a ROM field, making the whole transform media-derived.
///     <para>
///         Caveats that survive: the <c>−16</c> was measured over ground z 0–10.5, so
///         kill-wall heights extrapolate; six of the nine levels' origins are ROM-read
///         but not demo-visited; and the <c>+0x64/+0x68</c> identification is numeric
///         (three independently fitted origins matched the fields), not traced through
///         the loader's <c>ldr</c> instructions.
///     </para>
///     <para>
///         This exists because the transform had been written out three times — the
///         collision overlay, the 3D writer's UVs, and the research notes — and a
///         constant that appears three times is one that can disagree with itself.
///     </para>
/// </remarks>
public static class GbaLevelArtProjection
{
    /// <summary>Art pixels per world unit along the isometric x axis.</summary>
    public const double PixelsPerUnitX = 16.0;

    /// <summary>Art pixels per world unit along the isometric y axis.</summary>
    public const double PixelsPerUnitY = 8.0;

    /// <summary>Art pixels per world unit of height. Negative: up on screen.</summary>
    public const double PixelsPerUnitZ = -16.0;

    /// <summary>World units spanned by one collision cell.</summary>
    public const double WorldUnitsPerCell = 3.0;

    private const int OriginField = 0x64;

    /// <summary>
    ///     THPS3's origin records follow its nine level records: <c>0x240</c> bytes
    ///     each, opening with the level's id word (<c>0x16F</c>-<c>0x175</c> for
    ///     levels 0-6, <c>0x177</c> for Training, 0 for the empty ninth) and holding
    ///     the origin at <c>+0x238/+0x23C</c> as 20.12 raw units (px = raw / 256).
    ///     The loader at <c>0x0800DC0C</c> copies them to <c>0x0200015C/0x02000160</c>
    ///     and every sprite projection adds them. Level 8's record is empty and the
    ///     game draws it with Foundry's.
    /// </summary>
    public const int Thps3OriginRecordStride = 0x240;

    public const int Thps3OriginField = 0x238;
    public const int Thps3LevelIdBase = 0x16F;
    public const int Thps3LevelIdEnd = 0x180;
    public const int Thps3LevelCount = 9;

    /// <summary>
    ///     THPS4 keeps a <c>0x1624</c>-byte record per parent slot at
    ///     <see cref="Thps4OriginTable" /> with the origin at <c>+0x161C/+0x1620</c>;
    ///     the loader at <c>0x0801D64A</c> reads it into <c>0x02000540/0x02000544</c>
    ///     for six projection sites. The slot is the level's index in the parent
    ///     table at <see cref="Thps4ParentTable" /> (stride <c>0x3C</c>). Slots 1-6
    ///     carry exactly THPS3's levels 2-7 origins, the ported levels.
    /// </summary>
    public const int Thps4OriginTable = 0x080B1360;

    public const int Thps4OriginRecordStride = 0x1624;
    public const int Thps4OriginField = 0x161C;
    public const int Thps4ParentTable = 0x080B0D98;
    public const int Thps4ParentRecordStride = 0x3C;
    public const int Thps4SlotCount = 9;

    private const uint RomBase = 0x08000000;
    private const int RawPerPixel = 256;
    private const int MinOriginPixels = -1024;
    private const int MaxOriginPixels = 8192;
    private const string Thps4GameCode = "AT6E";

    /// <summary>Reads the registration from the record layout matched to the source cartridge.</summary>
    internal static (double X, double Y)? ReadStoredOrigin(ReadOnlySpan<byte> rom, int trueRecordOffset,
        GbaThps3LevelArt.Thps3Level? thps3, GbaLaterLevelArt.LaterLevel? later) => (thps3, later) switch
    {
        (_, { } level) => TryReadLaterOrigin(rom, level),
        ({ } level, _) => TryReadThps3Origin(rom, level),
        _ => TryReadOrigin(rom, trueRecordOffset)
    };

    /// <summary>The verified stored origin for an authored level of the later GBA generation.</summary>
    internal static (double X, double Y)? TryReadLaterOrigin(ReadOnlySpan<byte> rom, GbaLaterLevelArt.LaterLevel level)
    {
        if (rom.Length < 0xB0) return null;
        // These loaders read two signed whole-pixel words from the selected parent.
        // Their projectors add the words to (y-x)>>8 and (((x+y)/2)-z)>>8 on Q12 input.
        (int Table, int Stride, int Slots, int Origin) layout = Encoding.ASCII.GetString(rom.Slice(0xAC, 4)) switch
        {
            "BTOE" => (0xCC4A8, 0x44, 10, 0x38), // THUG: 0800A584 -> 0803E37C; projector 0803E270
            "B2TE" => (0xDF35C, 0x44, 7, 0x38),  // THUG2: 08015F4C -> 0804E3F0; projector 0804E2E4
            "BH9E" => (0xFB584, 0x48, 12, 0x3C), // Sk8land: 0801629C -> 0804C4E4; projector 0804C3C8
            _ => default
        };
        if (layout.Stride == 0) return TryReadThps4Origin(rom, level);

        // Sk8land reorders the parent slots relative to the art table. Use the
        // original parent's +0x24 link to verify which artwork receives this origin.
        int parent = level.LevelRecordOffset;
        if (parent < layout.Table || parent >= layout.Table + layout.Stride * layout.Slots ||
            (parent - layout.Table) % layout.Stride != 0 || parent > rom.Length - layout.Stride ||
            (uint)level.ArtRecordOffset >= (uint)rom.Length ||
            BinaryPrimitives.ReadUInt32LittleEndian(rom[(parent + 0x24)..]) != RomBase + (uint)level.ArtRecordOffset)
            return null;

        int x = BinaryPrimitives.ReadInt32LittleEndian(rom[(parent + layout.Origin)..]);
        int y = BinaryPrimitives.ReadInt32LittleEndian(rom[(parent + layout.Origin + 4)..]);
        return x is >= MinOriginPixels and <= MaxOriginPixels && y is >= MinOriginPixels and <= MaxOriginPixels
            ? (x, y) : null;
    }

    /// <summary>
    ///     THPS3's stored origin for a level, in pixels; level 8 falls back to level
    ///     0's the way the game does. Null when the record does not carry its id.
    /// </summary>
    public static (double X, double Y)? TryReadThps3Origin(ReadOnlySpan<byte> rom, GbaThps3LevelArt.Thps3Level level)
    {
        if ((uint)level.Index >= Thps3LevelCount)
        {
            return null;
        }
        var table = level.LevelRecordOffset - level.Index * GbaThps3LevelArt.LevelRecordStride
                    + Thps3LevelCount * GbaThps3LevelArt.LevelRecordStride;
        var record = table + level.Index * Thps3OriginRecordStride;
        if (table < 0 || record < table || record > rom.Length - Thps3OriginRecordStride)
        {
            return null;
        }
        var id = BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(record, 4));
        // The empty ninth slot reuses Foundry. A missing origin anywhere else is unknown.
        if (level.Index == Thps3LevelCount - 1 && id == 0)
        {
            record = table;
            id = BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(record, 4));
        }
        return id is >= Thps3LevelIdBase and < Thps3LevelIdEnd
            ? ReadRawOrigin(rom, record + Thps3OriginField) : null;
    }

    /// <summary>
    ///     THPS4's stored origin for a level, in pixels, or null on any other cart
    ///     or when the level's parent record is not a slot of the parent table.
    /// </summary>
    public static (double X, double Y)? TryReadThps4Origin(ReadOnlySpan<byte> rom, GbaLaterLevelArt.LaterLevel level)
    {
        if (rom.Length < 0xB0 || Encoding.ASCII.GetString(rom.Slice(0xAC, 4)) != Thps4GameCode)
        {
            return null;
        }

        var parentTable = Thps4ParentTable - (int)RomBase;
        var delta = level.LevelRecordOffset - parentTable;
        if (delta < 0 || delta % Thps4ParentRecordStride != 0)
        {
            return null;
        }

        var slot = delta / Thps4ParentRecordStride;
        if (slot >= Thps4SlotCount)
        {
            return null;
        }

        var record = Thps4OriginTable - (int)RomBase + slot * Thps4OriginRecordStride;
        if (record + Thps4OriginRecordStride > rom.Length)
        {
            return null;
        }

        return ReadRawOrigin(rom, record + Thps4OriginField);
    }

    private static (double X, double Y)? ReadRawOrigin(ReadOnlySpan<byte> rom, int at)
    {
        var x = BinaryPrimitives.ReadInt32LittleEndian(rom.Slice(at, 4));
        var y = BinaryPrimitives.ReadInt32LittleEndian(rom.Slice(at + 4, 4));
        var px = x / (double)RawPerPixel;
        var py = y / (double)RawPerPixel;
        if (px is < MinOriginPixels or > MaxOriginPixels || py is < MinOriginPixels or > MaxOriginPixels)
        {
            return null;
        }

        return (px, py);
    }

    /// <summary>
    ///     The level's art origin in whole pixels, or null when the record does not
    ///     reach far enough to carry one.
    /// </summary>
    public static (double X, double Y)? TryReadOrigin(ReadOnlySpan<byte> rom, int trueRecordOffset)
    {
        if (trueRecordOffset < 0 || trueRecordOffset + OriginField + 8 > rom.Length)
        {
            return null;
        }

        var x = BinaryPrimitives.ReadInt32LittleEndian(rom.Slice(trueRecordOffset + OriginField, 4));
        var y = BinaryPrimitives.ReadInt32LittleEndian(rom.Slice(trueRecordOffset + OriginField + 4, 4));
        return (x / 256.0, y / 256.0);
    }

    /// <summary>Project a world point onto the level's art.</summary>
    public static (double X, double Y) Project(
        (double X, double Y) origin, double worldX, double worldY, double worldZ)
    {
        return (origin.X + PixelsPerUnitX * (worldY - worldX),
            origin.Y + PixelsPerUnitY * (worldX + worldY) + PixelsPerUnitZ * worldZ);
    }

    /// <summary>
    ///     The world position of a sub-sample within a collision cell, where
    ///     <paramref name="i" /> and <paramref name="j" /> run 0..<paramref name="subDivisions" />.
    /// </summary>
    public static (double X, double Y) CellSamplePosition(
        int gridX, int gridY, int i, int j, int subDivisions)
    {
        return ((gridX + (double)i / subDivisions) * WorldUnitsPerCell,
            (gridY + (double)j / subDivisions) * WorldUnitsPerCell);
    }

    /// <summary>
    ///     How much art area one unit of world area covers, given the surface's
    ///     slope. Flat ground yields <c>-256</c>.
    /// </summary>
    /// <remarks>
    ///     This is the Jacobian determinant of <see cref="Project" /> with respect to
    ///     world <c>(x, y)</c>, taking <c>z = h(x, y)</c>:
    ///     <code>
    ///     du/dx = -16      du/dy = +16
    ///     dv/dx = 8 - 16·hx    dv/dy = 8 - 16·hy
    ///     det   = 256·(hx + hy - 1)
    ///     </code>
    ///     It is <b>zero</b> where the surface rises at 45° in the combined view
    ///     direction, and changes sign past that: the engine's single baked view
    ///     folds. A surface at that slope projects to no art area at all, so no
    ///     texture mapping can be faithful there — which is what "the diagonals look
    ///     wavy" is. It is a property of the projection, not of any approximation
    ///     this tool makes.
    /// </remarks>
    public static double ProjectedAreaPerWorldArea(double slopeX, double slopeY)
    {
        return 256.0 * (slopeX + slopeY - 1.0);
    }

    /// <summary>
    ///     Whether a surface of this slope is at or past the fold, where the art
    ///     carries no usable detail.
    /// </summary>
    /// <remarks>
    ///     Threshold-free on purpose: flat ground gives a negative determinant, so
    ///     "the sign has flipped" IS the criterion. Measured over all nine THPS2
    ///     levels, quads on the near side average well under one art pixel of
    ///     mapping error, while quads past it average 5-17 px and reach 268.
    /// </remarks>
    public static bool IsGrazing(double slopeX, double slopeY)
    {
        return ProjectedAreaPerWorldArea(slopeX, slopeY) >= 0.0;
    }
}
