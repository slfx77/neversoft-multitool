// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.NextGenSceneBinary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

internal enum XenRigidBufferLayout { Project8, ProvingGround, ProvingGroundSoftEdge }

/// <summary>Reads a Xenon rigid draw with adjacent vertex and strip allocations.</summary>
internal static class XenRigidDrawReader
{
    internal static XbxMesh Read(byte[] data, int scene, int record, ref long previousEnd,
        XenRigidBufferLayout layout, CancellationToken token, bool bedroom = false, bool bell = false)
    {
        var indexCount = ReadUInt16(data, record + 0x24);
        var vertexCount = ReadUInt16(data, record + 0x26);
        var vertexHeader = (long)scene + ReadUInt32(data, record + 0x40);
        var indexHeader = (long)scene + ReadUInt32(data, record + 0x5C);
        var vertexBytes = ReadUInt32(data, record + 0x4C);
        var stride = data[record + 0x5A];
        var uvOffset = data[record + 0x1A];
        var colorOffset = data[record + 0x1B];
        var mask = ReadUInt16(data, record + 0x1C);
        var tangentBytes = data[record + 0x1E];
        var declaration = data[record + 0x1F];
        var isProject8 = layout == XenRigidBufferLayout.Project8;
        // Outside School's declaration carries 0x14 in this field and stores the
        // color at 0x20, after 16 bytes between the packed normal and color.
        var matchesAttributeOffsets = (tangentBytes is 0 or 4 or 8) && colorOffset == 16 + tangentBytes
            || isProject8 && tangentBytes == 0x14 && mask == 0x02AA && colorOffset == 0x20;
        var matchesUvLayout = isProject8 && mask == 0
            ? declaration == 0x38 && uvOffset == 0 && colorOffset + 4 == stride
            : declaration == 0x78 && mask != 0 && (mask & 0x5555) == 0 &&
              uvOffset == colorOffset + 4 && uvOffset + 4 * BitOperations.PopCount((uint)mask) == stride;
        var indexEnd = indexHeader + BlockHeaderSize + indexCount * sizeof(ushort);
        if (ReadUInt32(data, record + 0x60) != uint.MaxValue ||
            ReadUInt16(data, record + 0x18) != 0 || !matchesAttributeOffsets || !matchesUvLayout ||
            vertexBytes != vertexCount * stride || vertexHeader < previousEnd ||
            vertexHeader + BlockHeaderSize + vertexBytes != indexHeader || indexEnd > data.Length)
        {
            throw new InvalidDataException("Invalid Xenon rigid draw declaration or inline buffer range.");
        }
        var vertexAllocation = data.AsSpan((int)vertexHeader, BlockHeaderSize);
        var indexAllocation = data.AsSpan((int)indexHeader, BlockHeaderSize);
        if (isProject8)
        {
            // The v3 allocations each repeat the strip count, in opposite byte orders.
            if (BinaryPrimitives.ReadUInt32LittleEndian(vertexAllocation) != indexCount ||
                BinaryPrimitives.ReadUInt32BigEndian(indexAllocation[0x1C..]) != indexCount)
            {
                throw new InvalidDataException("Xenon rigid buffer headers disagree with the draw's strip count.");
            }
        }
        else
        {
            CheckProvingGroundHeaders(vertexAllocation, indexAllocation, mask, tangentBytes,
                layout == XenRigidBufferLayout.ProvingGroundSoftEdge);
        }

        var indices = NextGenLaterRevision.ReadIndices(data, scene, record, indexCount, vertexCount, null);
        if (indices.Length == 0)
        {
            throw new InvalidDataException("Invalid Xenon rigid strip.");
        }
        previousEnd = indexEnd;
        var (vertices, extras) = NextGenRigidGeometry.ReadVertices(data, (int)vertexHeader + BlockHeaderSize, vertexCount,
            stride, 12, colorOffset, uvOffset, mask, 2, true, token, extendedRangeHalf: isProject8);
        var center = ReadVec3(data, record);
        var radius = ReadSingle(data, record + 0x0C);
        var material = ReadUInt32(data, record + 0x14);
        if ((!NextGenLaterRevision.IsBoundingSphereCredible(vertices, center, radius) &&
             !(bell && NextGenRigidGeometry.IsProvingGroundBellPointQuad(material, vertices, indices, center, radius))) ||
            !HasValidPrimaryUvs(vertices, material, indices.Length, bedroom))
        {
            throw new InvalidDataException("Xenon rigid draw has invalid positions or primary UVs.");
        }
        return new XbxMesh
        {
            BsphereCenter = center,
            BsphereRadius = radius,
            MaterialChecksum = material,
            Vertices = vertices,
            ExtraTexCoords = extras,
            P8XenUvDeclarations = mask,
            FaceIndices = indices,
            IsPreTriangulated = true
        };
    }

    private static bool HasValidPrimaryUvs(XbxVertex[] vertices, uint material, int indexCount, bool bedroom)
    {
        for (var index = 0; index < vertices.Length; index++)
        {
            var uv = vertices[index].TexCoord;
            if ((!float.IsFinite(uv.X) || !float.IsFinite(uv.Y)) &&
                !(bedroom && ProvingGroundBedroomUvs.IsUndefinedCorner(material, vertices.Length, indexCount, index, uv)))
            {
                return false;
            }
        }
        return true;
    }

    // The PG vertex allocation describes the active lanes and the index allocation
    // repeats that declaration in reverse byte order. These bytes are not strip counts.
    private static void CheckProvingGroundHeaders(ReadOnlySpan<byte> vertex, ReadOnlySpan<byte> index,
        ushort uvMask, byte tangentBytes, bool softEdge)
    {
        Span<byte> expected = stackalloc byte[BlockHeaderSize];
        expected.Clear();
        // Byte zero is the position entry. Some draws omit tag 03 from the
        // allocation while retaining the packed normal in their vertex payload.
        var next = 1;
        if (softEdge)
        {
            if (uvMask != 0x002A || tangentBytes != 0)
            {
                throw new InvalidDataException("Unexpected Proving Ground soft-edge vertex channels.");
            }
            // The soft-edge allocation declares color before the packed normal.
            expected[next++] = 0x0A;
            expected[next++] = 0x03;
        }
        else if (vertex[1] == 0x03)
        {
            expected[next++] = 0x03;
        }
        for (var tangent = 0; tangent < tangentBytes / 4; tangent++, next++)
        {
            expected[next] = 0x07;
            expected[16 + next] = (byte)tangent;
        }
        if (!softEdge)
        {
            expected[next++] = 0x0A;
        }
        for (var lane = 0; lane < 8; lane++)
        {
            if ((uvMask & (2 << (lane * 2))) != 0)
            {
                expected[next] = 0x05;
                expected[16 + next] = (byte)lane;
                next++;
            }
        }
        if (!vertex.SequenceEqual(expected))
        {
            throw new InvalidDataException("Proving Ground vertex allocation disagrees with the rigid draw declaration.");
        }
        expected.Reverse();
        if (!index.SequenceEqual(expected))
        {
            throw new InvalidDataException("Proving Ground index allocation disagrees with the reversed vertex declaration.");
        }
    }
}
