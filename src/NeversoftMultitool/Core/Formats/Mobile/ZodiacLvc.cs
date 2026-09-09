using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>
///     Zodiac THPS4 LVC compression: literal and pattern runs, 16/32-bit arithmetic
///     sequences, and overlapping backward copies. Recovered from the supplied
///     application's ARM decoder at 0xC44; see docs/formats/mobile-zodiac-lvc.md.
/// </summary>
public static class ZodiacLvc
{
    public const byte Type = 0x70;
    public const int HeaderSize = 4;
    // The 24-bit decoded-length header caps each payload at 0xFFFFFF bytes.

    /// <summary>
    ///     Decodes one complete member. Both its declared output length and its
    ///     compressed input boundary must match exactly. The format has no checksum.
    /// </summary>
    public static byte[] Decompress(ReadOnlySpan<byte> data, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (data.Length < HeaderSize || data[0] != Type)
        {
            throw Invalid("missing type-0x70 header", 0);
        }

        var size = (int)(BinaryPrimitives.ReadUInt32LittleEndian(data) >> 8);
        if (size == 0)
        {
            throw Invalid("empty decoded payload", 0);
        }

        var output = new byte[size];
        var inputPosition = HeaderSize;
        var outputPosition = 0;
        while (outputPosition < size)
        {
            token.ThrowIfCancellationRequested();
            RequireInput(data, inputPosition, 1);
            var opcodeOffset = inputPosition;
            var opcode = data[inputPosition++];
            if (opcode < 0x80)
            {
                // Unlike BIOS RLE, the opcode IS the literal length, without +1.
                RequireInput(data, inputPosition, opcode);
                RequireOutput(size, outputPosition, opcode, opcodeOffset);
                data.Slice(inputPosition, opcode).CopyTo(output.AsSpan(outputPosition));
                inputPosition += opcode;
                outputPosition += opcode;
            }
            else if (opcode <= 0x82)
            {
                var width = 1 << (opcode - 0x80);
                RequireInput(data, inputPosition, 2 + width);
                var count = BinaryPrimitives.ReadUInt16BigEndian(data[inputPosition..]);
                inputPosition += 2;
                var length = count * width;
                RequireOutput(size, outputPosition, length, opcodeOffset);
                var pattern = data.Slice(inputPosition, width);
                for (var i = 0; i < count; i++)
                {
                    pattern.CopyTo(output.AsSpan(outputPosition + i * width, width));
                }

                inputPosition += width;
                outputPosition += length;
            }
            else if (opcode is 0x83 or 0x84)
            {
                var width = opcode == 0x83 ? 2 : 4;
                RequireInput(data, inputPosition, 1 + width + 2);
                var count = data[inputPosition++];
                var value = width == 2
                    ? BinaryPrimitives.ReadUInt16LittleEndian(data[inputPosition..])
                    : BinaryPrimitives.ReadUInt32LittleEndian(data[inputPosition..]);
                inputPosition += width;
                var step = BinaryPrimitives.ReadInt16LittleEndian(data[inputPosition..]);
                inputPosition += 2;
                RequireOutput(size, outputPosition, count * width, opcodeOffset);
                for (var i = 0; i < count; i++)
                {
                    if (width == 2)
                    {
                        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(outputPosition),
                            unchecked((ushort)value));
                    }
                    else
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(outputPosition), value);
                    }

                    outputPosition += width;
                    value = unchecked(value + (uint)step);
                }
            }
            else
            {
                RequireInput(data, inputPosition, 2);
                var distance = BinaryPrimitives.ReadUInt16LittleEndian(data[inputPosition..]);
                inputPosition += 2;
                var length = opcode & 0x7F;
                if (distance == 0 || distance > outputPosition)
                {
                    throw Invalid("backward copy points outside decoded data", opcodeOffset);
                }

                RequireOutput(size, outputPosition, length, opcodeOffset);
                // A forward byte copy intentionally allows source/destination overlap.
                for (var i = 0; i < length; i++)
                {
                    output[outputPosition] = output[outputPosition - distance];
                    outputPosition++;
                }
            }
        }

        if (inputPosition != data.Length)
        {
            throw Invalid("bytes remain after the declared output is complete", inputPosition);
        }

        return output;
    }

    public static bool TryDecompress(ReadOnlySpan<byte> data, out byte[] payload,
        CancellationToken token = default)
    {
        try
        {
            payload = Decompress(data, token);
            return true;
        }
        catch (InvalidDataException)
        {
            payload = [];
            return false;
        }
    }

    private static void RequireInput(ReadOnlySpan<byte> data, int position, int length)
    {
        if (length > data.Length - position)
        {
            throw Invalid("truncated opcode data", position);
        }
    }

    private static void RequireOutput(int size, int position, int length, int opcodeOffset)
    {
        if (length > size - position)
        {
            throw Invalid("opcode exceeds the declared output length", opcodeOffset);
        }
    }

    private static InvalidDataException Invalid(string reason, int position)
    {
        return new InvalidDataException($"Invalid Zodiac LVC at 0x{position:X}: {reason}");
    }
}
