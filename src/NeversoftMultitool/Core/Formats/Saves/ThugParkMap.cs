// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Saves;

/// <summary>A piece placed in a park.</summary>
/// <param name="Index">The piece's place in the game's <c>Ed_Save_Map</c> list.</param>
/// <param name="X">The cell column of the piece's corner.</param>
/// <param name="Y">The height in floor steps. Zero is the ground the park starts with.</param>
/// <param name="Z">The cell row of the piece's corner.</param>
/// <param name="Rotation">Quarter turns, 0 to 3.</param>
internal readonly record struct ThugParkPiece(int Index, int X, int Y, int Z, int Rotation);

/// <summary>One end of a gap.</summary>
/// <param name="X">The cell column.</param>
/// <param name="Y">The height in floor steps.</param>
/// <param name="Z">The cell row.</param>
/// <param name="Rotation">Quarter turns.</param>
/// <param name="LeftExtent">How many cells the gap reaches to its left.</param>
/// <param name="RightExtent">How many cells the gap reaches to its right.</param>
internal readonly record struct ThugParkGapEnd(int X, int Y, int Z, int Rotation, int LeftExtent, int RightExtent);

/// <summary>A gap between two places in a park.</summary>
/// <param name="Text">The gap's name.</param>
/// <param name="Score">The points it gives.</param>
/// <param name="CancelFlags">What ends the gap early. Null in THPS4, which does not store it.</param>
/// <param name="First">One end.</param>
/// <param name="Second">The other end.</param>
internal sealed record ThugParkGap(string Text, int Score, uint? CancelFlags, ThugParkGapEnd First, ThugParkGapEnd Second);

