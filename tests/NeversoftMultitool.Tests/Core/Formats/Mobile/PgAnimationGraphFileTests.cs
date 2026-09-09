using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class PgAnimationGraphFileTests
{
    [Fact]
    public void PackedGraphRetainsNativeSignedFieldsWordNarrowingAndDefaultRecords()
    {
        var fixture = Fixture();
        var graph = PgAnimationGraphFile.Parse(fixture.Raw, PgAnimationTimelineTests.Body(20, 0, 2), TestContext.Current.CancellationToken);
        Assert.Equal([0], graph.ClipIds);
        Assert.Equal((65535, 4, -5), (graph.MotionKeys[1].Phase, graph.MotionKeys[1].X, graph.MotionKeys[1].Y));
        var action = graph.Actions[0];
        Assert.Equal((5, 16, -2, 2), (action.Kind, action.Flags, action.NativeShorts[1], action.NativeBytes[4]));
        Assert.Equal([-1, 0x11223344, 100, 40000], action.NativeIntegers);
        Assert.Equal([256, 256], graph.Actions[1].TargetWords);
        Assert.Equal([0, 0], graph.Actions[1].NativeBytes.Skip(5).Take(2));
        Assert.Equal((7, 1, "07"), (graph.Actions[2].Kind, graph.Actions[2].Length, graph.Actions[2].RawHex));
        Assert.Equal((2, 0, 3), (graph.Nodes[0].LinkCount, graph.Nodes[0].LinkStart, graph.Nodes[1].MirrorCode));
        Assert.Equal([0, 0], graph.Nodes[0].NativeShorts.Skip(6));
        Assert.Equal(0, graph.Areas[0].NativeIntegers[3]);
        Assert.Equal(17, graph.Routes[0].RetainedSecondWord);
        foreach (var node in graph.Nodes)
        {
            Assert.Equal(node.RawHex, Convert.ToHexStringLower(fixture.Raw.AsSpan(node.Offset, node.Length)));
        }
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("trailing")]
    [InlineData("oversized")]
    [InlineData("count")]
    [InlineData("clip-id")]
    [InlineData("clip-start")]
    [InlineData("clip-count")]
    [InlineData("motion-range")]
    [InlineData("paired-odd")]
    [InlineData("route-target")]
    [InlineData("node-action")]
    [InlineData("area-range")]
    [InlineData("direct-link")]
    [InlineData("indexed-link")]
    [InlineData("route-area")]
    public void InvalidRecordRangesFailBeforeReturningAPartialGraph(string kind)
    {
        var fixture = Fixture();
        var raw = fixture.Raw;
        var offsets = fixture.Offsets;
        switch (kind)
        {
            case "truncated": raw = raw[..^1]; break;
            case "trailing": raw = [.. raw, 0]; break;
            case "oversized": raw = new byte[PgAnimationGraphFile.MaximumBytes + 1]; break;
            case "count": Word(raw, 0, 8193); break;
            case "clip-id": raw[2] = 1; break;
            case "clip-start": raw[offsets["action"] + 3] = 255; break;
            case "clip-count": raw[offsets["action"] + 4] = 127; break;
            case "motion-range": Word(raw, offsets["action"] + 5, (2 << 11) | 2047); break;
            case "paired-odd":
                raw[offsets["action"]] |= 32;
                Word(raw, offsets["action"] + 5, 1 << 11);
                break;
            case "route-target": Word(raw, offsets["target"] + 1, 255); break;
            case "node-action": raw[offsets["nodes"] + 6] = 3; break;
            case "area-range": Word(raw, offsets["area"], 2); break;
            case "direct-link": Word(raw, offsets["nodes"] + 7, (1 << 10) | 2); break;
            case "indexed-link": raw[offsets["edges"] + 1] = 2; break;
            case "route-area": Word(raw, offsets["route"], 1); break;
        }

        Assert.Throws<InvalidDataException>(() =>
            PgAnimationGraphFile.Parse(raw, PgAnimationTimelineTests.Body(20, 0, 2), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void AggregateNativeElementBudgetRejectsCompactDefaultActionAmplification()
    {
        using var stream = new MemoryStream();

        void W(int value)
        {
            Span<byte> bytes = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)value);
            stream.Write(bytes);
        }

        W(0);
        W(6000);
        stream.Write(new byte[6000 * 6]);
        W(8192);
        stream.Write(Enumerable.Repeat((byte)7, 8192).ToArray());
        W(0);
        W(0);
        W(0);
        W(0);
        var error = Assert.Throws<InvalidDataException>(() =>
            PgAnimationGraphFile.Parse(stream.ToArray(), PgAnimationTimelineTests.Body(20, 0, 2), TestContext.Current.CancellationToken));
        Assert.Contains("aggregate element budget", error.Message);
    }

    [Fact]
    public void CancelledGraphReadFailsBeforeParsing()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => PgAnimationGraphFile.Parse(Fixture().Raw,
            PgAnimationTimelineTests.Body(20, 0, 2), cancellation.Token));
    }

    private static (byte[] Raw, Dictionary<string, int> Offsets) Fixture()
    {
        using var stream = new MemoryStream();
        var offsets = new Dictionary<string, int>();

        void B(int value)
        {
            stream.WriteByte(unchecked((byte)value));
        }

        void W(int value)
        {
            Span<byte> bytes = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(bytes, unchecked((ushort)value));
            stream.Write(bytes);
        }

        void I(int value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(bytes, value);
            stream.Write(bytes);
        }

        void Mark(string name)
        {
            offsets.Add(name, checked((int)stream.Position));
        }

        W(1);
        B(0);
        W(2);
        W(0);
        W(2);
        W(-3);
        W(65535);
        W(4);
        W(-5);
        W(3);
        Mark("action");
        B(0x15);
        W(-2);
        B(0);
        B(1);
        W(2 << 11);
        W(100);
        W(40000);
        I(-1);
        I(0x11223344);
        Mark("target");
        B(3);
        W(256);
        W(256);
        B(7);
        W(2);
        Mark("edges");
        B(0);
        B(1);
        W(2);
        Mark("nodes");
        W(2 << 10);
        W(7);
        W(-8);
        B(0);
        W((3 << 14) | (1 << 10));
        W(-9);
        W(10);
        B(0);
        W(1);
        Mark("area");
        W(0);
        B(2);
        B(12);
        W(1);
        Mark("route");
        W(0);
        W(17);
        return (stream.ToArray(), offsets);
    }

    private static void Word(byte[] raw, int offset, int value)
    {
        BinaryPrimitives.WriteUInt16BigEndian(raw.AsSpan(offset, 2), (ushort)value);
    }
}