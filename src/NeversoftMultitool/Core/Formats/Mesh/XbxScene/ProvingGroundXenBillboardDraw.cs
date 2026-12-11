// SPDX-License-Identifier: 0BSD
using System.Numerics;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.NextGenSceneBinary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Reads the original quad and common pivot of a Xenon billboard draw.</summary>
internal static class ProvingGroundXenBillboardDraw
{
    private const int CornerCount = 4;
    private const int FastStride = 36;
    private const int ScreenAlignedStride = 40;

    internal static XbxMesh Read(byte[] data, int scene, int record, ref long previousEnd, CancellationToken token,
        bool screenAligned = false)
    {
        token.ThrowIfCancellationRequested();
        RequireRange(data, record, SMeshRecordSize, "Xenon billboard mesh record");
        var vertexHeader = (long)scene + ReadUInt32(data, record + 0x40);
        var indexHeader = (long)scene + ReadUInt32(data, record + 0x5C);
        var indexEnd = indexHeader + BlockHeaderSize + CornerCount * sizeof(ushort);
        var stride = screenAligned ? ScreenAlignedStride : FastStride;
        var mask = (ushort)(screenAligned ? 0x0A : 0x02);
        if (ReadUInt16(data, record + 0x18) != 0 || data[record + 0x1A] != 32 || data[record + 0x1B] != 28 ||
            ReadUInt16(data, record + 0x1C) != mask || data[record + 0x1E] != 0x10 || data[record + 0x1F] != 0x78 ||
            ReadUInt16(data, record + 0x24) != CornerCount || ReadUInt16(data, record + 0x26) != CornerCount ||
            ReadUInt32(data, record + 0x4C) != CornerCount * stride || data[record + 0x5A] != stride ||
            ReadUInt32(data, record + 0x60) != uint.MaxValue || vertexHeader < 0 || vertexHeader < previousEnd ||
            vertexHeader + BlockHeaderSize + CornerCount * stride != indexHeader || indexEnd > data.Length)
        {
            throw new InvalidDataException("Invalid Xenon billboard declaration or inline buffer range.");
        }

        CheckHeaders(data.AsSpan((int)vertexHeader, BlockHeaderSize), data.AsSpan((int)indexHeader, BlockHeaderSize), screenAligned);
        var indices = NextGenLaterRevision.ReadIndices(data, scene, record, CornerCount, CornerCount, null);
        if (indices.Length != 6 || indices.Distinct().Count() != CornerCount)
        {
            throw new InvalidDataException("Xenon billboard strip does not form two triangles across four corners.");
        }

        var start = (int)vertexHeader + BlockHeaderSize;
        var center = ReadVec3(data, record);
        var radius = ReadSingle(data, record + 0x0C);
        Vector3 pivot;
        Vector2[][] extras = [];
        XbxVertex[] vertices;
        if (screenAligned)
        {
            // POSITION1 occupies bytes 12–23. Keep the packed normal payload at +24
            // and both original half2 coordinates, even though ScreenAligned does not light the normal.
            (vertices, extras) = NextGenRigidGeometry.ReadVertices(data, start, CornerCount, stride, 24, 28, 32,
                mask, 2, true, token);
            pivot = ProvingGroundBellBillboardDraw.ReadPivot(data, start, stride, mask, vertices, indices, xen: true);
            if (pivot != center || vertices.Any(static vertex => vertex.Color != Vector4.One || !IsFinite(vertex.TexCoord)) ||
                extras is not [var secondary] || !Array.TrueForAll(secondary, IsFinite))
            {
                throw new InvalidDataException("Xbox 360 Bell billboard corners lack their original center, color or UV inputs.");
            }
        }
        else
        {
            vertices = ReadCorners(data, start, out pivot);
        }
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
            ExtraTexCoords = extras,
            P8XenUvDeclarations = mask,
            ProvingGroundBillboardPivot = pivot
        };
    }

    private static void CheckHeaders(ReadOnlySpan<byte> vertex, ReadOnlySpan<byte> index, bool screenAligned)
    {
        Span<byte> declaration = stackalloc byte[BlockHeaderSize];
        declaration.Clear();
        // Two position entries (semantic indices 0 and 1), ARGB and UV0.
        declaration[2] = 0x0A;
        declaration[3] = 0x05;
        declaration[17] = 1;
        if (screenAligned)
        {
            declaration[4] = 0x05;
            declaration[20] = 1;
        }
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
            var offset = start + i * FastStride;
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

    private static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
}
