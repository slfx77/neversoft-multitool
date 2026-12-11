// SPDX-License-Identifier: 0BSD
using System.Numerics;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.NextGenSceneBinary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Rigid CScene sector ownership and vertex channels common to RSX and Xenon parks.</summary>
internal static class NextGenRigidGeometry
{
    private const int GeometrySize = 0x60;

    // The retail Bell scene stores seven collapsed quads with valid point bounds.
    internal static bool IsProvingGroundBellPointQuad(uint material, XbxVertex[] vertices, ushort[] indices,
        Vector3 center, float radius) =>
        material == 0xD79CFB6F && BitConverter.SingleToInt32Bits(radius) == 0 &&
        vertices.Length == 4 && indices.Length == 6 && indices.Distinct().Count() == 4 &&
        float.IsFinite(center.X) && float.IsFinite(center.Y) && float.IsFinite(center.Z) &&
        Array.TrueForAll(vertices, vertex => vertex.Position == center);

    internal static XbxScene ReadSectors(byte[] sceneData, int scene, int table, int meshCount, int sectorSize,
        Dictionary<uint, XbxMaterial> materials, Func<int, XbxMesh> readMesh, CancellationToken token)
    {
        var sectorCount = ReadUInt32(sceneData, scene + 0x6C);
        var sectorsStart = scene + (long)ReadUInt32(sceneData, scene + 0x70);
        var geomsStart = scene + (long)ReadUInt32(sceneData, scene + 0x74);
        if (sectorCount is 0 or > ushort.MaxValue || sectorsStart < scene + 0x84L ||
            sectorsStart + sectorCount * (long)sectorSize > geomsStart ||
            geomsStart + sectorCount * (long)GeometrySize > table)
        {
            throw new InvalidDataException("Rigid sector or geometry records exceed their declared tables.");
        }

        var sectors = new XbxSector[(int)sectorCount];
        var nextMesh = 0;
        for (var s = 0; s < sectors.Length; s++)
        {
            token.ThrowIfCancellationRequested();
            var sector = (int)sectorsStart + s * sectorSize;
            var geom = (int)geomsStart + s * GeometrySize;
            var first = ReadUInt32(sceneData, geom + 0x48);
            var count = ReadUInt32(sceneData, geom + 0x4C);
            if (first != nextMesh || count > meshCount - nextMesh)
            {
                throw new InvalidDataException("Rigid sector has an invalid mesh range.");
            }
            var meshes = new XbxMesh[(int)count];
            for (var m = 0; m < meshes.Length; m++, nextMesh++)
            {
                var record = table + nextMesh * SMeshRecordSize;
                var mesh = readMesh(record);
                if (!materials.ContainsKey(mesh.MaterialChecksum))
                {
                    throw new InvalidDataException($"Rigid draw references absent material {mesh.MaterialChecksum:X8}.");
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
            throw new InvalidDataException("Rigid sectors do not account for every declared draw.");
        }
        return new XbxScene { Materials = materials.Values.ToArray(), Sectors = sectors, Links = [] };
    }

    internal static (XbxVertex[] Vertices, Vector2[][] ExtraTexCoords) ReadVertices(
        byte[] buffer, int start, int count, int stride, int normalOffset, int colorOffset, int uvOffset,
        ushort uvMask, int uvBit, bool argb, CancellationToken token, bool extendedRangeHalf = false)
    {
        // Each occupied two-bit slot declares a half2. Holes occupy no buffer bytes,
        // but keep their native channel indices, including the three draws lacking UV0.
        var slots = (BitOperations.Log2((uint)uvMask) / 2) + 1;
        var extras = new Vector2[slots - 1][];
        for (var slot = 1; slot < slots; slot++)
        {
            extras[slot - 1] = (uvMask & (uvBit << (slot * 2))) != 0 ? new Vector2[count] : [];
        }
        var vertices = new XbxVertex[count];
        for (var i = 0; i < count; i++)
        {
            if ((i & 1023) == 0)
            {
                token.ThrowIfCancellationRequested();
            }
            var offset = start + i * stride;
            var color = offset + colorOffset;
            vertices[i] = new XbxVertex
            {
                Position = ReadVec3(buffer, offset),
                Normal = UnpackUnitVector(ReadUInt32(buffer, offset + normalOffset)),
                HasNormal = true,
                Color = (argb
                    ? new Vector4(buffer[color + 1], buffer[color + 2], buffer[color + 3], buffer[color])
                    : new Vector4(buffer[color], buffer[color + 1], buffer[color + 2], buffer[color + 3])) / 255f,
                HasColor = true
            };
            var cursor = offset + uvOffset;
            for (var slot = 0; slot < slots; slot++)
            {
                if ((uvMask & (uvBit << (slot * 2))) == 0)
                {
                    continue;
                }
                var uv = new Vector2(ReadHalf(ReadUInt16(buffer, cursor), extendedRangeHalf),
                    ReadHalf(ReadUInt16(buffer, cursor + 2), extendedRangeHalf));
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
        return (vertices, extras);
    }

    private static float ReadHalf(ushort word, bool extendedRange)
    {
        if (!extendedRange || (word & 0x7C00) != 0x7C00)
        {
            return HalfToSingle(word);
        }
        // The Xbox 360 vertex format uses exponent 31 as an ordinary exponent (31 - 15).
        var magnitude = 65_536f + (word & 0x03FF) * 64f;
        return (word & 0x8000) == 0 ? magnitude : -magnitude;
    }
}
