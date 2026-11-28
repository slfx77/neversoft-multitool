// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.NextGenSceneBinary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Original rigid CScene and its PAK-owned RSX geometry allocation. Package selection belongs to the caller.</summary>
internal static class Project8Ps3ParkSceneFile
{
    private const int SectorSize = 0x50;
    private const int GeometrySize = 0x60;

    internal static XbxScene Parse(byte[] sceneData, byte[] geometryVram, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(sceneData);
        ArgumentNullException.ThrowIfNull(geometryVram);
        token.ThrowIfCancellationRequested();
        if (!NextGenSceneHeader.TryFindSceneOffset(sceneData, out var scene) || scene > sceneData.Length - 0x84 ||
            !NextGenMeshTable.TryFindExact(sceneData, scene, out var table, out var meshCount))
        {
            throw new InvalidDataException("Project 8 PS3 rigid scene has no exact CScene mesh table.");
        }

        var sectorCount = ReadUInt32(sceneData, scene + 0x6C);
        var sectorsStart = scene + (long)ReadUInt32(sceneData, scene + 0x70);
        var geomsStart = scene + (long)ReadUInt32(sceneData, scene + 0x74);
        if (sectorCount is 0 or > ushort.MaxValue || sectorsStart < scene + 0x84L ||
            sectorsStart + sectorCount * (long)SectorSize > geomsStart ||
            geomsStart + sectorCount * (long)GeometrySize > table)
        {
            throw new InvalidDataException("Project 8 PS3 sector or geometry records exceed their declared tables.");
        }

        var materials = P8Ps3ParkMaterials.Read(sceneData, token);
        var sectors = new XbxSector[(int)sectorCount];
        var nextMesh = 0;
        long previousBufferEnd = 0;
        for (var s = 0; s < sectors.Length; s++)
        {
            token.ThrowIfCancellationRequested();
            var sector = (int)sectorsStart + s * SectorSize;
            var geom = (int)geomsStart + s * GeometrySize;
            var first = ReadUInt32(sceneData, geom + 0x48);
            var count = ReadUInt32(sceneData, geom + 0x4C);
            if (first != nextMesh || count > meshCount - nextMesh)
            {
                throw new InvalidDataException("Project 8 PS3 sector has an invalid mesh range.");
            }
            var meshes = new XbxMesh[(int)count];
            for (var m = 0; m < meshes.Length; m++, nextMesh++)
            {
                var record = table + nextMesh * SMeshRecordSize;
                var mesh = ReadMesh(sceneData, geometryVram, scene, record, ref previousBufferEnd, token);
                if (!materials.ContainsKey(mesh.MaterialChecksum))
                {
                    throw new InvalidDataException($"Project 8 PS3 draw references absent material {mesh.MaterialChecksum:X8}.");
                }
                meshes[m] = mesh;
            }
            sectors[s] = new XbxSector
            {
                Checksum = ReadUInt32(sceneData, sector + 4),
                Flags = unchecked((int)ReadUInt32(sceneData, sector + 8)),
                BoneIndex = -1,
                BboxMin = ReadVec3(sceneData, geom + 0x10),
                BboxMax = ReadVec3(sceneData, geom + 0x20),
                BsphereCenter = ReadVec3(sceneData, sector + 0x30),
                BsphereRadius = ReadSingle(sceneData, sector + 0x3C),
                Meshes = meshes
            };
        }
        if (nextMesh != meshCount)
        {
            throw new InvalidDataException("Project 8 PS3 sectors do not account for every declared draw.");
        }
        return new XbxScene { Materials = materials.Values.ToArray(), Sectors = sectors, Links = [] };
    }

