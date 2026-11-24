using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>Sk8land's BCH v1 XY grid and vertical collision query (ARM9 overlay 11, 0x02175858).</summary>
internal sealed class NdsCollisionGroundGrid
{
    private const int HeaderSize = 0x38;
    private const int FractionBits = 24;

    private readonly record struct Grid(int Width, int Depth, int XCount, int YCount,
        int XOffset, int YOffset, int Top, int Bottom);

    private readonly Grid _grid;
    private readonly int[] _starts;
    private readonly byte[] _cells;

    private NdsCollisionGroundGrid(Grid grid, int[] starts, byte[] cells)
    {
        _grid = grid;
        _starts = starts;
        _cells = cells;
    }

    public static NdsCollisionGroundGrid? TryRead(ReadOnlySpan<byte> data, int faceCount)
    {
        if (data.Length < HeaderSize || !data.StartsWith("BCH\x01"u8))
        {
            return null;
        }

        // The downward segment starts at the BCH maximum Z (+0x18) and ends at its
        // minimum Z (+0x0c), as loaded through 0x02047940 and 0x02047938.
        var grid = new Grid(Int32(data, 0x1c), Int32(data, 0x20), Int32(data, 0x24), Int32(data, 0x28),
            Int32(data, 0x2c), Int32(data, 0x30), Int32(data, 0x18), Int32(data, 0x0c));
        var cells = data[HeaderSize..];
        if (grid.Width is <= 0 or > (int.MaxValue >> 12) || grid.Depth is <= 0 or > (int.MaxValue >> 12)
            || grid.XCount <= 0 || grid.YCount <= 0 || grid.XCount * (long)grid.YCount > cells.Length / 2
            || grid.Top < grid.Bottom || (long)grid.Top - grid.Bottom > int.MaxValue)
        {
            return null;
        }

        var starts = new int[grid.XCount * grid.YCount];
        var at = 0;
        for (var i = 0; i < starts.Length; i++)
        {
            if (at > cells.Length - 2)
            {
                return null;
            }

            starts[i] = at;
            var count = UInt16(cells, at);
            at += sizeof(ushort);
            if (count > (cells.Length - at) / 2)
            {
                return null;
            }

            for (var j = 0; j < count; j++, at += sizeof(ushort))
            {
                if (UInt16(cells, at) >= faceCount)
                {
                    return null;
                }
            }
        }

        return new NdsCollisionGroundGrid(grid, starts, cells[..at].ToArray());
    }

    public int GetHeight(int x, int y, int z, IReadOnlyList<Vector3> vertices, IReadOnlyList<NdsCollisionFace> faces)
    {
        // C# integer division matches the original signed division, including coordinates below zero.
        var column = unchecked(x + _grid.XOffset) / (_grid.Width << 12);
        var row = unchecked(y + _grid.YOffset) / (_grid.Depth << 12);
        if ((uint)column >= (uint)_grid.XCount || (uint)row >= (uint)_grid.YCount)
        {
            return 0;
        }

        var at = _starts[column * _grid.YCount + row];
        var count = UInt16(_cells, at);
        var ceiling = unchecked(z + 0x12000);
        int? highest = null;
        for (var i = 0; i < count; i++)
        {
            at += sizeof(ushort);
            var face = faces[UInt16(_cells, at)];
            // The initial world mask is zero (0x02175b38); nonzero group IDs are enabled by gameplay.
            if ((face.Surface >> 8) != 0)
            {
                continue;
            }

            var height = Intersect(x, y, vertices[face.V0], vertices[face.V1], vertices[face.V2]);
            if (height is int hit && hit <= ceiling && (!highest.HasValue || hit > highest.Value))
            {
                highest = hit;
            }
        }

        return highest ?? 0;
    }

    private int? Intersect(int x, int y, Vector3 first, Vector3 second, Vector3 third)
    {
        // The parsed coordinates are exactly representable signed 1/32 units. The ray's XY are
        // 1024 times those source integers. Specialize the game's oriented segment/triangle test
        // (0x0204750c) to a downward ray: two signed barycentric numerators and the XY area.
        var a = first * NdsCollisionFile.VertexScale;
        var ab = (second - first) * NdsCollisionFile.VertexScale;
        var ac = (third - first) * NdsCollisionFile.VertexScale;
        var area = (long)ab.X * (int)ac.Y - (long)ab.Y * (int)ac.X;
        if (area <= 0 || _grid.Top == _grid.Bottom)
        {
            return null;
        }

        var dx = (long)x - ((int)a.X << 10);
        var dy = (long)y - ((int)a.Y << 10);
        var b = dx * (int)ac.Y - dy * (int)ac.X;
        var c = (long)(int)ab.X * dy - (long)(int)ab.Y * dx;
        if (b < 0 || c < 0 || b + c > area << 10)
        {
            return null;
        }

        var extent = _grid.Top - _grid.Bottom;
        var denominator = area * extent;
        var numerator = area * (_grid.Top - ((long)(int)a.Z << 10)) - b * (int)ab.Z - c * (int)ac.Z;
        if (numerator < 0 || numerator > denominator)
        {
            return null;
        }

        // The ARM9 shifts both operands to fit a signed 64-bit hardware division and truncates
        // to 24 fractional bits. Multiplication afterward uses an arithmetic right shift.
        var shift = Math.Min(FractionBits, BitOperations.LeadingZeroCount((ulong)numerator) - 1);
        var fraction = (numerator << shift) / (denominator >> (FractionBits - shift));
        return _grid.Top + (int)((-fraction * extent) >> FractionBits);
    }

    private static int Int32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data[at..]);

    private static int UInt16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
}