/// <summary>The packed map of a park from THPS4's, Underground's, Underground 2's or American Wasteland's editor.</summary>
/// <param name="Version">20001 (THPS4) or 20004 (the later games).</param>
/// <param name="Theme">The index of the park's theme.</param>
/// <param name="X">The cell column where the park starts.</param>
/// <param name="Z">The cell row where the park starts.</param>
/// <param name="Width">The park's width in cells.</param>
/// <param name="Length">The park's length in cells.</param>
/// <param name="MaximumPlayers">How many players the park holds. Null in THPS4, which does not store it.</param>
/// <param name="TimeOfDayScript">The script that sets the time of day. Null in THPS4, zero when none is chosen.</param>
/// <param name="Name">The park's name.</param>
/// <param name="FloorSide">How many cells the floor has on each side, the border cell around the largest park included.</param>
/// <param name="Floor">The height of every floor cell in floor steps, row after row within each column.</param>
/// <param name="Pieces">The placed pieces, without the risers the game rebuilds from the floor.</param>
/// <param name="Gaps">The gaps.</param>
/// <remarks>
///     THUG source, Sk/ParkEditor2/EdMap.h and EdMap.cpp (<c>CompressedMapHeader</c>, <c>CompressedGap</c>,
///     <c>write_compressed_map_buffer</c>). THPS4's older layout is measured from the 25 parks on its disc: a header without
///     the player count and time of day, a 42-cell floor, gaps without cancel flags, and a checksum that ends before the
///     gaps. The same parks converted to versions 20000 and 20002 are left over on Underground's disc, whose game loads
///     neither; they carry no valid checksum and are refused.
/// </remarks>
internal sealed record ThugParkMap(int Version, int Theme, int X, int Z, int Width, int Length, int? MaximumPlayers,
    uint? TimeOfDayScript, string Name, int FloorSide, IReadOnlyList<sbyte> Floor, IReadOnlyList<ThugParkPiece> Pieces,
    IReadOnlyList<ThugParkGap> Gaps)
{
    /// <summary>The size of the buffer the games store and load the map in.</summary>
    internal const int BufferBytes = 15000;

    private const int NameBytes = 64;
    private const int PieceBytes = 8;
    private const int GapTextBytes = 32;

    private static readonly Layout Thps4 = new(84, 20, 42, 44, false);
    private static readonly Layout Later = new(92, 28, 58, 48, true);

    /// <summary>The height of one end of a floor cell's column and row.</summary>
    internal int FloorHeight(int x, int z) => Floor[x * FloorSide + z];

    /// <summary>Whether the data starts with the header of a map this reader knows.</summary>
    internal static bool HasKnownVersion(ReadOnlySpan<byte> data) =>
        data.Length == BufferBytes && LayoutOf(Word(data, 6)) is not null;

    /// <summary>Decodes a map.</summary>
    /// <param name="data">The whole buffer.</param>
    /// <exception cref="InvalidDataException">The map has another version, is damaged, or states another size than it has.</exception>
    internal static ThugParkMap Read(ReadOnlySpan<byte> data)
    {
        if (data.Length != BufferBytes)
        {
            throw new InvalidDataException($"A park map has {BufferBytes} bytes, not {data.Length}.");
        }

        var version = Word(data, 6);
        var layout = LayoutOf(version) ?? throw new InvalidDataException($"Park map version {version} is not supported.");
        var pieceCount = Word(data, 16);
        var gapCount = Word(data, 18);
        var piecesAt = layout.HeaderBytes + layout.FloorSide * layout.FloorSide;
        var gapsAt = piecesAt + pieceCount * PieceBytes;
        var end = gapsAt + gapCount * layout.GapBytes;
        if (end > data.Length || Word(data, 4) != end)
        {
            throw new InvalidDataException($"The park map states {Word(data, 4)} bytes but its contents take {end}.");
        }

        var summed = layout.IsLater ? data[4..] : data[4..gapsAt];
        if (NeversoftChecksum.Of(summed) != BinaryPrimitives.ReadUInt32LittleEndian(data))
        {
            throw new InvalidDataException("The park map is damaged: its checksum does not match.");
        }

        var floor = new sbyte[layout.FloorSide * layout.FloorSide];
        for (var cell = 0; cell < floor.Length; cell++)
        {
            floor[cell] = (sbyte)data[layout.HeaderBytes + cell];
        }

        var pieces = new ThugParkPiece[pieceCount];
        for (var piece = 0; piece < pieceCount; piece++)
        {
            pieces[piece] = ReadPiece(data.Slice(piecesAt + piece * PieceBytes, PieceBytes));
        }

        var gaps = new ThugParkGap[gapCount];
        for (var gap = 0; gap < gapCount; gap++)
        {
            gaps[gap] = ReadGap(data.Slice(gapsAt + gap * layout.GapBytes, layout.GapBytes), layout.IsLater);
        }

        return new ThugParkMap(version, Word(data, 8), data[12], data[13], data[14], data[15],
            layout.IsLater ? data[20] : null, layout.IsLater ? BinaryPrimitives.ReadUInt32LittleEndian(data[24..]) : null,
            Text(data.Slice(layout.NameAt, NameBytes)), layout.FloorSide, floor, pieces, gaps);
    }

    private static ThugParkPiece ReadPiece(ReadOnlySpan<byte> entry)
    {
        var first = BinaryPrimitives.ReadUInt32LittleEndian(entry);
        var second = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
        return new ThugParkPiece((int)(first & 1023), (int)(first >> 10 & 255), (int)(second >> 2 & 31) - 16,
            (int)(first >> 18 & 255), (int)(second & 3));
    }

    private static ThugParkGap ReadGap(ReadOnlySpan<byte> entry, bool hasCancelFlags) => new(
        Text(entry.Slice(10, GapTextBytes)), Word(entry, 42),
        hasCancelFlags ? BinaryPrimitives.ReadUInt32LittleEndian(entry[44..]) : null, ReadGapEnd(entry, 0), ReadGapEnd(entry, 1));

    private static ThugParkGapEnd ReadGapEnd(ReadOnlySpan<byte> entry, int half) => new(entry[half], entry[2 + half] - 8,
        entry[4 + half], entry[8] >> (half * 4) & 15, entry[6 + half] >> 4, entry[6 + half] & 15);

    private static Layout? LayoutOf(int version) => version switch
    {
        20001 => Thps4,
        20004 => Later,
        _ => null
    };

    private static int Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);

    private static string Text(ReadOnlySpan<byte> field)
    {
        var end = field.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end < 0 ? field : field[..end]);
    }

    private sealed record Layout(int HeaderBytes, int NameAt, int FloorSide, int GapBytes, bool IsLater);
}