    private static XbxMesh ReadMesh(byte[] data, byte[] vram, int scene, int record, ref long previousBufferEnd,
        CancellationToken token)
    {
        var count = ReadUInt16(data, record + 0x26);
        var indexCount = ReadUInt16(data, record + 0x24);
        var first = ReadUInt32(data, record + 0x40);
        var bytes = ReadUInt32(data, record + 0x4C);
        var indexStart = ReadUInt32(data, record + 0x5C);
        var stride = data[record + 0x5A];
        var tangentBytes = data[record + 0x1A];
        var colorOffset = data[record + 0x1F];
        var uvOffset = data[record + 0x1E];
        var uvMask = ReadUInt16(data, record + 0x18);
        var indexEnd = indexStart + (long)indexCount * sizeof(ushort);
        // Each PS3 draw owns adjacent vertex/index ranges in the single .vgeom allocation.
        // The separate skin position descriptor at +60 must be absent on this rigid route.
        if (ReadUInt32(data, record + 0x60) != uint.MaxValue || first < previousBufferEnd ||
            indexStart != first + (long)bytes || indexEnd > vram.Length || bytes != count * stride ||
            tangentBytes is not (0 or 4 or 8) || data[record + 0x1B] != 0x78 || data[record + 0x1C] != 12 ||
            data[record + 0x1D] != (tangentBytes == 0 ? 0 : 16) ||
            colorOffset != 16 + tangentBytes || uvOffset != colorOffset + 4 ||
            uvMask == 0 || (uvMask & 0x5555) != 0 || uvOffset + 4 * BitOperations.PopCount((uint)uvMask) != stride)
        {
            throw new InvalidDataException("Project 8 PS3 rigid draw has invalid stream ownership or vertex declarations.");
        }
        previousBufferEnd = indexEnd;
        var indices = NextGenLaterRevision.ReadIndices(data, scene, record, indexCount, count, vram);
        if (indices.Length == 0)
        {
            throw new InvalidDataException("Project 8 PS3 rigid draw has invalid strip topology.");
        }
        // Each occupied two-bit slot declares a half2. Holes occupy no buffer bytes,
        // but keep their native channel indices, including the three draws lacking UV0.
        var slots = (BitOperations.Log2((uint)uvMask) / 2) + 1;
        var extras = new Vector2[slots - 1][];
        for (var slot = 1; slot < slots; slot++)
        {
            extras[slot - 1] = (uvMask & (2 << (slot * 2))) != 0 ? new Vector2[count] : [];
        }
        var vertices = new XbxVertex[count];
        for (var i = 0; i < count; i++)
        {
            if ((i & 1023) == 0)
            {
                token.ThrowIfCancellationRequested();
            }
            var offset = (int)first + i * stride;
            var color = offset + colorOffset;
            // The corresponding Xen vertex has A,R,G,B; PS3 stores R,G,B,A.
            vertices[i] = new XbxVertex
            {
                Position = ReadVec3(vram, offset),
                Normal = UnpackUnitVector(ReadUInt32(vram, offset + 12)),
                HasNormal = true,
                Color = new Vector4(vram[color], vram[color + 1], vram[color + 2], vram[color + 3]) / 255f,
                HasColor = true
            };
            var cursor = offset + uvOffset;
            for (var slot = 0; slot < slots; slot++)
            {
                if ((uvMask & (2 << (slot * 2))) == 0)
                {
                    continue;
                }
                var uv = new Vector2(HalfToSingle(ReadUInt16(vram, cursor)), HalfToSingle(ReadUInt16(vram, cursor + 2)));
                if (slot == 0)
                {
                    vertices[i].TexCoord = uv;
                }
                else
                {
                    extras[slot - 1][i] = uv;
                }
                cursor += 4;
            }
        }
        var centre = ReadVec3(data, record);
        var radius = ReadSingle(data, record + 0x0C);
        if (!NextGenLaterRevision.IsBoundingSphereCredible(vertices, centre, radius))
        {
            throw new InvalidDataException("Project 8 PS3 rigid draw fails its declared bounding sphere.");
        }
        return new XbxMesh
        {
            BsphereCenter = centre,
            BsphereRadius = radius,
            MaterialChecksum = ReadUInt32(data, record + 0x14),
            Vertices = vertices,
            ExtraTexCoords = extras,
            P8Ps3UvDeclarations = uvMask,
            FaceIndices = indices,
            IsPreTriangulated = true
        };
    }
}
