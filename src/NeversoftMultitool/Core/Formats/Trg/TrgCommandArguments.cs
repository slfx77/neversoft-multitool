using System.Text;
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Trg;

/// <summary>
///     Reads the arguments of one TRG command from its <see cref="TrgCommandLayout" />,
///     never past the end of the command list. A layout cut short by the end of
///     the list keeps the arguments that fit.
/// </summary>
internal static class TrgCommandArguments
{
    /// <summary>The halfword that closes a box loop and a CutSceneScript payload.</summary>
    internal const ushort ListEndMarker = 0x00FF;

    private const int BoxBytes = TrgBox.ArgumentCount * sizeof(int);

    /// <summary>
    ///     Appends the arguments of a command with <paramref name="layout" /> to
    ///     <paramref name="args" />: uint16 words as <see cref="ushort" />, int16
    ///     values as <see cref="short" />, strings and "0x…" checksums as
    ///     <see cref="string" />, and box bounds as <see cref="double" /> through
    ///     <see cref="TrgBox.ToArgument" />.
    /// </summary>
    internal static void Read(EndianBinaryReader reader, long endPos, TrgCommandLayout layout, List<object> args)
    {
        switch (layout.Kind)
        {
            case TrgCommandArgumentKind.Halfwords:
                ReadHalfwords(reader, endPos, layout.Halfwords, args);
                break;

            case TrgCommandArgumentKind.String:
                args.Add(ReadString(reader, endPos));
                break;

            case TrgCommandArgumentKind.StringAndThreeHalfwords:
                args.Add(ReadString(reader, endPos));
                ReadHalfwords(reader, endPos, 3, args);
                break;

            case TrgCommandArgumentKind.StringList:
                ReadStringList(reader, endPos, args);
                break;

            case TrgCommandArgumentKind.ChecksumAndThreeHalfwords:
                ReadChecksums(reader, endPos, 1, args);
                ReadHalfwords(reader, endPos, 3, args);
                break;

            case TrgCommandArgumentKind.ChecksumAndInt16:
                ReadChecksums(reader, endPos, 1, args);
                if (reader.BaseStream.Position + 2 <= endPos)
                {
                    args.Add(reader.ReadInt16());
                }

                break;

            case TrgCommandArgumentKind.Boxes:
                ReadBoxes(reader, endPos, args);
                break;

            case TrgCommandArgumentKind.VisibilityAndBoxes:
                ReadHalfwords(reader, endPos, 2, args);
                ReadBoxes(reader, endPos, args);
                break;

            case TrgCommandArgumentKind.VisibilityAndBoxesEitherGeneration:
                ReadVisibilityEitherGeneration(reader, endPos, args);
                break;

            case TrgCommandArgumentKind.ValueAndChecksumList:
                ReadValueAndChecksumList(reader, endPos, args);
                break;

            case TrgCommandArgumentKind.HalfwordRuns:
                ReadHalfwordRuns(reader, endPos, args);
                break;
        }
    }

    /// <summary>
    ///     Reads a NUL-terminated string and moves to the next 2-byte boundary.
    ///     Throws <see cref="InvalidDataException" /> when the terminator or the
    ///     aligned end lies outside <paramref name="endPos" /> or the stream.
    /// </summary>
    internal static string ReadString(EndianBinaryReader reader, long endPos)
    {
        var startPos = reader.BaseStream.Position;
        var streamLength = reader.BaseStream.Length;
        var sb = new StringBuilder();
        while (reader.BaseStream.Position < endPos && reader.BaseStream.Position < streamLength)
        {
            var b = reader.ReadByte();
            if (b == 0)
            {
                var alignedPos = (reader.BaseStream.Position + 1) & ~1L;
                if (alignedPos > endPos || alignedPos > streamLength)
                {
                    throw new InvalidDataException(
                        $"TRG string at position {startPos} cannot align to position {alignedPos} " +
                        $"within boundary {endPos} and stream length {streamLength}.");
                }

                reader.BaseStream.Position = alignedPos;
                return sb.ToString();
            }

            sb.Append((char)b);
        }

        throw new InvalidDataException(
            $"TRG string at position {startPos} is not NUL-terminated within boundary {endPos}.");
    }

    /// <summary>Moves to the next 4-byte boundary of the stream.</summary>
    internal static void Align4(EndianBinaryReader reader)
    {
        var pos = reader.BaseStream.Position;
        if (pos % 4 != 0)
        {
            reader.BaseStream.Position = pos + (4 - pos % 4);
        }
    }

    private static void ReadHalfwords(EndianBinaryReader reader, long endPos, int count, List<object> args)
    {
        for (var i = 0; i < count && reader.BaseStream.Position + 2 <= endPos; i++)
        {
            args.Add(reader.ReadUInt16());
        }
    }

    private static void ReadChecksums(EndianBinaryReader reader, long endPos, int count, List<object> args)
    {
        Align4(reader);
        for (var i = 0; i < count && reader.BaseStream.Position + 4 <= endPos; i++)
        {
            args.Add($"0x{reader.ReadUInt32():X8}");
        }
    }

