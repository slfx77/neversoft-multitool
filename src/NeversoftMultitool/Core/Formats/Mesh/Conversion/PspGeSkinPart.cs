// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Appends a PSP GE skin to its declared rig and preserves that part's normal and mip data.</summary>
internal static class PspGeSkinPart
{
    internal static void Append(ModelDocument document, PspGeMeshFile mesh, string path, string prefix,
        Ps2Skeleton rig, Matrix4x4[]? inverseBinds, CancellationToken token)
    {
        if (!PspCutSkinRigResolver.HasCompleteCompatibleJointRange(mesh, rig.Bones.Length))
        {
            throw new InvalidDataException($"'{path}' has a GE bone palette outside its declared rig.");
        }
        var firstTexture = document.Textures.Count;
        var firstMaterial = document.Materials.Count;
        XbxGeometryWriter.AppendExplicitSkinPart(document, mesh.Scene, mesh.ResolveTexture, prefix, 0, rig,
            inverseBinds, token);
        RecordAuthoredNormals(document, mesh, firstMaterial, token);
        PspGeMipChainExport.Attach(document, mesh, firstTexture);
    }

    private static void RecordAuthoredNormals(ModelDocument document, PspGeMeshFile mesh, int firstMaterial,
        CancellationToken token)
    {
        var authored = mesh.Scene.Sectors.SelectMany(sector => sector.Meshes)
            .GroupBy(draw => draw.MaterialChecksum)
            .Where(group => group.All(draw => draw.Vertices.All(HasAuthoredNormal)))
            .Select(group => group.Key)
            .ToHashSet();
        for (var index = firstMaterial; index < document.Materials.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var metadata = document.Materials[index].NativeMetadata;
            if (metadata is [PspGeMaterialRenderMetadata state] && authored.Contains(state.Checksum))
            {
                metadata[0] = state with { HasAuthoredNormals = true };
            }
        }
    }

    private static bool HasAuthoredNormal(XbxVertex vertex) =>
        vertex.HasNormal && vertex.Normal.LengthSquared() is > .000001f and < float.PositiveInfinity;
}
