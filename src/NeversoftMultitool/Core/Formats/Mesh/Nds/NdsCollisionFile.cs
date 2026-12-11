using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>
///     A Vicarious Visions DS level's collision world — the <c>.lwc</c> beside each
///     level's <c>.prp</c>.
///     It holds three things over one shared vertex array: a triangle collision
///     surface, a doubly-linked EDGE NETWORK authored separately from that surface,
///     and a small class of triangles tagged into closed gameplay volumes.
///     <code>
///     +0x00 char[3] 'LWC'
///     +0x03 u8      version        1 Sk8land, 3 Downhill Jam, 4 Proving Ground
///     +0x04 u32     vertexCount    +0x08 u32 vertexOffset   (== headerSize)
///     +0x0C u32     triangleCount  +0x10 u32 triangleOffset
///     +0x14 u32     edgeCount      +0x18 u32 edgeOffset
///     +0x1C u32     accelOffset[]  the rest of the header; last section ends at EOF
///     </code>
///     The layout is self-describing and that is the parse gate: each section's stored
///     offset is reproduced by <c>align4(previous + count * stride)</c> with strides
///     6, 10 and 12, in all 23 shipped files. Three strides landing on three stored
///     offsets 23 times over is not a fit — and the ARM9 states them independently
///     (<c>LwcFile::Init</c> at <c>0x02047468</c> rebases exactly these fields, and the
///     element accessors at <c>0x02047A70</c>/<c>0x02047A80</c> spell strides 10 and 6).
///     Vertices are <c>s16</c> at <b>1/32</b> of a world unit, Z-up, the same space as
///     the level's render geometry — chosen against the render box over all 20 levels
///     rather than tuned: the own-level box wins at /32 for 15 of them and for at most
///     6 at any other power of two.
///     <b>What is deliberately not claimed.</b> The terrain code's WIDTH is
///     version-dependent: the Sk8land accessor reads a nibble, but Downhill Jam's
///     values run to 21, so the raw word is exposed rather than a decoded field. The
///     edge network's role as grind rails is an inference from its shape (a chained
///     1..6-typed polyline laid over the surface, sharing only 2,187 of 21,177 edges
///     with the mesh) — the structure is proven, the purpose is not. And the volume id
///     is not an ordinal, so what it indexes stays open.
/// </summary>
public sealed class NdsCollisionFile
{
    private const int FixedHeaderWords = 6;
    private const int VertexStride = 6;
    private const int FaceStride = 10;
    private const int EdgeStride = 12;

    /// <summary>World units per stored vertex unit.</summary>
    public const float VertexScale = 32f;

    private readonly NdsCollisionGroundGrid? _groundGrid;
    private readonly NdsCollisionGroundTree? _groundTree;

    private NdsCollisionFile(
        int version, Vector3[] vertices, NdsCollisionFace[] faces, NdsCollisionEdge[] edges,
        NdsCollisionGroundGrid? groundGrid, NdsCollisionGroundTree? groundTree)
    {
        Version = version;
        Vertices = vertices;
        Faces = faces;
        Edges = edges;
        _groundGrid = groundGrid;
        _groundTree = groundTree;
    }

    /// <summary>1 = Sk8land, 3 = Downhill Jam, 4 = Proving Ground.</summary>
    public int Version { get; }

    /// <summary>Shared by the faces and the edges, in world units.</summary>
    public IReadOnlyList<Vector3> Vertices { get; }

    public IReadOnlyList<NdsCollisionFace> Faces { get; }

    /// <summary>The chained edge network laid over the surface.</summary>
    public IReadOnlyList<NdsCollisionEdge> Edges { get; }

    /// <summary>
    ///     Queries initial Sk8land ground in the original signed FX32 placement coordinates.
    ///     The game returns height zero for a miss. False means this world has no supported grid.
    /// </summary>
    public bool TryGetGroundHeight(int x, int y, int z, out int groundZ)
    {
        groundZ = 0;
        if (_groundGrid is null)
        {
            return false;
        }

        groundZ = _groundGrid.GetHeight(x, y, z, Vertices, Faces);
        return true;
    }

    internal bool TryGetDownhillJamGroundHeight(int x, int y, int z, out int groundZ)
    {
        groundZ = z;
        return _groundTree is not null && _groundTree.TryGetHeight(x, y, z, Vertices, Faces, out groundZ);
    }

    public static bool IsCollisionWorld(ReadOnlySpan<byte> data)
    {
        return TryParse(data, out _);
    }

