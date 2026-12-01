// SPDX-License-Identifier: 0BSD
using System.Numerics;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.NextGenSceneBinary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Reads the original quad and common pivot of a Xenon Billboard_Fast draw.</summary>
internal static class ProvingGroundXenBillboardDraw
{
    private const int CornerCount = 4;
    private const int CornerStride = 36;

    internal static XbxMesh Read(byte[] data, int scene, int record, ref long previousEnd, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireRange(data, record, SMeshRecordSize, "Xenon billboard mesh record");
        var vertexHeader = (long)scene + ReadUInt32(data, record + 0x40);
        var indexHeader = (long)scene + ReadUInt32(data, record + 0x5C);
        var indexEnd = indexHeader + BlockHeaderSize + CornerCount * sizeof(ushort);
        if (ReadUInt16(data, record + 0x18) != 0 || data[record + 0x1A] != 32 || data[record + 0x1B] != 28 ||
            ReadUInt16(data, record + 0x1C) != 2 || data[record + 0x1E] != 0x10 || data[record + 0x1F] != 0x78 ||
            ReadUInt16(data, record + 0x24) != CornerCount || ReadUInt16(data, record + 0x26) != CornerCount ||
            ReadUInt32(data, record + 0x4C) != CornerCount * CornerStride || data[record + 0x5A] != CornerStride ||
            ReadUInt32(data, record + 0x60) != uint.MaxValue || vertexHeader < 0 || vertexHeader < previousEnd ||
            vertexHeader + BlockHeaderSize + CornerCount * CornerStride != indexHeader || indexEnd > data.Length)
        {
            throw new InvalidDataException("Invalid Xenon billboard declaration or inline buffer range.");
        }

        CheckHeaders(data.AsSpan((int)vertexHeader, BlockHeaderSize), data.AsSpan((int)indexHeader, BlockHeaderSize));
        var indices = NextGenLaterRevision.ReadIndices(data, scene, record, CornerCount, CornerCount, null);
        if (indices.Length != 6 || indices.Distinct().Count() != CornerCount)
        {
            throw new InvalidDataException("Xenon billboard strip does not form two triangles across four corners.");
        }

        var vertices = ReadCorners(data, (int)vertexHeader + BlockHeaderSize, out var pivot);
        var center = ReadVec3(data, record);
        var radius = ReadSingle(data, record + 0x0C);
        if (!NextGenLaterRevision.IsBoundingSphereCredible(vertices, center, radius))
        {
            throw new InvalidDataException("Xenon billboard corners fail their authored bounding sphere.");
        }
        for (var i = 0; i < indices.Length; i += 3)
        {
            var a = vertices[indices[i]].Position;
            var area = Vector3.Cross(vertices[indices[i + 1]].Position - a, vertices[indices[i + 2]].Position - a);
            if (area == Vector3.Zero || !IsFinite(area))
            {
                throw new InvalidDataException("Xenon billboard contains a degenerate triangle.");
            }
        }

        previousEnd = indexEnd;
        return new XbxMesh
        {
            BsphereCenter = center,
            BsphereRadius = radius,
            MaterialChecksum = ReadUInt32(data, record + 0x14),
            Vertices = vertices,
            FaceIndices = indices,
            IsPreTriangulated = true,
            P8XenUvDeclarations = 2,
            ProvingGroundBillboardPivot = pivot
        };
    }

    private static void CheckHeaders(ReadOnlySpan<byte> vertex, ReadOnlySpan<byte> index)
    {
        Span<byte> declaration = stackalloc byte[BlockHeaderSize];
        declaration.Clear();
        // Two position entries (semantic indices 0 and 1), ARGB and UV0.
        declaration[2] = 0x0A;
        declaration[3] = 0x05;
        declaration[17] = 1;
        if (!vertex.SequenceEqual(declaration))
        {
            throw new InvalidDataException("Xenon billboard vertex allocation does not declare both positions.");
        }
        declaration.Reverse();
        if (!index.SequenceEqual(declaration))
        {
            throw new InvalidDataException("Xenon billboard index allocation disagrees with the vertex declaration.");
        }
    }

    private static XbxVertex[] ReadCorners(byte[] data, int start, out Vector3 pivot)
    {
        pivot = ReadVec3(data, start + 12);
        if (!IsFinite(pivot))
        {
            throw new InvalidDataException("Xenon billboard has a nonfinite pivot.");
        }
        var vertices = new XbxVertex[CornerCount];
        for (var i = 0; i < vertices.Length; i++)
        {
            var offset = start + i * CornerStride;
            var position = ReadVec3(data, offset);
            var uv = new Vector2(HalfToSingle(ReadUInt16(data, offset + 32)), HalfToSingle(ReadUInt16(data, offset + 34)));
            if (!IsFinite(position) || ReadVec3(data, offset + 12) != pivot || ReadUInt32(data, offset + 24) != 0x7FC00000 ||
                !float.IsFinite(uv.X) || !float.IsFinite(uv.Y))
            {
                throw new InvalidDataException("Xenon billboard corner has an invalid position, pivot, marker or UV.");
            }
            vertices[i] = new XbxVertex
            {
                Position = position,
                Color = new Vector4(data[offset + 29], data[offset + 30], data[offset + 31], data[offset + 28]) / 255f,
                HasColor = true,
                TexCoord = uv
            };
        }
        if (vertices.Select(static vertex => vertex.Position).Distinct().Count() != CornerCount)
        {
            throw new InvalidDataException("Xenon billboard contains coincident corners.");
        }
        return vertices;
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
