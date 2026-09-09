using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class DhjTrackFileTests
{
    [Fact]
    public void StoredTransformsAndOrderedReferencesRetainTheirWidths()
    {
        var (bytes, _) = Fixture();
        var track = DhjTrackFile.Parse(bytes, TestContext.Current.CancellationToken);
        Assert.Equal(new DhjTrackFile.Pair(2, 3), track.GridSize);
        Assert.Equal(new DhjTrackFile.Pair(1, 2), track.StartCell);
        Assert.Equal(new DhjTrackFile.Vector(100_000, -200_000, 300_000), track.StartPosition);
        Assert.Equal("data/3d/sky.mbac", track.Sky.Model);
        Assert.Equal("data/3d/atlas.bmp", track.Models[0].Texture);
        Assert.Equal(65535, track.Models[0].CullingRadius);
        var cell = Assert.Single(track.Cells);
        var model = Assert.Single(cell.Models);
        Assert.Equal(32, model.Flags);
        Assert.Equal(new DhjTrackFile.Vector(-123, -7654321, 456), model.Translation);
        Assert.Equal(new DhjTrackFile.Vector(-2048, 1024, 4096), model.RotationRaw);
        Assert.Equal(new DhjTrackFile.Pair(1, 2), Assert.Single(track.Paths[0].Cells));
        Assert.Equal(0, Assert.Single(track.Navigation[0].Links));
        Assert.Equal(bytes.Length, track.ParsedEnd);
    }

    [Fact]
    public void EveryTruncationAndTrailingBytesAreRejected()
    {
        var (bytes, _) = Fixture();
        for (var end = 0; end < bytes.Length; end++)
        {
            Assert.Throws<InvalidDataException>(() => DhjTrackFile.Parse(bytes.AsSpan(0, end), TestContext.Current.CancellationToken));
        }

        Assert.Throws<InvalidDataException>(() => DhjTrackFile.Parse([.. bytes, 0], TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => DhjTrackFile.Parse(bytes, new CancellationToken(true)));
    }

    [Theory]
    [InlineData("grid")]
    [InlineData("start-cell")]
    [InlineData("name")]
    [InlineData("texture")]
    [InlineData("cell-count")]
    [InlineData("cell-position")]
    [InlineData("model")]
    [InlineData("collision")]
    [InlineData("aux-count")]
    [InlineData("path-cell")]
    [InlineData("link")]
    public void InvalidCountsNamesAndCrossReferencesFailBeforeUse(string field)
    {
        var (bytes, offsets) = Fixture();
        var offset = offsets[field];
        switch (field)
        {
            case "grid": BinaryPrimitives.WriteUInt16LittleEndian(bytes, 0); break;
            case "cell-count": BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), uint.MaxValue); break;
            case "name": bytes[offset] = (byte)'\\'; break;
            case "aux-count": bytes[offset] = 255; break;
            case "collision": bytes[offset] = 1; break; // no collision model table
            default: bytes[offset] = 255; break;
        }

        Assert.Throws<InvalidDataException>(() => DhjTrackFile.Parse(bytes, TestContext.Current.CancellationToken));
    }

    private static (byte[] Bytes, Dictionary<string, int> Offsets) Fixture()
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        var offsets = new Dictionary<string, int>();

        void Mark(string key)
        {
            offsets.Add(key, (int)stream.Position);
        }

        void U16(int n)
        {
            w.Write((ushort)n);
        }

        void Name(string s)
        {
            w.Write(Encoding.ASCII.GetBytes(s));
            w.Write((byte)0);
        }

        Mark("grid");
        U16(2);
        U16(3);
        Mark("start-cell");
        U16(1);
        U16(2);
        w.Write(100_000);
        w.Write(-200_000);
        w.Write(300_000);
        U16(0);
        U16(0);
        U16(0);
        w.Write((byte)1);
        Mark("name");
        Name("atlas");
        Name("sky");
        w.Write((byte)0);
        w.Write((byte)1);
        Name("piece");
        Mark("texture");
        w.Write((byte)0);
        U16(65535);
        w.Write((byte)0);
        w.Write((byte)0); // collision / auxiliary tables
        Mark("cell-count");
        w.Write(1u);
        Mark("cell-position");
        U16(1);
        U16(2);
        w.Write((byte)1);
        Mark("model");
        w.Write((byte)0);
        w.Write((byte)32);
        w.Write((short)-123);
        w.Write(-7654321);
        w.Write((short)456);
        w.Write((short)-2048);
        w.Write((short)1024);
        w.Write((short)4096);
        Mark("collision");
        w.Write((byte)0);
        Mark("aux-count");
        w.Write((byte)0);
        U16(1);
        w.Write(1u);
        Mark("path-cell");
        U16(1);
        U16(2);
        U16(1);
        w.Write(-1);
        w.Write(-2);
        w.Write(-3);
        U16(1);
        w.Write(10);
        w.Write(20);
        w.Write(30);
        U16(40);
        U16(50);
        w.Write((byte)1);
        Mark("link");
        U16(0);
        return (stream.ToArray(), offsets);
    }
}