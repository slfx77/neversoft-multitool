using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Reads the two authored backdrop fill dimensions from the P8 renderer bytecode; never executes Java.</summary>
internal static class P8CanvasMetrics
{
    internal static (int Width, int Height, int Projection) Read(byte[] data)
    {
        if (data.Length > 2 * 1024 * 1024)
        {
            throw Invalid();
        }

        var reader = new Cursor(data);
        if (reader.U32() != 0xCAFEBABE)
        {
            throw Invalid();
        }

        reader.Skip(4);
        var pool = new Constant[reader.U16()];
        var poolIndex = 1;
        while (poolIndex < pool.Length)
        {
            var tag = reader.U8();
            pool[poolIndex] = tag switch
            {
                1 => new Constant(tag, Encoding.UTF8.GetString(reader.Bytes(reader.U16())), 0, 0),
                3 or 4 => new Constant(tag, null, unchecked((int)reader.U32()), 0),
                5 or 6 => new Constant(tag, null, unchecked((int)reader.U32()), unchecked((int)reader.U32())),
                7 or 8 or 16 or 19 or 20 => new Constant(tag, null, reader.U16(), 0),
                9 or 10 or 11 or 12 or 17 or 18 => new Constant(tag, null, reader.U16(), reader.U16()),
                15 => new Constant(tag, null, reader.U8(), reader.U16()),
                _ => throw Invalid()
            };
            if (tag is 5 or 6 && poolIndex + 1 >= pool.Length)
            {
                throw Invalid();
            }

            poolIndex += tag is 5 or 6 ? 2 : 1;
        }

        reader.Skip(6);
        reader.Skip(reader.U16() * 2);
        var fields = reader.U16();
        for (var index = 0; index < fields; index++)
        {
            reader.Skip(6);
            SkipAttributes(ref reader);
        }

        var methods = reader.U16();
        var found = new List<(int, int, int)>();
        for (var index = 0; index < methods; index++)
        {
            reader.Skip(4);
            var descriptor = ReadText(pool, reader.U16());
            var attributes = reader.U16();
            for (var attribute = 0; attribute < attributes; attribute++)
            {
                var name = ReadText(pool, reader.U16());
                var bytes = reader.Bytes(reader.Length());
                if (descriptor != "(Ljavax/microedition/lcdui/Graphics;IIII)V" || name != "Code")
                {
                    continue;
                }

                var code = new Cursor(bytes);
                code.Skip(4);
                found.Add(ReadRenderer(code.Bytes(code.Length()), pool));
            }
        }

        SkipAttributes(ref reader);
        if (reader.Remaining != 0 || found.Count != 1)
        {
            throw Invalid();
        }

        return found[0];
    }

    private static (int, int, int) ReadRenderer(ReadOnlySpan<byte> code, Constant[] pool)
    {
        var instructions = new List<Instruction>();
        var width = 0;
        var horizonLocal = -1;
        var projection = 0;
        for (var position = 0; position < Math.Min(code.Length, 4096);)
        {
            var opcode = code[position];
            var length = opcode switch
            {
                <= 0x0f or >= 0x1a and <= 0x35 or >= 0x3b and <= 0x83 or >= 0x85 and <= 0x98 or
                    >= 0xac and <= 0xb1 or 0xbe or 0xbf or 0xc2 or 0xc3 => 1,
                0x10 or 0x12 or >= 0x15 and <= 0x19 or >= 0x36 and <= 0x3a or 0xa9 or 0xbc => 2,
                0x11 or 0x13 or 0x14 or 0x84 or >= 0x99 and <= 0xa8 or >= 0xb2 and <= 0xb8 or
                    0xbb or 0xbd or 0xc0 or 0xc1 or 0xc6 or 0xc7 => 3,
                0xc5 => 4,
                0xb9 or 0xba or 0xc8 or 0xc9 => 5,
                _ => throw Invalid()
            };
            if (length > code.Length - position)
            {
                throw Invalid();
            }

            int? literal = null;
            var operand = length switch
            {
                2 => code[position + 1],
                >= 3 => BinaryPrimitives.ReadUInt16BigEndian(code[(position + 1)..]),
                _ => 0
            };
            if (opcode is >= 0x02 and <= 0x08)
            {
                literal = opcode - 3;
            }
            else if (opcode == 0x10)
            {
                literal = (sbyte)code[position + 1];
            }
            else if (opcode == 0x11)
            {
                literal = (short)operand;
            }
            else if (opcode is 0x12 or 0x13)
            {
                var constant = Get(pool, opcode == 0x12
                    ? code[position + 1]
                    : BinaryPrimitives.ReadUInt16BigEndian(code[(position + 1)..]));
                if (constant.Tag == 3)
                {
                    literal = constant.A;
                }
            }
            else if (opcode == 0x6c && instructions.Count >= 8)
            {
                // Horizon divisor: LITERAL, aload_0, getfield short[], 1,
                // saload, imul, 8, ishr, idiv. Arithmetic replacing the
                // literal or array indexing is deliberately unsupported.
                var part = instructions.TakeLast(8).ToArray();
                if (part[0].Literal is >= 1000 and <= 30000 && part[1].Opcode == 0x2a &&
                    part[2].Opcode == 0xb4 && IsField(pool, part[2].Operand, "[S") &&
                    part[3].Opcode == 0x04 && part[4].Opcode == 0x35 && part[5].Opcode == 0x68 &&
                    part[6].Literal == 8 && part[7].Opcode == 0x7a)
                {
                    if (projection != 0)
                    {
                        throw Invalid();
                    }

                    projection = part[0].Literal!.Value;
                }
            }
            else if (opcode == 0xb6 && IsFillRect(pool, BinaryPrimitives.ReadUInt16BigEndian(code[(position + 1)..])))
            {
                if (width == 0)
                {
                    // aload_1, 0, 0, WIDTH, iload horizon, aload_0,
                    // getfield int upperInset, isub. WIDTH is an argument,
                    // rather than an unrelated literal somewhere in the method.
                    if (instructions.Count < 8)
                    {
                        throw Invalid();
                    }

                    var prelude = instructions.TakeLast(8).ToArray();
                    if (prelude[0].Opcode != 0x2b || prelude[1].Opcode != 0x03 || prelude[2].Opcode != 0x03 ||
                        prelude[3].Literal is not (>= 64 and <= 640) || prelude[4].IntegerLocal < 0 ||
                        prelude[5].Opcode != 0x2a || prelude[6].Opcode != 0xb4 ||
                        !IsIntField(pool, prelude[6].Operand) || prelude[7].Opcode != 0x64)
                    {
                        throw Invalid();
                    }

                    width = prelude[3].Literal!.Value;
                    horizonLocal = prelude[4].IntegerLocal;
                }
                else
                {
                    // aload_1, 0, iload horizon, WIDTH, HEIGHT,
                    // iload horizon, isub. No arithmetic, branch or extra
                    // call can be inserted into either supported prelude.
                    if (instructions.Count < 7)
                    {
                        throw Invalid();
                    }

                    var prelude = instructions.TakeLast(7).ToArray();
                    if (prelude[0].Opcode != 0x2b || prelude[1].Opcode != 0x03 ||
                        prelude[2].IntegerLocal != horizonLocal || prelude[3].Literal != width ||
                        prelude[4].Literal is not (>= 64 and <= 640) ||
                        prelude[5].IntegerLocal != horizonLocal || prelude[6].Opcode != 0x64)
                    {
                        throw Invalid();
                    }

                    if (projection == 0)
                    {
                        throw Invalid();
                    }

                    return (width, prelude[4].Literal!.Value, projection);
                }
            }

            instructions.Add(new Instruction(opcode, operand, literal));
            position += length;
        }

        throw Invalid();
    }

