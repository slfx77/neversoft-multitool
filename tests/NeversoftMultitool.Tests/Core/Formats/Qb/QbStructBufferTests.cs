using System.Text;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public class QbStructBufferTests
{
    // ESymbolType values (THUG Gel/Scripting/symboltype.h)
    private const byte IntegerType = 1, FloatType = 2, StringType = 3, StructType = 10, ArrayType = 12, NameType = 13;
    private const byte UInt8Type = 16, ZeroIntegerType = 18, NoneType = 0;

    private static byte[] Buffer(params object[] parts)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        foreach (var part in parts)
        {
            switch (part)
            {
                case byte b: w.Write(b); break;
                case uint u: w.Write(u); break;
                case int i: w.Write(i); break;
                case ushort s: w.Write(s); break;
                case float f: w.Write(f); break;
                case string str:
                    w.Write(Encoding.Latin1.GetBytes(str));
                    w.Write((byte)0);
                    break;
                default: throw new InvalidOperationException();
            }
        }

        return ms.ToArray();
    }

    [Fact]
    public void Parse_MixedComponents_RoundTrips()
    {
        // { version = 3 (u8), duration = 1.5f, label = "hi", model = NAME 0xCAFEBABE, zero = 0 }
        var data = Buffer(
            UInt8Type, 0x11111111u, (byte)3,
            FloatType, 0x22222222u, 1.5f,
            StringType, 0x33333333u, "hi",
            NameType, 0x44444444u, 0xCAFEBABEu,
            ZeroIntegerType, 0x55555555u,
            NoneType);

        var comps = QbStructBuffer.Parse(data);

        Assert.Equal(5, comps.Count);
        Assert.Equal(3, comps[0].Value);
        Assert.Equal(1.5f, comps[1].Value);
        Assert.Equal("hi", comps[2].Value);
        Assert.Equal(0xCAFEBABEu, comps[3].Value);
        Assert.True(comps[3].IsNameValue);
        Assert.Equal(0, comps[4].Value);
    }

    [Fact]
    public void Parse_ArrayOfStructs_MatchesCifstructShape()
    {
        // Objects = array[2] of struct { ObjectName = NAME, count = int }
        var data = Buffer(
            ArrayType, 0xAAAAAAAAu, StructType, (ushort)2,
            NameType, 0x01010101u, 0xDEAD0001u, IntegerType, 0x02020202u, 7, NoneType,
            NameType, 0x01010101u, 0xDEAD0002u, IntegerType, 0x02020202u, 9, NoneType,
            NoneType);

        var comps = QbStructBuffer.Parse(data);

        var array = Assert.IsType<QbStructBuffer.Array>(comps[0].Value);
        Assert.Equal(2, array.Elements.Count);
        var first = Assert.IsType<List<QbStructBuffer.Component>>(array.Elements[0]);
        Assert.Equal(0xDEAD0001u, first[0].Value);
        Assert.Equal(7, first[1].Value);
    }

    [Fact]
    public void Parse_NoneArrayWithNonzeroCount_Throws()
    {
        var data = Buffer(ArrayType, 0x11111111u, NoneType, (ushort)1, NoneType);

        Assert.Throws<InvalidDataException>(() => QbStructBuffer.Parse(data));
    }

    [Fact]
    public void Parse_NoneArrayWithZeroCount_ReturnsEmptyArray()
    {
        var data = Buffer(ArrayType, 0x11111111u, NoneType, (ushort)0, NoneType);

        var component = Assert.Single(QbStructBuffer.Parse(data));
        var array = Assert.IsType<QbStructBuffer.Array>(component.Value);
        Assert.Equal(NoneType, array.ElementType);
        Assert.Empty(array.Elements);
    }

    [Fact]
    public void Parse_TrailingBytes_Throws()
    {
        var data = Buffer(ZeroIntegerType, 0x11111111u, NoneType, (byte)0xFF);
        Assert.Throws<InvalidDataException>(() => QbStructBuffer.Parse(data));
    }

    [Fact]
    public void Parse_CompressedName_ThrowsWithClearMessage()
    {
        // Bit 7 on the type byte = 8-bit compression-table name (tables are game data)
        var data = new byte[] { 0x80 | NameType, 0x00, NoneType };
        var ex = Assert.Throws<InvalidDataException>(() => QbStructBuffer.Parse(data));
        Assert.Contains("compression-table", ex.Message);
    }

    [Fact]
    public void Parse_SixtyFourNestedStructures_Succeeds()
    {
        var components = QbStructBuffer.Parse(BuildNestedStructures(64));

        Assert.Single(components);
    }

    [Fact]
    public void Parse_SixtyFiveNestedStructures_ThrowsBeforeUnboundedRecursion()
    {
        var exception = Assert.Throws<InvalidDataException>(() => QbStructBuffer.Parse(BuildNestedStructures(65)));

        Assert.Equal("serialized struct nesting exceeds the limit of 64", exception.Message);
    }

    private static byte[] BuildNestedStructures(int depth)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        for (var i = 0; i < depth; i++)
        {
            writer.Write(StructType);
            writer.Write((uint)i);
        }

        for (var i = 0; i <= depth; i++)
        {
            writer.Write(NoneType);
        }

        return stream.ToArray();
    }
}