    public static bool TryParse(
        ReadOnlySpan<byte> data, [NotNullWhen(true)] out NdsCollisionFile? file)
    {
        file = null;
        if (data.Length < 0x1C
            || data[0] != (byte)'L' || data[1] != (byte)'W' || data[2] != (byte)'C')
        {
            return false;
        }

        var vertexCount = Read(data, 1);
        var vertexOffset = Read(data, 2);
        var faceCount = Read(data, 3);
        var faceOffset = Read(data, 4);
        var edgeCount = Read(data, 5);
        var edgeOffset = Read(data, 6);

        // The header ends where the vertices begin, which is how many acceleration
        // sections there are — the file states its own header size.
        if (vertexOffset < (FixedHeaderWords + 1) * 4 || vertexOffset % 4 != 0
                                                      || vertexOffset > data.Length)
        {
            return false;
        }

        if (vertexCount <= 0 || faceCount < 0 || edgeCount < 0
            || vertexCount > 1 << 20 || faceCount > 1 << 20 || edgeCount > 1 << 20)
        {
            return false;
        }

        // Every section offset is derivable, and reproducing the stored one is the gate.
        if (faceOffset != Align4(vertexOffset + vertexCount * VertexStride)
            || edgeOffset != Align4(faceOffset + faceCount * FaceStride)
            || Align4(edgeOffset + edgeCount * EdgeStride) > data.Length)
        {
            return false;
        }

        var vertices = new Vector3[vertexCount];
        for (var i = 0; i < vertexCount; i++)
        {
            var at = vertexOffset + i * VertexStride;
            vertices[i] = new Vector3(
                BinaryPrimitives.ReadInt16LittleEndian(data[at..]) / VertexScale,
                BinaryPrimitives.ReadInt16LittleEndian(data[(at + 2)..]) / VertexScale,
                BinaryPrimitives.ReadInt16LittleEndian(data[(at + 4)..]) / VertexScale);
        }

        var faces = new NdsCollisionFace[faceCount];
        for (var i = 0; i < faceCount; i++)
        {
            var at = faceOffset + i * FaceStride;
            int v0 = BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
            int v1 = BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 2)..]);
            int v2 = BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 4)..]);
            if (v0 >= vertexCount || v1 >= vertexCount || v2 >= vertexCount)
            {
                return false;
            }

            var tag = BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 6)..]);
            faces[i] = new NdsCollisionFace(
                v0, v1, v2, tag & 0xF, tag >> 4,
                BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 8)..]));
        }

        var edges = new NdsCollisionEdge[edgeCount];
        for (var i = 0; i < edgeCount; i++)
        {
            var at = edgeOffset + i * EdgeStride;
            int v0 = BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
            int v1 = BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 2)..]);
            int next = BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 4)..]);
            int previous = BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 6)..]);
            if (v0 >= vertexCount || v1 >= vertexCount)
            {
                return false;
            }

            if (next != NdsCollisionEdge.NoNeighbour && next >= edgeCount)
            {
                return false;
            }

            if (previous != NdsCollisionEdge.NoNeighbour && previous >= edgeCount)
            {
                return false;
            }

            var kind = BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 8)..]);
            edges[i] = new NdsCollisionEdge(
                v0, v1, next, previous, kind & 0xF, kind >> 4,
                BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 10)..]));
        }

        NdsCollisionGroundGrid? groundGrid = null;
        NdsCollisionGroundTree? groundTree = null;
        if (data[3] is 1 or 3 && vertexOffset >= 0x24)
        {
            var start = Read(data, 7);
            var end = Read(data, 8);
            if (start >= Align4(edgeOffset + edgeCount * EdgeStride) && start < end && end <= data.Length)
            {
                if (data[3] == 1)
                    groundGrid = NdsCollisionGroundGrid.TryRead(data[start..end], faceCount);
                else
                    groundTree = NdsCollisionGroundTree.TryRead(data[start..end], faceCount);
            }
        }

        file = new NdsCollisionFile(data[3], vertices, faces, edges, groundGrid, groundTree);
        return true;
    }

    internal static int? IntersectGroundRay(int x, int y, int top, int bottom, Vector3 first, Vector3 second,
        Vector3 third)
    {
        const int fractionBits = 24;
        // The parsed coordinates are exactly representable signed 1/32 units. The ray's XY are
        // 1024 times those source integers. Specialize the game's oriented segment/triangle test
        // (Sk8land 0x0204750c, Downhill Jam 0x01FF9AD0) to a downward ray: two signed barycentric numerators and the XY area.
        var a = first * VertexScale;
        var ab = (second - first) * VertexScale;
        var ac = (third - first) * VertexScale;
        var area = (long)ab.X * (int)ac.Y - (long)ab.Y * (int)ac.X;
        if (area <= 0 || top == bottom)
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

        var extent = top - bottom;
        var denominator = area * extent;
        var numerator = area * (top - ((long)(int)a.Z << 10)) - b * (int)ab.Z - c * (int)ac.Z;
        if (numerator < 0 || numerator > denominator)
        {
            return null;
        }

        // The ARM9 shifts both operands to fit a signed 64-bit hardware division and truncates
        // to 24 fractional bits. Multiplication afterward uses an arithmetic right shift.
        var shift = Math.Min(fractionBits, BitOperations.LeadingZeroCount((ulong)numerator) - 1);
        var fraction = (numerator << shift) / (denominator >> (fractionBits - shift));
        return top + (int)((-fraction * extent) >> fractionBits);
    }

    private static int Read(ReadOnlySpan<byte> data, int word)
    {
        return (int)BinaryPrimitives.ReadUInt32LittleEndian(data[(word * 4)..]);
    }

    private static int Align4(int value)
    {
        return (value + 3) & ~3;
    }
}
