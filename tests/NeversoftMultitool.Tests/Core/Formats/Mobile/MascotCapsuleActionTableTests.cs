using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class MascotCapsuleActionTableTests
{
    [Theory]
    [InlineData(1, 4096)]
    [InlineData(-1, 4096)]
    [InlineData(1, -4096)]
    public void NearVerticalAuthoredAxisRetainsItsSmallTilt(short x, short z)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("MT\u0005\0"u8);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        foreach (var count in new ushort[] { 0, 0, 0, 0, 0, 1, 0, 0 })
        {
            writer.Write(count);
        }

        writer.Write(0u);
        writer.Write((ushort)1);
        writer.Write((byte)5);
        writer.Write((ushort)1);
        writer.Write((ushort)0);
        writer.Write(x);
        writer.Write((short)0);
        writer.Write(z);
        writer.Write((ushort)0);
        writer.Write(new byte[20]);
        var table = MascotCapsuleActionTable.Parse(stream.ToArray(), TestContext.Current.CancellationToken);
        var normal = Vector3.TransformNormal(Vector3.UnitZ * 4096, table.Evaluate(0, 0)[0]);
        var expected = Vector3.Normalize(new Vector3(x, 0, z)) * 4096;
        Assert.InRange(Vector3.Distance(normal, expected), 0, 0.002f);
    }

    [Fact]
    public void SourceFrameInterpolationAndInclusiveEndpointPreserveAxisRollScaleOrder()
    {
        var data = Fixture();
        var before = data.ToArray();
        var table = MascotCapsuleActionTable.Parse(data, TestContext.Current.CancellationToken);
        Assert.Equal(20, table.Footer.Length);
        Assert.Equal(data.Length - 20, table.FooterOffset);
        Assert.Equal(new ushort[] { 0, 0, 1, 0, 0, 0, 0, 0 }, table.TransformCounts);
        Assert.Equal(123456u, table.DeclaredDataSize); // Retained metadata, not an invented byte extent.
        var matrix = Assert.Single(table.Evaluate(0, 5));
        Assert.InRange(Vector3.Distance(new Vector3(5, 0, 0), matrix.Translation), 0, 0.00001f);
        var endpoint = Assert.Single(table.Evaluate(0, 10));
        Assert.InRange(Vector3.Distance(new Vector3(10, 0, -2), Vector3.Transform(Vector3.UnitX, endpoint)), 0,
            0.00001f);
        Assert.Equal(0u, table.PatternAt(0, 4.999));
        Assert.Equal(4u, table.PatternAt(0, 5));
        Assert.Equal(8u, table.PatternAt(0, 10));
        Assert.Equal(before, data);
        Assert.Throws<ArgumentOutOfRangeException>(() => table.Evaluate(0, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => table.Evaluate(1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => table.Evaluate(0, 10.001));
    }

    [Fact]
    public void EveryTruncationAndTrailingByteCannotBorrowFromOpaqueFooter()
    {
        var data = Fixture();
        for (var length = 0; length < data.Length; length++)
        {
            Assert.Throws<InvalidDataException>(() => MascotCapsuleActionTable.Parse(data.AsSpan(0, length), TestContext.Current.CancellationToken));
        }

        Assert.Throws<InvalidDataException>(() => MascotCapsuleActionTable.Parse([.. data, 0], TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() =>
            MascotCapsuleActionTable.Parse(data, new CancellationToken(true)));
    }

    [Theory]
    [InlineData("empty-track")]
    [InlineData("first-key")]
    [InlineData("duplicate-key")]
    [InlineData("outside-key")]
    [InlineData("transform-count")]
    [InlineData("unknown-type")]
    [InlineData("too-many-actions")]
    public void MalformedTrackCountsTypesAndFrameDomainsAreRejected(string mutation)
    {
        var data = Fixture();
        switch (mutation)
        {
            case "empty-track": BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(31), 0); break;
            case "first-key": BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(33), 1); break;
            case "duplicate-key": BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(41), 0); break;
            case "outside-key": BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(41), 11); break;
            case "transform-count": data[12] = 2; break;
            case "unknown-type": data[30] = 7; break;
            case "too-many-actions": BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), 257); break;
        }

        Assert.Throws<InvalidDataException>(() => MascotCapsuleActionTable.Parse(data, TestContext.Current.CancellationToken));
    }

    private static byte[] Fixture()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("MT\u0005\0"u8);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        foreach (var count in new ushort[] { 0, 0, 1, 0, 0, 0, 0, 0 })
        {
            writer.Write(count);
        }

        writer.Write(123456u);
        writer.Write((ushort)10);
        writer.Write((byte)2);
        Track([0, 0, 0], [10, 0, 0]);
        Track([4096, 4096, 4096], [8192, 4096, 4096]);
        Track([0, 0, 4096], [0, 4096, 0]);
        Track([0], [1024]);
        writer.Write((ushort)3);
        writer.Write((ushort)0);
        writer.Write(0u);
        writer.Write((ushort)5);
        writer.Write(4u);
        writer.Write((ushort)10);
        writer.Write(8u);
        writer.Write(new byte[20]);
        return stream.ToArray();

        void Track(short[] first, short[] last)
        {
            writer.Write((ushort)2);
            writer.Write((ushort)0);
            foreach (var value in first)
            {
                writer.Write(value);
            }

            writer.Write((ushort)10);
            foreach (var value in last)
            {
                writer.Write(value);
            }
        }
    }
}