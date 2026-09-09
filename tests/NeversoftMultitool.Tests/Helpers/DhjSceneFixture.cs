using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Helpers;

internal static class DhjSceneFixture
{
    internal static readonly string[] ProfileMembers =
        ["bi.class", "bu.class", "ct.class", "am.class", "f.class", "bk.class", "af.class", "da.class"];

    internal static byte[] TrackBytes()
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        U16(4);
        U16(4);
        U16(1);
        U16(1); // Grid and start cell.
        w.Write(10);
        w.Write(20);
        w.Write(30);
        U16(0);
        U16(0);
        U16(0);
        w.Write((byte)1);
        Name("atlas");
        Name("sky");
        w.Write((byte)0);
        w.Write((byte)1);
        Name("piece");
        w.Write((byte)0);
        U16(123);
        w.Write((byte)0);
        w.Write((byte)0);
        w.Write(2u);
        Cell(1, 1, 3, 5, 7, 0);
        Cell(2, 3, 0, 0, 0, 1024);
        U16(0);
        U16(0);
        return stream.ToArray();

        void U16(int value)
        {
            w.Write((ushort)value);
        }

        void Name(string value)
        {
            w.Write(Encoding.ASCII.GetBytes(value));
            w.Write((byte)0);
        }

        void Cell(int x, int z, short tx, int ty, short tz, int rz)
        {
            U16(x);
            U16(z);
            w.Write((byte)1);
            w.Write((byte)0);
            w.Write((byte)32);
            w.Write(tx);
            w.Write(ty);
            w.Write(tz);
            U16(0);
            U16(0);
            U16(rz);
            w.Write((byte)0);
            w.Write((byte)0);
        }
    }

    internal static Dictionary<string, byte[]> Resources()
    {
        var action = MascotPoseFixture.Build();
        BinaryPrimitives.WriteInt16LittleEndian(action.AsSpan(36),
            4); // Nonzero child translation at source frame zero.
        return new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["data/3d/sample.track"] = TrackBytes(),
            ["data/3d/piece.mbac"] = MascotModelFixture.Build(),
            ["data/3d/piece.mtra"] = action,
            ["data/3d/sky.mbac"] = MascotModelFixture.Build(),
            ["data/3d/sky.mtra"] = [0], // f.class must never probe this action.
            ["data/3d/atlas.bmp"] = MascotModelFixture.Bmp()
        };
    }

    internal static DhjTrackFile Track()
    {
        return DhjTrackFile.Parse(TrackBytes());
    }

    internal static byte[] HiddenModel()
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write("MB\u0005\0"u8);
        w.Write(new byte[] { 2, 0, 3, 1 });
        foreach (var value in new ushort[] { 1024, 1, 0, 1, 0, 0, 1, 7, 0 })
        {
            w.Write(value);
        }

        for (var pattern = 0; pattern < 7; pattern++)
        {
            foreach (var value in new ushort[] { 0, 0, (ushort)(pattern == 1 ? 1 : 0), 0 })
            {
                w.Write(value);
            }
        }
        // Sixteen full 64-vertex, signed-byte chunks. All polygons belong to
        // an unselected pattern, but every stored vertex still needs a budget.
        for (var chunk = 0; chunk < 16; chunk++)
        {
            w.Write((byte)63);
            w.Write(new byte[64 * 3]);
        }

        w.Write(new byte[] { 8, 8, 8, 0, 0, 0, 1, 2 });
        w.Write(new byte[6]);
        w.Write((ushort)1024);
        w.Write((short)-1);
        foreach (var value in new short[] { 4096, 0, 0, 0, 0, 4096, 0, 0, 0, 0, 4096, 0 })
        {
            w.Write(value);
        }

        w.Write(new byte[20]);
        return stream.ToArray();
    }

    internal static DhjTrackFile RepeatedPlacements(int perCell)
    {
        var t = Track();
        return new DhjTrackFile
        {
            GridSize = t.GridSize,
            StartCell = t.StartCell,
            StartPosition = t.StartPosition,
            StartRotationRaw = t.StartRotationRaw,
            Textures = t.Textures,
            Sky = t.Sky,
            Models = t.Models,
            CollisionModels = t.CollisionModels,
            AuxiliaryModels = t.AuxiliaryModels,
            Paths = t.Paths,
            Navigation = t.Navigation,
            ParsedEnd = t.ParsedEnd,
            Cells = Enumerable.Range(0, 16).Select(i => new DhjTrackFile.Cell(i, new DhjTrackFile.Pair(i % 4, i / 4),
                Enumerable.Repeat(t.Cells[0].Models[0], perCell).ToArray(), [], [])).ToArray()
        };
    }
}