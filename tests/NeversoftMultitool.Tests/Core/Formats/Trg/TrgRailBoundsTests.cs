using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Tests.Core.Formats.Trg;

public sealed class TrgRailBoundsTests(TestPaths paths)
{
    private static readonly int[] ExpectedLinks = [77];

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ShortRailDefEndsAtItsOwnBoundary(bool bigEndian, bool sentinel)
    {
        var data = Rail(10, sentinel ? [255, 255] : [], bigEndian);
        foreach (var guard in new[] { [], Enumerable.Repeat((byte)0xA5, 32).ToArray() })
        {
            using var stream = new MemoryStream([.. data, .. guard]);
            using var reader = new EndianBinaryReader(stream, bigEndian);
            var node = TrgNode.Parse(reader, 0, 0, data.Length, false);
            Assert.Null(node.RawHex);
            Assert.Equal(data.Length, stream.Position);
            Assert.Equal(ExpectedLinks, node.Links);
            Assert.Equal(-123, node.Position!.RawX);
            Assert.Equal(456, node.Position.RawY);
            Assert.Equal(-789, node.Position.RawZ);
            Assert.Equal(3072, node.TerrainType);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void RailPointRequiresItsFullTrailerEvenWithFollowingBytes(int tailBytes)
    {
        var data = Rail(11, Enumerable.Repeat((byte)255, tailBytes).ToArray());
        var node = ParseWithGuard(data);
        Assert.Equal(Convert.ToHexString(data), node.RawHex);
        Assert.Equal(3072, node.TerrainType); // Preserve the complete common record.
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void PartialOrInvalidShortRailDefTrailerRemainsRaw(int tailBytes)
    {
        var data = Rail(10, new byte[tailBytes]); // A two-byte zero is not the FFFF short form.
        Assert.Equal(Convert.ToHexString(data), ParseWithGuard(data).RawHex);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(19)]
    [InlineData(20)]
    [InlineData(21)]
    public void TruncatedLinkAlignmentPositionOrTerrainCannotReadTheNextNode(int length)
    {
        var data = Rail(10, [255, 255])[..length];
        foreach (var v21 in new[] { false, true })
        {
            var node = ParseWithGuard(data, v21);
            Assert.Equal(Convert.ToHexString(data), node.RawHex);
            Assert.Null(node.Position);
            Assert.Null(node.TerrainType);
        }
    }

    [Fact]
    public void ExaggeratedLinkCountCannotAllocateOrConsumeBeyondItsNode()
    {
        var data = Rail(10, [255, 255]);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), ushort.MaxValue);
        var node = ParseWithGuard(data);
        Assert.Equal(Convert.ToHexString(data), node.RawHex);
        Assert.Null(node.Links);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    public void ExistingFullTrailersAndV21CommonRecordsRemainReadable(int kind)
    {
        var data = Rail(kind, [0, 8, 0, 8, 1, 0, 255, 255]);
        foreach (var v21 in new[] { false, true })
        {
            var node = ParseWithGuard(data, v21);
            Assert.Null(node.RawHex);
            Assert.Equal(3072, node.TerrainType);
        }
    }

    [CorpusTheory]
    [InlineData("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", 2301, 0)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", 9055, 6677)]
    public void Ps1FinalCorporaMatchIndependentNodeExtentsAndCommonFields(string build, int expectedRails,
        int expectedShort)
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "Sample builds unavailable.");
        // The THPS2 build also carries BMX/BMXCD/bkfact_t.trg (95 rails).
        // This reference is explicitly the main game's original CD root.
        var directory = Path.Combine(paths.SampleBuildsDir!, build, "CD");
        var files = Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*.trg", SearchOption.TopDirectoryOnly)
            : [];
        Assert.SkipWhen(files.Length == 0, $"{build} TRGs unavailable.");
        var rails = 0;
        var shortRecords = 0;
        foreach (var path in files)
        {
            var data = File.ReadAllBytes(path);
            var file = TrgFile.Parse(path);
            foreach (var node in file.Nodes.Where(node => node.TypeId is 10 or 11))
            {
                rails++;
                var start = checked((int)node.Offset);
                var end = node.Index + 1 < file.Nodes.Count
                    ? checked((int)file.Nodes[node.Index + 1].Offset)
                    : data.Length;
                var count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start + 2));
                var position = (start + 4 + count * 2 + 3) & ~3;
                var tail = end - position - 14;
                if (node.TypeId == 10 && tail == 0)
                {
                    shortRecords++;
                }

                Assert.True(tail is 0 or 8, $"{path}:{node.Index} tail {tail}");
                Assert.Null(node.RawHex);
                Assert.Equal(count, node.Links!.Count);
                for (var i = 0; i < count; i++)
                {
                    Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start + 4 + i * 2)),
                        node.Links[i]);
                }

                Assert.Equal(BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(position)), node.Position!.RawX);
                Assert.Equal(BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(position + 4)), node.Position.RawY);
                Assert.Equal(BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(position + 8)), node.Position.RawZ);
                Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position + 12)), node.TerrainType);
            }
        }

        Assert.Equal(expectedRails, rails);
        Assert.Equal(expectedShort, shortRecords);
    }

    private static TrgNode ParseWithGuard(byte[] data, bool v21 = false)
    {
        using var stream = new MemoryStream([.. data, .. Enumerable.Repeat((byte)0xA5, 32)]);
        using var reader = new EndianBinaryReader(stream, false);
        var node = TrgNode.Parse(reader, 0, 0, data.Length, v21);
        Assert.InRange(stream.Position, 0, data.Length);
        return node;
    }

    private static byte[] Rail(int kind, byte[] tail, bool bigEndian = false)
    {
        var data = new byte[22 + tail.Length];
        U16(0, (ushort)kind);
        U16(2, 1);
        U16(4, 77); // +6 alignment padding.
        I32(8, -123);
        I32(12, 456);
        I32(16, -789);
        U16(20, 3072);
        tail.CopyTo(data, 22);
        return data;

        void U16(int at, ushort value)
        {
            if (bigEndian)
            {
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at), value);
            }
            else
            {
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at), value);
            }
        }

        void I32(int at, int value)
        {
            if (bigEndian)
            {
                BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(at), value);
            }
            else
            {
                BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), value);
            }
        }
    }
}