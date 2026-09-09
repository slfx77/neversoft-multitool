using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Observed Downhill Jam J2ME track records, preserving authored order and raw rotations.</summary>
public sealed class DhjTrackFile
{
    public const int MaximumBytes = 4 * 1024 * 1024;

    public required Pair GridSize { get; init; }
    public required Pair StartCell { get; init; }
    public required Vector StartPosition { get; init; }
    public required Vector StartRotationRaw { get; init; }
    public required string[] Textures { get; init; }
    public required Binding Sky { get; init; }
    public required Binding[] Models { get; init; }
    public required CollisionModel[] CollisionModels { get; init; }
    public required AuxiliaryModel[] AuxiliaryModels { get; init; }
    public required Cell[] Cells { get; init; }
    public required PathRecord[] Paths { get; init; }
    public required NavigationNode[] Navigation { get; init; }
    public required int ParsedEnd { get; init; }

    public static DhjTrackFile Parse(ReadOnlySpan<byte> data, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (data.Length > MaximumBytes)
        {
            throw Invalid("Track exceeds four MiB");
        }

        var r = new Reader(data, token);
        var grid = r.ReadPair();
        if (grid.X is < 1 or > 2048 || grid.Y is < 1 or > 2048 || (long)grid.X * grid.Y > 1_000_000)
        {
            throw Invalid("Invalid grid dimensions");
        }

        var startCell = r.ReadPair();
        if (startCell.X >= grid.X || startCell.Y >= grid.Y)
        {
            throw Invalid("Starting cell is outside the grid");
        }

        var start = r.Vector32();
        var rotation = r.Vector16();
        var textures = new string[r.Count8(2)];
        for (var i = 0; i < textures.Length; i++)
        {
            textures[i] = r.Name() + ".bmp";
        }

        var sky = r.ReadBinding(textures, false);
        var models = new Binding[r.Count8(5)];
        for (var i = 0; i < models.Length; i++)
        {
            models[i] = r.ReadBinding(textures, true);
        }

        var collision = new CollisionModel[r.Count8(7)];
        for (var i = 0; i < collision.Length; i++)
        {
            var offset = r.Position;
            var flag = r.U8();
            var vertexCount = r.U16();
            var triangleCount = r.U16();
            var extraCount = r.U16();
            var vertices = r.Vectors16(vertexCount);
            var triangles = r.Triangles(triangleCount, vertexCount);
            r.Records(extraCount, 12);
            var extras = new short[extraCount][];
            for (var j = 0; j < extras.Length; j++)
            {
                extras[j] = new short[6];
                for (var k = 0; k < 6; k++)
                {
                    extras[j][k] = r.I16();
                }
            }

            collision[i] = new CollisionModel(offset, flag, vertices, triangles, extras);
        }

        var auxiliary = new AuxiliaryModel[r.Count8(4)];
        for (var i = 0; i < auxiliary.Length; i++)
        {
            var offset = r.Position;
            var vertexCount = r.U16();
            var triangleCount = r.U16();
            auxiliary[i] = new AuxiliaryModel(offset, r.Vectors16(vertexCount), r.Triangles(triangleCount, vertexCount));
        }

        var cells = new Cell[r.Count32(7)];
        var occupied = new HashSet<Pair>();
        for (var i = 0; i < cells.Length; i++)
        {
            var offset = r.Position;
            var xy = r.ReadPair();
            if (xy.X >= grid.X || xy.Y >= grid.Y || !occupied.Add(xy))
            {
                throw Invalid("Duplicate or out-of-grid cell");
            }

            var placed = new Placement[r.Count8(16)];
            for (var j = 0; j < placed.Length; j++)
            {
                var entry = r.Position;
                var index = r.U8();
                var flags = r.U8();
                if (index >= models.Length)
                {
                    throw Invalid("Placed model index is outside its table");
                }

                placed[j] = new Placement(entry, index, flags, r.Translation(), r.Vector16(), null);
            }

            var solids = new Placement[r.Count8(15)];
            for (var j = 0; j < solids.Length; j++)
            {
                var entry = r.Position;
                var index = r.I8();
                if (index < 0 || index >= collision.Length)
                {
                    throw Invalid("Placed collision index is outside its table");
                }

                solids[j] = new Placement(entry, index, 0, r.Translation(), r.Vector16(), null);
            }

            var aux = new Placement[r.CountSigned8(19)];
            for (var j = 0; j < aux.Length; j++)
            {
                var entry = r.Position;
                var index = r.U8();
                var raw = r.ReadPair();
                if (index >= auxiliary.Length)
                {
                    throw Invalid("Placed auxiliary index is outside its table");
                }

                aux[j] = new Placement(entry, index, 0, r.Translation(), r.Vector16(), raw);
            }

            cells[i] = new Cell(offset, xy, placed, solids, aux);
        }

        var paths = new PathRecord[r.Count16(6)];
        for (var i = 0; i < paths.Length; i++)
        {
            var offset = r.Position;
            var refs = new Pair[r.Count32(4)];
            for (var j = 0; j < refs.Length; j++)
            {
                refs[j] = r.ReadPair();
                if (!occupied.Contains(refs[j]))
                {
                    throw Invalid("Path refers to an absent cell");
                }
            }

            var points = new Vector[r.Count16(12)];
            for (var j = 0; j < points.Length; j++)
            {
                points[j] = r.Vector32();
            }

            paths[i] = new PathRecord(offset, refs, points);
        }

        var nodes = new NavigationNode[r.Count16(17)];
        for (var i = 0; i < nodes.Length; i++)
        {
            var offset = r.Position;
            var position = r.Vector32();
            var raw = r.ReadPair();
            var links = new int[r.Count8(2)];
            for (var j = 0; j < links.Length; j++)
            {
                links[j] = r.U16();
                if (links[j] >= nodes.Length)
                {
                    throw Invalid("Navigation link is outside its table");
                }
            }

            nodes[i] = new NavigationNode(offset, position, raw, links);
        }

        if (r.Position != data.Length)
        {
            throw Invalid("Unexpected trailing track bytes");
        }

        return new DhjTrackFile
        {
            GridSize = grid,
            StartCell = startCell,
            StartPosition = start,
            StartRotationRaw = rotation,
            Textures = textures,
            Sky = sky,
            Models = models,
            CollisionModels = collision,
            AuxiliaryModels = auxiliary,
            Cells = cells,
            Paths = paths,
            Navigation = nodes,
            ParsedEnd = r.Position
        };
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("DHJ track: " + message + ".");
    }