    private static void ReadStringList(EndianBinaryReader reader, long endPos, List<object> args)
    {
        while (reader.BaseStream.Position + 1 <= endPos)
        {
            var text = ReadString(reader, endPos);
            if (text.Length == 0)
            {
                break;
            }

            args.Add(text);
        }
    }

    /// <summary>
    ///     The box loop shared by KillEverythingInBox and the SetVisibilityInBox
    ///     family: while the halfword at the read position is not 0x00FF, align to
    ///     4 and read min x, y, z then max x, y, z as int32; then step past the
    ///     0x00FF. A box the list cannot hold whole is not read, and the loop then
    ///     takes the rest of the list, so its bytes are not read as opcodes.
    /// </summary>
    private static void ReadBoxes(EndianBinaryReader reader, long endPos, List<object> args)
    {
        while (reader.BaseStream.Position + 2 <= endPos)
        {
            if (PeekUInt16(reader) == ListEndMarker)
            {
                reader.BaseStream.Position += 2;
                return;
            }

            Align4(reader);
            if (reader.BaseStream.Position + BoxBytes > endPos)
            {
                reader.BaseStream.Position = endPos;
                return;
            }

            for (var i = 0; i < TrgBox.ArgumentCount; i++)
            {
                args.Add(TrgBox.ToArgument(reader.ReadInt32()));
            }
        }
    }

    /// <summary>
    ///     SetVisibilityInBox (0x8D) in a file whose generation is not known. The
    ///     Apocalypse and THPS1 1999-1-4 executables read only the visible flag
    ///     before the box loop; THPS1 final and every later executable also read
    ///     the in flag. The in flag is taken when the next halfword is 0 or 1 and a
    ///     box loop after it closes inside the list; otherwise the visible flag
    ///     alone is taken when a box loop straight after it closes inside the list;
    ///     a list that closes neither way is read with both flags.
    /// </summary>
    private static void ReadVisibilityEitherGeneration(EndianBinaryReader reader, long endPos, List<object> args)
    {
        if (reader.BaseStream.Position + 2 > endPos)
        {
            return;
        }

        args.Add(reader.ReadUInt16());
        var afterVisible = reader.BaseStream.Position;
        var carriesIn = afterVisible + 2 <= endPos
                        && PeekUInt16(reader) <= 1
                        && BoxLoopClosesWithin(reader, afterVisible + 2, endPos);
        if (carriesIn || !BoxLoopClosesWithin(reader, afterVisible, endPos))
        {
            ReadHalfwords(reader, endPos, 1, args);
        }

        ReadBoxes(reader, endPos, args);
    }

    /// <summary>
    ///     Whether a box loop starting at <paramref name="start" /> reaches its
    ///     0x00FF inside the list. The read position is left unchanged.
    /// </summary>
    private static bool BoxLoopClosesWithin(EndianBinaryReader reader, long start, long endPos)
    {
        var restore = reader.BaseStream.Position;
        try
        {
            var position = start;
            while (position + 2 <= endPos)
            {
                reader.BaseStream.Position = position;
                if (reader.ReadUInt16() == ListEndMarker)
                {
                    return true;
                }

                var aligned = (position + 3) & ~3L;
                if (aligned + BoxBytes > endPos)
                {
                    return false;
                }

                position = aligned + BoxBytes;
            }

            return false;
        }
        finally
        {
            reader.BaseStream.Position = restore;
        }
    }

    /// <summary>
    ///     The Spider-Man 0xC1/0xC2 handler: an int16 value, a uint16 count, align
    ///     to 4, then count uint32 checksums (kept as "0x…" strings).
    /// </summary>
    private static void ReadValueAndChecksumList(EndianBinaryReader reader, long endPos, List<object> args)
    {
        if (reader.BaseStream.Position + 2 > endPos)
        {
            return;
        }

        args.Add(reader.ReadInt16());
        if (reader.BaseStream.Position + 2 > endPos)
        {
            return;
        }

        var count = reader.ReadUInt16();
        args.Add(count);
        ReadChecksums(reader, endPos, count, args);
    }

    /// <summary>
    ///     CutSceneScript (0xC7): uint16 runs, each closed by a zero; the payload
    ///     ends where a closing zero is followed by 0x00FF. Every halfword before
    ///     that final zero is kept, the inner closing zeros included.
    /// </summary>
    private static void ReadHalfwordRuns(EndianBinaryReader reader, long endPos, List<object> args)
    {
        while (reader.BaseStream.Position + 2 <= endPos)
        {
            var value = reader.ReadUInt16();
            if (value == 0
                && reader.BaseStream.Position + 2 <= endPos
                && PeekUInt16(reader) == ListEndMarker)
            {
                reader.BaseStream.Position += 2;
                return;
            }

            args.Add(value);
        }
    }

    private static ushort PeekUInt16(EndianBinaryReader reader)
    {
        var position = reader.BaseStream.Position;
        var value = reader.ReadUInt16();
        reader.BaseStream.Position = position;
        return value;
    }
}
