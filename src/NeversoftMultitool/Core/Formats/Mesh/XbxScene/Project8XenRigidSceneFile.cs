// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.NextGenSceneBinary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>The Project 8 Xbox 360 v3 rigid CScene with adjacent, headered vertex and strip buffers.</summary>
internal static class Project8XenRigidSceneFile
{
    internal static XbxScene? TryParse(string name, byte[] data, CancellationToken token)
    {
        if ((!name.EndsWith(".mdl.xen", StringComparison.OrdinalIgnoreCase) &&
             !name.EndsWith(".scn.xen", StringComparison.OrdinalIgnoreCase)) ||
            !NextGenSceneHeader.TryFindSceneOffset(data, out var scene) || data[0x20] != 3 ||
            !NextGenMeshTable.TryFindExact(data, scene, out var table, out var count) ||
            ReadUInt32(data, table + 0x60) != uint.MaxValue)
        {
            return null;
        }
        token.ThrowIfCancellationRequested();
        try
        {
            var materials = NextGenXenMaterials.ReadRigid(data, token);
            if (materials is null)
            {
                return null;
            }
            long previousEnd = table + (long)count * SMeshRecordSize;
            var rigid = NextGenRigidGeometry.ReadSectors(data, scene, table, count, 0x50, materials,
                record => ReadMesh(data, scene, record, ref previousEnd, token), token);
            return Array.Exists(rigid.Sectors, static sector => sector.IsSkinned) ? null : rigid;
        }
        catch (InvalidDataException)
        {
            // Another layout may still have geometry understood by the existing recovery reader.
            return null;
        }
    }

    private static XbxMesh ReadMesh(byte[] data, int scene, int record, ref long previousEnd, CancellationToken token)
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
        var indexEnd = indexHeader + BlockHeaderSize + indexCount * sizeof(ushort);
        if (ReadUInt32(data, record + 0x60) != uint.MaxValue ||
            ReadUInt16(data, record + 0x18) != 0 || data[record + 0x1F] != 0x78 ||
            tangentBytes is not (0 or 4 or 8) || colorOffset != 16 + tangentBytes || uvOffset != colorOffset + 4 ||
            mask == 0 || (mask & 0x5555) != 0 || uvOffset + 4 * BitOperations.PopCount((uint)mask) != stride ||
            vertexBytes != vertexCount * stride || vertexHeader < previousEnd ||
            vertexHeader + BlockHeaderSize + vertexBytes != indexHeader || indexEnd > data.Length)
        {
            throw new InvalidDataException("Invalid Xenon rigid draw declaration or inline buffer range.");
        }
        // Both allocation headers repeat the strip count: little-endian at the beginning
        // of the vertex allocation and big-endian at the end of the index header.
        if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)vertexHeader)) != indexCount ||
            ReadUInt32(data, (int)indexHeader + 0x1C) != indexCount)
        {
            throw new InvalidDataException("Xenon rigid buffer headers disagree with the draw's strip count.");
        }
        var indices = NextGenLaterRevision.ReadIndices(data, scene, record, indexCount, vertexCount, null);
        if (indices.Length == 0)
        {
            throw new InvalidDataException("Invalid Xenon rigid strip.");
        }
        previousEnd = indexEnd;
        var (vertices, extras) = NextGenRigidGeometry.ReadVertices(data, (int)vertexHeader + BlockHeaderSize, vertexCount,
            stride, 12, colorOffset, uvOffset, mask, 2, true, token);
        var center = ReadVec3(data, record);
        var radius = ReadSingle(data, record + 0x0C);
        if (!NextGenLaterRevision.IsBoundingSphereCredible(vertices, center, radius) ||
            Array.Exists(vertices, static v => !float.IsFinite(v.TexCoord.X) || !float.IsFinite(v.TexCoord.Y)))
        {
            throw new InvalidDataException("Xenon rigid draw has invalid positions or primary UVs.");
        }
        return new XbxMesh
        {
            BsphereCenter = center,
            BsphereRadius = radius,
            MaterialChecksum = ReadUInt32(data, record + 0x14),
            Vertices = vertices,
            ExtraTexCoords = extras,
            P8XenUvDeclarations = mask,
            FaceIndices = indices,
            IsPreTriangulated = true
        };
    }
}
