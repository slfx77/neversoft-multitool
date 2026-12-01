// SPDX-License-Identifier: 0BSD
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
                record => XenRigidDrawReader.Read(data, scene, record, ref previousEnd,
                    XenRigidBufferLayout.Project8, token), token);
            return Array.Exists(rigid.Sectors, static sector => sector.IsSkinned) ? null : rigid;
        }
        catch (InvalidDataException)
        {
            // Another layout may still have geometry understood by the existing recovery reader.
            return null;
        }
    }
}
