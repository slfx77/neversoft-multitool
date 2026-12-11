// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.NextGenSceneBinary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Original rigid CScene and its PAK-owned RSX geometry allocation. Package selection belongs to the caller.</summary>
internal static class Project8Ps3ParkSceneFile
{
    internal static XbxScene Parse(byte[] sceneData, byte[] geometryVram, CancellationToken token = default) =>
        ParseCore(sceneData, geometryVram, false, false, token);

    internal static XbxScene ParseProvingGround(byte[] sceneData, byte[] geometryVram, CancellationToken token,
        bool bell = false) =>
        ParseCore(sceneData, geometryVram, true, bell, token);

    private static XbxScene ParseCore(byte[] sceneData, byte[] geometryVram, bool provingGround, bool bell,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(sceneData);
        ArgumentNullException.ThrowIfNull(geometryVram);
        token.ThrowIfCancellationRequested();
        if (!NextGenSceneHeader.TryFindSceneOffset(sceneData, out var scene) || scene > sceneData.Length - 0x84 ||
            !NextGenMeshTable.TryFindExact(sceneData, scene, out var table, out var meshCount))
        {
            throw new InvalidDataException("PS3 rigid scene has no exact CScene mesh table.");
        }

        var sectorSize = provingGround ? 0x60 : 0x50;
        var materials = provingGround
            ? ProvingGroundSkinMaterials.ReadOptional(sceneData, park: true, token: token) ??
              throw new InvalidDataException("Invalid Proving Ground PS3 v4 park material list.")
            : P8Ps3ParkMaterials.Read(sceneData, token);
        if (bell)
        {
            ProvingGroundBellBillboardDraw.ValidateMaterial(materials.GetValueOrDefault(ProvingGroundBellBillboardDraw.Material));
        }
        long previousBufferEnd = 0;
        return NextGenRigidGeometry.ReadSectors(sceneData, scene, table, meshCount, sectorSize, materials,
            record => ReadMesh(sceneData, geometryVram, scene, record, provingGround, bell, ref previousBufferEnd, token), token);
    }

    private static XbxMesh ReadMesh(byte[] data, byte[] vram, int scene, int record, bool provingGround, bool bell,
        ref long previousBufferEnd, CancellationToken token)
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
        var normalOffset = data[record + 0x1C];
        var tangentOffset = data[record + 0x1D];
        var standard = tangentBytes is 0 or 4 or 8 && normalOffset == 12 &&
            tangentOffset == (tangentBytes == 0 ? 0 : 16) && colorOffset == 16 + tangentBytes;
        // Bridge also has seven position/wibble streams. Their position is first, followed by the
        // extra vertex inputs, then the packed normal and RGBA at the declared offsets.
        var wibble = provingGround && tangentBytes == 16 && normalOffset == 24 && tangentOffset == 0 && colorOffset == 28;
        var billboard = !provingGround && tangentBytes == 20 && normalOffset == 24 && tangentOffset == 28 &&
            colorOffset == 32 && uvMask == 0x02AA;
        var format = data[record + 0x1B];
        var withoutUvs = !provingGround && format == 0x38 && uvMask == 0 && uvOffset == 0 && stride == colorOffset + 4;
        var withUvs = format == 0x78 && uvOffset == colorOffset + 4 && uvMask != 0 &&
            (uvMask & (provingGround ? 0xAAAA : 0x5555)) == 0 && uvOffset + 4 * BitOperations.PopCount((uint)uvMask) == stride;
        var uvBit = provingGround ? 1 : 2;
        var indexEnd = indexStart + (long)indexCount * sizeof(ushort);
        // Each PS3 draw owns adjacent vertex/index ranges in the single .vgeom allocation.
        // The separate skin position descriptor at +60 must be absent on this rigid route.
        if (ReadUInt32(data, record + 0x60) != uint.MaxValue || first < previousBufferEnd ||
            indexStart != first + (long)bytes || indexEnd > vram.Length || bytes != count * stride ||
            (!standard && !wibble && !billboard) || (!withUvs && !withoutUvs))
        {
            throw new InvalidDataException("PS3 rigid draw has invalid stream ownership or vertex declarations.");
        }
        if (billboard)
        {
            // The School exterior repeats the authored center immediately after each position.
            CheckBillboardCenters(vram, (int)first, stride, count, data.AsSpan(record, 12), token);
        }
        previousBufferEnd = indexEnd;
        var indices = NextGenLaterRevision.ReadIndices(data, scene, record, indexCount, count, vram);
        if (indices.Length == 0)
        {
            throw new InvalidDataException("PS3 rigid draw has invalid strip topology.");
        }
        var (vertices, extras) = NextGenRigidGeometry.ReadVertices(vram, (int)first, count, stride, normalOffset,
            colorOffset, uvOffset, uvMask, uvBit, false, token);
        var centre = ReadVec3(data, record);
        var radius = ReadSingle(data, record + 0x0C);
        var material = ReadUInt32(data, record + 0x14);
        if (!NextGenLaterRevision.IsBoundingSphereCredible(vertices, centre, radius) &&
            !(provingGround && NextGenRigidGeometry.IsProvingGroundBellPointQuad(material, vertices, indices, centre, radius)))
        {
            throw new InvalidDataException("PS3 rigid draw fails its declared bounding sphere.");
        }
        var waterBasis = !provingGround && material == P8Ps3WaterBasis.Material &&
            uvMask == 2 && tangentBytes == 4 && stride == 28 && count == 10
                ? P8Ps3WaterBasis.Read(vram.AsSpan((int)first, (int)bytes))
                : null;
        var pivot = bell && material == ProvingGroundBellBillboardDraw.Material
            ? ProvingGroundBellBillboardDraw.ReadPivot(vram, (int)first, stride, uvMask, vertices, indices)
            : (Vector3?)null;
        return new XbxMesh
        {
            BsphereCenter = centre,
            BsphereRadius = radius,
            MaterialChecksum = material,
            Vertices = vertices,
            ExtraTexCoords = extras,
            P8Ps3WaterBasis = waterBasis,
            P8Ps3UvDeclarations = provingGround ? null : uvMask,
            ProvingGroundPs3UvDeclarations = provingGround ? uvMask : null,
            ProvingGroundBillboardPivot = pivot,
            FaceIndices = indices,
            IsPreTriangulated = true
        };
    }

    private static void CheckBillboardCenters(byte[] vram, int start, int stride, int count, ReadOnlySpan<byte> center,
        CancellationToken token)
    {
        for (var vertex = 0; vertex < count; vertex++)
        {
            token.ThrowIfCancellationRequested();
            if (!vram.AsSpan(start + vertex * stride + 12, 12).SequenceEqual(center))
            {
                throw new InvalidDataException("PS3 billboard vertex center differs from the draw's declared center.");
            }
        }
    }
}
