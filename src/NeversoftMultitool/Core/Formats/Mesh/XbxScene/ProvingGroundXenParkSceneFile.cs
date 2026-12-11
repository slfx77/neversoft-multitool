// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.NextGenSceneBinary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Reads the v4 Xbox 360 rigid park geometry from the original zone's main CScene.</summary>
internal static class ProvingGroundXenParkSceneFile
{
    private const int SectorSize = 0x60;
    private const uint BillboardShader = 0xA17D40ED;
    private const uint SoftEdgeShader = 0x0B2D522F;

    internal static XbxScene Parse(byte[] sceneData, Dictionary<uint, XbxMaterial> materials,
        CancellationToken token = default, bool bedroom = false, bool bell = false)
    {
        ArgumentNullException.ThrowIfNull(sceneData);
        ArgumentNullException.ThrowIfNull(materials);
        token.ThrowIfCancellationRequested();
        if (!NextGenSceneHeader.TryFindSceneOffset(sceneData, out var scene) ||
            scene > sceneData.Length - 0x84 || ReadUInt16(sceneData, 0x20) != 0x0410 ||
            ReadUInt32(sceneData, 0x28) != 0x10 || ReadUInt16(sceneData, 0x22) != materials.Count ||
            !NextGenMeshTable.TryFindExact(sceneData, scene, out var table, out var meshCount))
        {
            throw new InvalidDataException("Invalid Proving Ground v4 park scene or material table.");
        }

        var sectorCount = ReadUInt32(sceneData, scene + 0x6C);
        if (ReadUInt32(sceneData, scene + 0x70) + (long)sectorCount * SectorSize !=
            ReadUInt32(sceneData, scene + 0x74))
        {
            throw new InvalidDataException("Proving Ground park sector records do not fill the declared table.");
        }
        if (bell)
        {
            ProvingGroundBellBillboardDraw.ValidateXenMaterial(materials.GetValueOrDefault(ProvingGroundBellBillboardDraw.Material));
        }
        var previousEnd = table + (long)meshCount * SMeshRecordSize;
        var traversal = bell ? ProvingGroundXenTerrainDraw.ReadTraversal(sceneData, scene, table, meshCount, token) : null;
        var bellBillboardCount = 0;
        var park = NextGenRigidGeometry.ReadSectors(sceneData, scene, table, meshCount, SectorSize, materials,
            record =>
            {
                materials.TryGetValue(ReadUInt32(sceneData, record + 0x14), out var material);
                var shader = material?.NextGenXen?.ShaderChecksum;
                XbxMesh mesh;
                if (bell && material?.Checksum == ProvingGroundBellBillboardDraw.Material)
                {
                    bellBillboardCount++;
                    mesh = ProvingGroundXenBillboardDraw.Read(sceneData, scene, record, ref previousEnd, token, screenAligned: true);
                }
                else if (shader == BillboardShader)
                {
                    mesh = ProvingGroundXenBillboardDraw.Read(sceneData, scene, record, ref previousEnd, token);
                }
                else
                {
                    var layout = shader == SoftEdgeShader
                        ? XenRigidBufferLayout.ProvingGroundSoftEdge : XenRigidBufferLayout.ProvingGround;
                    mesh = XenRigidDrawReader.Read(sceneData, scene, record, ref previousEnd, layout, token, bedroom, bell);
                }
                if (traversal is not null && material?.NextGenXen is { ProvingGroundOrderGroup: { } group } authored)
                {
                    var physical = (record - table) / SMeshRecordSize;
                    mesh.ProvingGroundXenTerrainDraw = new(physical, traversal[physical], mesh.BsphereCenter,
                        mesh.BsphereRadius, ReadUInt32(sceneData, record + 0x10), sceneData[record + 0x3B], group,
                        authored.RenderState[3], authored.RenderState[4]);
                }
                return mesh;
            }, token);
        if (bell && bellBillboardCount != 10)
        {
            throw new InvalidDataException("The selected Xbox 360 Bell scene lacks its ten original ScreenAligned draws.");
        }
        if (Array.Exists(park.Sectors, static sector => sector.IsSkinned))
        {
            throw new InvalidDataException("A Proving Ground rigid park contains a skinned sector.");
        }
        return park;
    }
}