    public readonly record struct Pair(int X, int Y);

    public readonly record struct Vector(int X, int Y, int Z);

    public sealed record Binding(int Offset, string Model, int TextureIndex, string Texture, int? CullingRadius);

    public sealed record CollisionModel(
        int Offset,
        int Flag,
        Vector[] Vertices,
        Vector[] Triangles,
        IReadOnlyList<short[]> UnusedSixShortRecords);

    public sealed record AuxiliaryModel(int Offset, Vector[] Vertices, Vector[] Triangles);

    public sealed record Placement(
        int Offset,
        int Index,
        int Flags,
        Vector Translation,
        Vector RotationRaw,
        Pair? RawValues);

    public sealed record Cell(int Offset, Pair Xy, Placement[] Models, Placement[] Collision, Placement[] Auxiliary);

    public sealed record PathRecord(int Offset, Pair[] Cells, Vector[] Points);

    public sealed record NavigationNode(int Offset, Vector Position, Pair RawValues, int[] Links);

    private ref struct Reader(ReadOnlySpan<byte> data, CancellationToken token)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _records;
        public int Position { get; private set; }

        private void Require(int count)
        {
            token.ThrowIfCancellationRequested();
            if (count < 0 || count > _data.Length - Position)
            {
                throw Invalid("Truncated field");
            }
        }

        public byte U8()
        {
            Require(1);
            return _data[Position++];
        }

        public sbyte I8()
        {
            return unchecked((sbyte)U8());
        }

        public ushort U16()
        {
            Require(2);
            var v = BinaryPrimitives.ReadUInt16LittleEndian(_data[Position..]);
            Position += 2;
            return v;
        }

        public short I16()
        {
            return unchecked((short)U16());
        }

        private uint U32()
        {
            Require(4);
            var v = BinaryPrimitives.ReadUInt32LittleEndian(_data[Position..]);
            Position += 4;
            return v;
        }

        private int I32()
        {
            return unchecked((int)U32());
        }

        public int Records(int count, int minimumBytes)
        {
            if (count < 0 || count > 100_000 || count > 1_000_000 - _records)
            {
                throw Invalid("Record count budget exceeded");
            }

            Require(checked(count * minimumBytes));
            _records += count;
            return count;
        }

        public int Count8(int minimum)
        {
            return Records(U8(), minimum);
        }

        public int CountSigned8(int minimum)
        {
            return Records(I8(), minimum);
        }

        public int Count16(int minimum)
        {
            return Records(U16(), minimum);
        }

        public int Count32(int minimum)
        {
            var count = U32();
            if (count > 100_000)
            {
                throw Invalid("Record count budget exceeded");
            }

            return Records((int)count, minimum);
        }

        public Pair ReadPair()
        {
            return new Pair(U16(), U16());
        }

        public Vector Vector16()
        {
            return new Vector(I16(), I16(), I16());
        }

        public Vector Vector32()
        {
            return new Vector(I32(), I32(), I32());
        }

        public Vector Translation()
        {
            return new Vector(I16(), I32(), I16());
        }

        public Vector[] Vectors16(int count)
        {
            var values = new Vector[Records(count, 6)];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = Vector16();
            }

            return values;
        }

        public Vector[] Triangles(int count, int vertices)
        {
            var values = new Vector[Records(count, 6)];
            for (var i = 0; i < values.Length; i++)
            {
                var v = new Vector(U16(), U16(), U16());
                if (v.X >= vertices || v.Y >= vertices || v.Z >= vertices)
                {
                    throw Invalid("Triangle index is outside its vertex table");
                }

                values[i] = v;
            }

            return values;
        }

        public string Name()
        {
            var start = Position;
            while (true)
            {
                var value = U8();
                if (value == 0)
                {
                    break;
                }

                if (Position - start > 256 || value > 127 || value < 32 || value is (byte)'\\' or (byte)':')
                {
                    throw Invalid("Invalid resource name");
                }
            }

            var name = Encoding.ASCII.GetString(_data.Slice(start, Position - start - 1));
            if (name.Length == 0 || name.Split('/').Any(part => part is "" or "." or ".."))
            {
                throw Invalid("Unsafe resource name");
            }

            return "data/3d/" + name;
        }

        public Binding ReadBinding(string[] textures, bool hasRadius)
        {
            var offset = Position;
            var name = Name() + ".mbac";
            var texture = U8();
            if (texture >= textures.Length)
            {
                throw Invalid("Texture index is outside its table");
            }

            return new Binding(offset, name, texture, textures[texture], hasRadius ? U16() : null);
        }
    }
}
