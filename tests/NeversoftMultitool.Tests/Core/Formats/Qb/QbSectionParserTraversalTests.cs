using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class QbSectionParserTraversalTests
{
    private static readonly byte[] SectionedQbSignature =
    [
        0x1C, 0x08, 0x02, 0x04, 0x10, 0x04, 0x08, 0x0C, 0x0C, 0x08,
        0x02, 0x04, 0x14, 0x02, 0x04, 0x0C, 0x10, 0x10, 0x0C, 0x00
    ];

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 3)]
    [InlineData(true, 3)]
    public void StructNextPointer_SelfAndMultipleItemCycles_AreRejected(bool bigEndian, int itemCount)
    {
        var data = CreateQb(56 + itemCount * 16, false, bigEndian);
        WriteStructHeader(data, 48, 56, bigEndian);
        for (var i = 0; i < itemCount; i++)
        {
            var offset = 56 + i * 16;
            var cycleTarget = itemCount == 1 ? 56 : 72;
            var next = i + 1 < itemCount ? offset + 16 : cycleTarget;
            WriteIntegerItem(data, offset, i + 1, next, bigEndian);
        }

        var exception = Assert.Throws<InvalidDataException>(() => QbSectionParser.ParseToTokens(data));

        Assert.Contains("struct item cycle", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StructNextPointer_AcyclicNonmonotonicLinks_StillParse(bool bigEndian)
    {
        var data = CreateQb(104, false, bigEndian);
        WriteStructHeader(data, 48, 56, bigEndian);
        WriteIntegerItem(data, 56, 1, 88, bigEndian);
        WriteIntegerItem(data, 88, 3, 72, bigEndian);
        WriteIntegerItem(data, 72, 2, 0, bigEndian);

        var tokens = QbSectionParser.ParseToTokens(data);

        Assert.Equal([1, 3, 2], IntegerValues(tokens));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ArrayPointers_SelfAndCrossArrayCycles_AreRejected(bool bigEndian, bool crossArray)
    {
        var data = CreateQb(crossArray ? 88 : 68, true, bigEndian);
        WriteArrayOfContainers(data, 48, false, crossArray ? 68 : 48, bigEndian);
        if (crossArray)
        {
            WriteArrayOfContainers(data, 68, false, 48, bigEndian);
        }

        var exception = Assert.Throws<InvalidDataException>(() => QbSectionParser.ParseToTokens(data));

        Assert.Contains("value cycle", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StructArrayPointers_MixedRecursiveCycle_IsRejected(bool bigEndian)
    {
        var data = CreateQb(92, false, bigEndian);
        WriteStructHeader(data, 48, 56, bigEndian);
        WriteU32(data, 56, bigEndian ? 0x008C0000u : 0x00001900u, bigEndian); // StructItemArray
        WriteU32(data, 60, 0x22222222, bigEndian);
        WriteU32(data, 64, 72, bigEndian);
        WriteArrayOfContainers(data, 72, true, 48, bigEndian);

        var exception = Assert.Throws<InvalidDataException>(() => QbSectionParser.ParseToTokens(data));

        Assert.Contains("value cycle", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedAcyclicStruct_CanBeReferencedMoreThanOnce(bool bigEndian)
    {
        var data = CreateQb(92, true, bigEndian);
        WriteArrayOfContainers(data, 48, true, 68, bigEndian);
        WriteStructHeader(data, 68, 76, bigEndian);
        WriteIntegerItem(data, 76, 7, 0, bigEndian);

        var tokens = QbSectionParser.ParseToTokens(data);

        Assert.Equal([7, 7], IntegerValues(tokens));
        Assert.Equal(2, tokens.Count(static token => token.Type == QbTokenType.StartStruct));
        Assert.Equal(data.Length, tokens[^1].Offset);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedAcyclicArray_CanBeReferencedMoreThanOnce(bool bigEndian)
    {
        var data = CreateQb(80, true, bigEndian);
        WriteArrayOfContainers(data, 48, false, 68, bigEndian);
        WriteU32(data, 68, 0x00010100, bigEndian); // ArrayInteger
        WriteU32(data, 72, 1, bigEndian);
        WriteU32(data, 76, 7, bigEndian);

        var tokens = QbSectionParser.ParseToTokens(data);

        Assert.Equal([7, 7], IntegerValues(tokens));
        Assert.Equal(3, tokens.Count(static token => token.Type == QbTokenType.StartArray));
        Assert.Equal(data.Length, tokens[^1].Offset);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void MaximumAcyclicNesting_StillParses(bool bigEndian, bool arrays)
    {
        var data = CreateNestedValues(128, arrays, bigEndian);

        var tokens = QbSectionParser.ParseToTokens(data);

        Assert.Equal([7], IntegerValues(tokens));
        Assert.Equal(128, tokens.Count(token => token.Type ==
                                                (arrays ? QbTokenType.StartArray : QbTokenType.StartStruct)));
        Assert.Equal(data.Length, tokens[^1].Offset);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ExcessiveAcyclicNesting_IsRejected(bool bigEndian, bool arrays)
    {
        var data = CreateNestedValues(129, arrays, bigEndian);

        var exception = Assert.Throws<InvalidDataException>(() => QbSectionParser.ParseToTokens(data));

        Assert.Contains("maximum depth 128", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InlineStruct_RelativeNextPointerCycle_IsRejected(bool bigEndian)
    {
        // EmitInlineStruct receives the position of the u16 size after token0x4A.
        // Its stored pointers are relative to the serialized struct at byte4.
        var body = new byte[28];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), 24);
        WriteStructHeader(body, 4, 8, bigEndian);
        WriteIntegerItem(body, 12, 7, 8, bigEndian);

        var exception = Assert.Throws<InvalidDataException>(() =>
            QbSectionParser.EmitInlineStruct(body, 1, bigEndian, bigEndian, []));

        Assert.Contains("struct item cycle", exception.Message);
    }

    private static byte[] CreateNestedValues(int depth, bool arrays, bool bigEndian)
    {
        var stride = arrays ? 12 : 24;
        var data = CreateQb(48 + depth * stride, arrays, bigEndian);
        for (var i = 0; i < depth; i++)
        {
            var position = 48 + i * stride;
            var leaf = i == depth - 1;
            if (arrays)
            {
                var itemKind = (leaf, bigEndian) switch
                {
                    (true, _) => 0x00010100u,
                    (false, true) => 0x00010C00u,
                    (false, false) => 0x000C0100u
                };
                WriteU32(data, position, itemKind, bigEndian);
                WriteU32(data, position + 4, 1, bigEndian);
                WriteU32(data, position + 8, leaf ? 7u : (uint)(position + 12), bigEndian);
            }
            else
            {
                WriteStructHeader(data, position, position + 8, bigEndian);
                if (leaf)
                {
                    WriteIntegerItem(data, position + 8, 7, 0, bigEndian);
                }
                else
                {
                    WriteU32(data, position + 8, bigEndian ? 0x008A0000u : 0x00001500u, bigEndian);
                    WriteU32(data, position + 12, 0x22222222, bigEndian);
                    WriteU32(data, position + 16, (uint)(position + 24), bigEndian);
                }
            }
        }

        return data;
    }

    private static byte[] CreateQb(int length, bool isArray, bool bigEndian)
    {
        var data = new byte[length];
        WriteU32(data, 4, (uint)length, bigEndian);
        SectionedQbSignature.CopyTo(data, 8);
        var section = (isArray, bigEndian) switch
        {
            (true, true) => 0x00200C00u,
            (true, false) => 0x000C0400u,
            (false, true) => 0x00200A00u,
            (false, false) => 0x000A0400u
        };
        WriteU32(data, 28, section, bigEndian);
        WriteU32(data, 32, 0x11111111, bigEndian);
        WriteU32(data, 40, 48, bigEndian);
        return data;
    }

    private static void WriteArrayOfContainers(
        byte[] data, int offset, bool isStruct, int target, bool bigEndian)
    {
        var kind = (isStruct, bigEndian) switch
        {
            (true, true) => 0x00010A00u,
            (true, false) => 0x000A0100u,
            (false, true) => 0x00010C00u,
            (false, false) => 0x000C0100u
        };
        WriteU32(data, offset, kind, bigEndian);
        WriteU32(data, offset + 4, 2, bigEndian);
        WriteU32(data, offset + 8, (uint)(offset + 12), bigEndian);
        WriteU32(data, offset + 12, (uint)target, bigEndian);
        WriteU32(data, offset + 16, (uint)target, bigEndian);
    }

    private static void WriteStructHeader(byte[] data, int offset, int firstItem, bool bigEndian)
    {
        WriteU32(data, offset, bigEndian ? 0x00000100u : 0x00010000u, bigEndian);
        WriteU32(data, offset + 4, (uint)firstItem, bigEndian);
    }

    private static void WriteIntegerItem(byte[] data, int offset, int value, int next, bool bigEndian)
    {
        WriteU32(data, offset, bigEndian ? 0x00810000u : 0x00000300u, bigEndian);
        WriteU32(data, offset + 4, 0x22222222, bigEndian);
        WriteU32(data, offset + 8, (uint)value, bigEndian);
        WriteU32(data, offset + 12, (uint)next, bigEndian);
    }

    private static int[] IntegerValues(IEnumerable<QbToken> tokens)
    {
        return tokens.Where(static token => token.Type == QbTokenType.Integer)
            .Select(static token => token.IntValue).ToArray();
    }

    private static void WriteU32(byte[] data, int offset, uint value, bool bigEndian)
    {
        if (bigEndian)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
        }
    }
}