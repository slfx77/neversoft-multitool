// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>Reads the indexed geometry and stored spatial ranges of a Neversoft NAV asset.</summary>
internal sealed record QbNavigationMesh(bool IsBigEndian, Vector3[] Positions, QbNavigationMesh.Triangle[] Triangles,
    QbNavigationMesh.SpatialIndex? Spatial)
{
    internal const string DisplayFormat = "NAV";
    internal const uint PakTypeHash = 0x199F902B;
    internal const int MaxBytes = 8 * 1024 * 1024;
    internal const int HeaderSize = 32;
    internal static readonly string[] Suffixes = [".nav", ".nav.ngc", ".nav.xen", ".nav.ps2", ".nav.wpc", ".nav.psp"];
    private const int VectorBytes = 16;
    private const int TriangleBytes = 6;
    private const int SpatialHeaderSize = 28;
    private const ushort NoNeighbor = 0xECFA;

    internal readonly record struct Triangle(ushort A, ushort B, ushort C, Vector3 Center,
        ushort Word00, ushort Word02, ushort Word04, ushort Word06, ushort Word08,
        ushort? NeighborAB, ushort? NeighborBC, ushort? NeighborCA)
    {
        internal bool ContainsVertex(ushort vertex) => vertex == A || vertex == B || vertex == C;
    }

    internal sealed record SpatialIndex(float MinX, float MaxX, float MinZ, float MaxZ, uint Word14, uint Word18,
        ushort[] TriangleReferences, ushort[] RangeOffsets);

    internal static QbNavigationMesh Read(AssetSource source, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        if (source is ArchiveAssetSource { Entry.Size: > MaxBytes })
        {
            throw new InvalidDataException("Invalid NAV file length.");
        }

        using var stream = source.OpenRead(token);
        var size = stream.Length;
        if (size is < HeaderSize or > MaxBytes)
        {
            throw new InvalidDataException("Invalid NAV file length.");
        }
        var data = new byte[(int)size];
        stream.ReadExactly(data);
        return Read(data, token);
    }

    internal static bool IsCandidateFileName(string name) => OrdinalFileName.HasAnySuffix(name, Suffixes);

    /// <summary>Reads the fixed header of a nonempty NAV mesh without loading its payload.</summary>
    internal static bool TryInspectGeometryHeader(ReadOnlySpan<byte> data, long size, out int triangleCount)
    {
        triangleCount = 0;
        if (!TryReadHeader(data, size, out var header) || header.PositionCount < 3 || header.TriangleCount == 0 ||
            size - header.SpatialOffset < SpatialHeaderSize + 2 * sizeof(ushort) || size % sizeof(ushort) != 0)
        {
            return false;
        }

        triangleCount = header.TriangleCount;
        return true;
    }

    internal static QbNavigationMesh Read(ReadOnlySpan<byte> data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (data.Length is < HeaderSize or > MaxBytes)
        {
            throw new InvalidDataException("Invalid NAV file length.");
        }

        if (!TryReadHeader(data, data.Length, out var header) ||
            data[header.TriangleEnd..header.SpatialOffset].ContainsAnyExcept((byte)0))
        {
            throw new InvalidDataException("NAV section offsets or alignment do not match the supported layout.");
        }

        var source = new NavigationData(data, header.BigEndian);
        if (header.TriangleCount == 0)
        {
            if (header.PositionCount != 0 || data.Length != HeaderSize + sizeof(uint) || source.Word(HeaderSize) != 0)
            {
                throw new InvalidDataException("Invalid empty NAV asset.");
            }
            return new QbNavigationMesh(header.BigEndian, [], [], null);
        }

        var positions = new Vector3[header.PositionCount];
        for (var i = 0; i < positions.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            positions[i] = source.Vector(HeaderSize + i * VectorBytes);
        }

        var triangles = new Triangle[header.TriangleCount];
        for (var i = 0; i < triangles.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            triangles[i] = ReadTriangle(source, header.TriangleOffset + i * TriangleBytes,
                header.CenterOffset + i * VectorBytes, header.StateOffset + i * VectorBytes, positions.Length);
        }
        ValidateNeighbors(triangles, token);
        var spatial = ReadSpatial(source, header.SpatialOffset, triangles.Length, token);
        return new QbNavigationMesh(header.BigEndian, positions, triangles, spatial);
    }

    private static bool TryReadHeader(ReadOnlySpan<byte> data, long size, out NavigationHeader header)
    {
        header = default;
        if (data.Length < HeaderSize || size is < HeaderSize or > MaxBytes)
        {
            return false;
        }

        var bigEndian = BinaryPrimitives.ReadUInt32BigEndian(data) == HeaderSize;
        var source = new NavigationData(data, bigEndian);
        var positionCount = source.Word(4);
        var triangleCount = source.Word(20);
        var centerOffset = HeaderSize + VectorBytes * (long)positionCount;
        var stateOffset = centerOffset + VectorBytes * (long)triangleCount;
        var triangleOffset = stateOffset + VectorBytes * (long)triangleCount;
        var triangleEnd = triangleOffset + TriangleBytes * (long)triangleCount;
        var spatialOffset = (triangleEnd + 3) & ~3L;
        if (source.Word(0) != HeaderSize || positionCount > ushort.MaxValue + 1u || triangleCount >= NoNeighbor ||
            source.Word(8) != centerOffset || source.Word(12) != stateOffset || source.Word(16) != triangleOffset ||
            source.Word(24) != spatialOffset || source.Word(28) != 0 || spatialOffset > size - sizeof(uint))
        {
            return false;
        }

        header = new NavigationHeader(bigEndian, (int)positionCount, (int)triangleCount, (int)centerOffset,
            (int)stateOffset, (int)triangleOffset, (int)triangleEnd, (int)spatialOffset);
        return true;
    }

    private readonly record struct NavigationHeader(bool BigEndian, int PositionCount, int TriangleCount, int CenterOffset,
        int StateOffset, int TriangleOffset, int TriangleEnd, int SpatialOffset);

    private static Triangle ReadTriangle(NavigationData source, int indices, int center, int state, int positionCount)
    {
        var a = source.Half(indices);
        var b = source.Half(indices + 2);
        var c = source.Half(indices + 4);
        if (a >= positionCount || b >= positionCount || c >= positionCount || a == b || b == c || c == a)
        {
            throw new InvalidDataException("A NAV triangle contains invalid position indices.");
        }

        return new Triangle(a, b, c, source.Vector(center), source.Half(state), source.Half(state + 2),
            source.Half(state + 4), source.Half(state + 6), source.Half(state + 8),
            ReadNeighbor(source, state + 10), ReadNeighbor(source, state + 12), ReadNeighbor(source, state + 14));
    }

    private static ushort? ReadNeighbor(NavigationData source, int offset)
    {
        var index = source.Half(offset);
        return index == NoNeighbor ? null : index;
    }

    private static void ValidateNeighbors(Triangle[] triangles, CancellationToken token)
    {
        for (var i = 0; i < triangles.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var triangle = triangles[i];
            if (!HasEdge(triangle.NeighborAB, triangle.A, triangle.B) ||
                !HasEdge(triangle.NeighborBC, triangle.B, triangle.C) ||
                !HasEdge(triangle.NeighborCA, triangle.C, triangle.A))
            {
                throw new InvalidDataException("A NAV triangle neighbor does not share its stored edge.");
            }

            bool HasEdge(ushort? neighbor, ushort a, ushort b) => neighbor is not { } index ||
                index != i && index < triangles.Length && triangles[index].ContainsVertex(a) && triangles[index].ContainsVertex(b);
        }
    }

    private static SpatialIndex ReadSpatial(NavigationData source, int offset, int triangleCount, CancellationToken token)
    {
        if (source.Length - offset < SpatialHeaderSize + 2 * sizeof(ushort))
        {
            throw new InvalidDataException("The NAV spatial index header is truncated.");
        }

        var referenceCount = source.Word(offset);
        var rangeStart = offset + SpatialHeaderSize + referenceCount * (long)sizeof(ushort);
        var rangeBytes = source.Length - rangeStart;
        if (referenceCount > ushort.MaxValue || rangeBytes < 2 * sizeof(ushort) || rangeBytes % sizeof(ushort) != 0)
        {
            throw new InvalidDataException("Invalid NAV spatial index extent.");
        }

        var minX = source.Single(offset + 4);
        var maxX = source.Single(offset + 8);
        var minZ = source.Single(offset + 12);
        var maxZ = source.Single(offset + 16);
        if (!Finite(minX, maxX, minZ) || !float.IsFinite(maxZ) || minX > maxX || minZ > maxZ)
        {
            throw new InvalidDataException("Invalid NAV spatial index bounds.");
        }

        var references = new ushort[(int)referenceCount];
        var start = offset + SpatialHeaderSize;
        for (var i = 0; i < references.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var index = source.Half(start + i * sizeof(ushort));
            if (index >= triangleCount)
            {
                throw new InvalidDataException("A NAV spatial range references a missing triangle.");
            }
            references[i] = index;
        }

        var ranges = new ushort[(int)(rangeBytes / sizeof(ushort))];
        for (var i = 0; i < ranges.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var range = source.Half((int)rangeStart + i * sizeof(ushort));
            if (range > references.Length || i > 0 && range < ranges[i - 1])
            {
                throw new InvalidDataException("Invalid NAV spatial range offset.");
            }
            ranges[i] = range;
        }
        if (ranges[0] != 0 || ranges[^1] != references.Length)
        {
            throw new InvalidDataException("NAV spatial range offsets do not span the triangle references.");
        }
        return new SpatialIndex(minX, maxX, minZ, maxZ, source.Word(offset + 20), source.Word(offset + 24),
            references, ranges);
    }

    private static bool Finite(float x, float y, float z) => float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z);

    private readonly ref struct NavigationData(ReadOnlySpan<byte> bytes, bool bigEndian)
    {
        private readonly EndianSpanReader _reader = new(bytes, bigEndian);

        internal int Length => _reader.Length;

        internal uint Word(int offset) => _reader.U32(offset);

        internal ushort Half(int offset) => _reader.U16(offset);

        internal float Single(int offset) => _reader.F32(offset);

        internal Vector3 Vector(int offset)
        {
            var x = Single(offset);
            var y = Single(offset + 4);
            var z = Single(offset + 8);
            if (!Finite(x, y, z) || Single(offset + 12) != 0)
            {
                throw new InvalidDataException("A NAV vector does not match the supported four-lane layout.");
            }
            return new Vector3(x, y, z);
        }
    }
}
