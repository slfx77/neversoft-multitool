using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThawGraphNativeObjectTests
{
    [Fact]
    public void FontLookupAllocations_AccumulateBeforeAllocatingZeroFilledTables()
    {
        var bytes = ThawGraphFixture.Graph(2, 2, stream =>
        {
            for (var index = 0; index < 2; index++)
            {
                ThawGraphFixture.Node(stream, 9);
                Short(stream, 3);
                Short(stream, -32768);
            }
        });
        Assert.Contains("integer-element budget", Assert.Throws<InvalidDataException>(() =>
            ThawGraphFile.Parse(bytes, 1, 1, 5)).Message);
        var parsed = ThawGraphFile.Parse(bytes, 1, 1, 6);
        Assert.True(parsed.Complete);
        Assert.All(parsed.Nodes, node => Assert.Equal(new[] { -32768, 0, 0 }, node.IntegerValues));
    }

    [Fact]
    public void EveryIntegerArrayKind_ConsumesTheSameAggregateBudget()
    {
        var bytes = ThawGraphFixture.Graph(4, 4, stream =>
        {
            ThawGraphFixture.Node(stream, 9);
            Short(stream, 3);
            Short(stream, 1);
            ThawGraphFixture.Node(stream, 21);
            Short(stream, 2);
            Short(stream, 1);
            Short(stream, 2);
            ThawGraphFixture.Node(stream, 11);
            Short(stream, 1);
            for (short index = 0; index < 8; index++)
            {
                Short(stream, index);
            }

            ThawGraphFixture.Node(stream, 22);
            Short(stream, 1);
            ThawGraphFixture.I32(stream, int.MinValue);
        });
        Assert.Contains("integer-element budget", Assert.Throws<InvalidDataException>(() =>
            ThawGraphFile.Parse(bytes, 1, 1, 13)).Message);
        Assert.True(ThawGraphFile.Parse(bytes, 1, 1, 14).Complete);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(ThawGraphFile.MaximumIntegerElements + 1)]
    public void IntegerBudgetOverride_CannotDisableOrRaiseProductionLimit(int limit)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ThawGraphFile.Parse(Fixture(9), 1, 1, limit));
    }

    [Theory]
    [InlineData(1, 11)]
    [InlineData(4, 10)]
    [InlineData(5, 9)]
    [InlineData(6, 16)]
    [InlineData(8, 2)]
    [InlineData(9, 0)]
    [InlineData(10, 2)]
    [InlineData(11, 0)]
    [InlineData(14, 13)]
    [InlineData(15, 19)]
    [InlineData(16, 10)]
    [InlineData(18, 16)]
    [InlineData(19, 4)]
    [InlineData(20, 5)]
    [InlineData(21, 0)]
    public void NativeConstructors_CloseExactBoundariesAndPreserveOrderedFields(int type, int fieldCount)
    {
        var bytes = Fixture((short)type);
        var graph = ThawGraphFile.Parse(bytes);
        Assert.True(graph.Complete);
        Assert.Equal(bytes.Length, graph.ParsedEndOffset);
        var node = Assert.Single(graph.Nodes);
        Assert.Equal(fieldCount, node.NativeFields.Count);
        Assert.Equal(node.NativeFields.OrderBy(field => field.Offset), node.NativeFields);
        Assert.All(node.NativeFields.Where(field => field.Storage == "signed byte"),
            field => Assert.Equal(-128, field.Value));
        Assert.All(node.NativeFields.Where(field => field.Storage == "raw boolean byte"),
            field => Assert.Equal(255, field.Value));
        Assert.All(node.NativeFields.Where(field => field.Storage == "object reference"),
            field => Assert.Null(field.NodeIndex));
        if (type == 9)
        {
            Assert.Equal(new[] { -32768, 0, 0 }, node.IntegerValues);
        }

        if (type == 11)
        {
            Assert.Equal(new[] { -32768, -1, 0, 1, 2, 3, 4, 32767 }, node.IntegerValues);
        }

        if (type == 21)
        {
            Assert.Equal(new[] { -32768, 32767 }, node.IntegerValues);
        }

        for (var length = 0; length < bytes.Length; length++)
        {
            Assert.Throws<InvalidDataException>(() => ThawGraphFile.Parse(bytes[..length]));
        }
    }

    [Fact]
    public void ContainerChildren_RetainAllocationOrderRepeatedBindingsAndSourceOffsets()
    {
        var bytes = ThawGraphFixture.Graph(1, 2, stream =>
        {
            ThawGraphFixture.Node(stream, 4);
            Base(stream);
            Short(stream, -2);
            Short(stream, 3);
            stream.Write([255, 128]);
            Short(stream, 3);
            ThawGraphFixture.Node(stream, 5);
            Base(stream);
            stream.WriteByte(255);
            Short(stream, 9);
            Short(stream, 8);
            Short(stream, 7);
            Short(stream, 3); // Existing node 1 (tag = index + 2).
            Short(stream, 1); // Null child.
        });
        var graph = ThawGraphFile.Parse(bytes);
        Assert.True(graph.Complete);
        var children = graph.Nodes[0].NativeFields.Where(field => field.Name.StartsWith("h.children[", StringComparison.Ordinal)).ToArray();
        Assert.Equal([1, 1, null], children.Select(field => field.NodeIndex));
        Assert.Equal(["new", "new", "local", "null"], graph.References.Select(reference => reference.Scope));
        Assert.Equal(children.Select(field => field.Offset),
            graph.References.Skip(1).Select(reference => reference.Offset));
        Assert.Equal([9, 8, 7], graph.Nodes[1].NativeFields.TakeLast(3).Select(field => field.Value));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(9)]
    [InlineData(11)]
    [InlineData(19)]
    [InlineData(21)]
    public void NegativeNativeCounts_AreRejectedBeforeAllocation(int type)
    {
        var bytes = ThawGraphFixture.Graph(1, 1, stream =>
        {
            ThawGraphFixture.Node(stream, (short)type);
            if (type == 4)
            {
                Base(stream);
                Short(stream, 0);
                Short(stream, 0);
                stream.Write([0, 0]);
            }

            if (type == 19)
            {
                ThawGraphFixture.I32(stream, 0);
                stream.WriteByte(0);
                ThawGraphFixture.I32(stream, 0);
            }

            Short(stream, -1);
        });
        Assert.Throws<InvalidDataException>(() => ThawGraphFile.Parse(bytes));
    }

    private static byte[] Fixture(short type)
    {
        return ThawGraphFixture.Graph(1, 1, stream =>
        {
            ThawGraphFixture.Node(stream, type);
            switch (type)
            {
                case 1: Image(); break;
                case 4: Container(); break;
                case 5:
                    Base(stream);
                    Boolean();
                    Short(stream, -1);
                    Short(stream, 2);
                    Short(stream, 3);
                    break;
                case 6:
                    Container();
                    Reference();
                    Boolean();
                    Boolean();
                    Boolean();
                    Signed();
                    Signed();
                    break;
                case 8:
                case 10:
                    Reference();
                    Reference();
                    break;
                case 9:
                    Short(stream, 3);
                    Short(stream, -32768);
                    break;
                case 11:
                    Short(stream, 1);
                    foreach (var value in new short[] { -32768, -1, 0, 1, 2, 3, 4, 32767 })
                    {
                        Short(stream, value);
                    }

                    break;
                case 14:
                    Image();
                    Reference();
                    ThawGraphFixture.I32(stream, int.MinValue);
                    break;
                case 15:
                    Overlay();
                    ThawGraphFixture.I32(stream, int.MinValue);
                    Boolean();
                    Boolean();
                    break;
                case 16:
                    Base(stream);
                    Reference();
                    Reference();
                    Signed();
                    Short(stream, -7);
                    Boolean();
                    break;
                case 18: Overlay(); break;
                case 19:
                    ThawGraphFixture.I32(stream, int.MinValue);
                    Boolean();
                    ThawGraphFixture.I32(stream, int.MaxValue);
                    Short(stream, 0);
                    break;
                case 20:
                    Reference();
                    ThawGraphFixture.I32(stream, int.MinValue);
                    Boolean();
                    Signed();
                    Reference();
                    break;
                case 21:
                    Short(stream, 2);
                    Short(stream, -32768);
                    Short(stream, 32767);
                    break;
            }

            void Boolean() => stream.WriteByte(255);
            void Signed() => stream.WriteByte(128);
            void Reference() => Short(stream, 1);

            void Container()
            {
                Base(stream);
                Short(stream, -2);
                Short(stream, 3);
                Boolean();
                Signed();
                Short(stream, 0);
            }

            void Image()
            {
                Base(stream);
                Reference();
                Boolean();
                Boolean();
                Boolean();
                Boolean();
                Short(stream, -7);
            }

            void Overlay()
            {
                Container();
                Reference();
                Reference();
                Reference();
                Boolean();
                Boolean();
                ThawGraphFixture.I32(stream, 0);
            }
        });
    }

    private static void Base(MemoryStream stream)
    {
        foreach (var value in new short[] { -32768, -1, 1, 32767 })
        {
            Short(stream, value);
        }

        stream.WriteByte(254);
    }

    private static void Short(MemoryStream stream, short value)
    {
        ThawGraphFixture.Compact(stream, value);
    }
}