    private static bool IsIntField(Constant[] pool, int index)
    {
        return IsField(pool, index, "I");
    }

    private static bool IsField(Constant[] pool, int index, string descriptor)
    {
        var field = Get(pool, index);
        if (field.Tag != 9)
        {
            return false;
        }

        var signature = Get(pool, field.B);
        return signature.Tag == 12 && ReadText(pool, signature.B) == descriptor;
    }

    private static bool IsFillRect(Constant[] pool, int index)
    {
        var method = Get(pool, index);
        if (method.Tag != 10)
        {
            return false;
        }

        var type = Get(pool, method.A);
        var signature = Get(pool, method.B);
        return type.Tag == 7 && signature.Tag == 12 && ReadText(pool, type.A) == "javax/microedition/lcdui/Graphics" &&
               ReadText(pool, signature.A) == "fillRect" && ReadText(pool, signature.B) == "(IIII)V";
    }

    private static void SkipAttributes(ref Cursor reader)
    {
        var count = reader.U16();
        for (var index = 0; index < count; index++)
        {
            reader.Skip(2);
            reader.Skip(reader.Length());
        }
    }

    private static Constant Get(Constant[] pool, int index)
    {
        return index > 0 && index < pool.Length && pool[index] is { } value ? value : throw Invalid();
    }

    private static string ReadText(Constant[] pool, int index)
    {
        return Get(pool, index).Text ?? throw Invalid();
    }

    private static InvalidDataException Invalid()
    {
        return new InvalidDataException("P8 renderer viewport bytecode is missing, inconsistent or unsupported.");
    }

    private sealed record Constant(int Tag, string? Text, int A, int B);

    private readonly record struct Instruction(byte Opcode, int Operand, int? Literal)
    {
        public int IntegerLocal => Opcode switch
        {
            0x15 => Operand,
            >= 0x1a and <= 0x1d => Opcode - 0x1a,
            _ => -1
        };
    }

    private ref struct Cursor(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> _bytes = bytes;
        public int Remaining => _bytes.Length;

        public ReadOnlySpan<byte> Bytes(int length)
        {
            if (length < 0 || length > _bytes.Length)
            {
                throw Invalid();
            }

            var value = _bytes[..length];
            _bytes = _bytes[length..];
            return value;
        }

        public void Skip(int length)
        {
            _ = Bytes(length);
        }

        public byte U8()
        {
            return Bytes(1)[0];
        }

        public ushort U16()
        {
            return BinaryPrimitives.ReadUInt16BigEndian(Bytes(2));
        }

        public uint U32()
        {
            return BinaryPrimitives.ReadUInt32BigEndian(Bytes(4));
        }

        public int Length()
        {
            var value = U32();
            return value <= int.MaxValue ? (int)value : throw Invalid();
        }
    }
}
