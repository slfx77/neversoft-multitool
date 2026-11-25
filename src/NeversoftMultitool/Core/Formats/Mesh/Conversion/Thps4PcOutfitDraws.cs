// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using ParsedXbxScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Prepares a garment's original layered artwork and keeps its triangles in source order.</summary>
internal sealed class Thps4PcOutfitDraws(ParsedXbxScene scene, MeshChecksumTextureResolver textures, CancellationToken token)
{
    private readonly ILookup<uint, XbxMesh> _byMaterial = scene.Sectors.SelectMany(s => s.Meshes)
        .ToLookup(mesh => mesh.MaterialChecksum);
    private readonly Dictionary<XbxMesh, List<(XbxMesh Mesh, int? Material)>> _splits = [];

    internal void ApplyMaterial(ModelDocument document, XbxMaterial material, int materialIndex, string prefix)
    {
        var original = document.Materials[materialIndex];
        if (material.Passes.Length < 2 || textures(material.Passes[0].TextureChecksum) is not { } baseImage)
        {
            XbxSceneMaterials.Apply(document, original, material, textures, prefix, windowsShop: true);
            return;
        }

        var meshes = _byMaterial[material.Checksum].ToArray();
        var variants = Thps4PcOutfitOverlay.Bake(material, baseImage, textures, meshes, token);
        var assignments = new Dictionary<XbxMesh, Dictionary<(int, int, int), int>>();
        for (var i = 0; i < variants.Count; i++)
        {
            var variant = variants[i];
            var index = materialIndex;
            var target = original;
            var texturePrefix = prefix;
            if (i > 0)
            {
                target = new RenderMaterial { Name = original.Name + "__uv" + (i + 1) };
                target.NativeMetadata.AddRange(original.NativeMetadata);
                index = document.Materials.Count;
                document.Materials.Add(target);
                texturePrefix = target.Name + "__";
            }
            XbxSceneMaterials.Apply(document, target, material, textures, texturePrefix, true, variant);
            if (variant.Triangles is null)
            {
                continue;
            }

            foreach (var (mesh, triangles) in variant.Triangles)
            {
                if (!assignments.TryGetValue(mesh, out var ids))
                {
                    ids = [];
                    assignments.Add(mesh, ids);
                }
                for (var corner = 0; corner < triangles.Length; corner += 3)
                {
                    ids[(triangles[corner], triangles[corner + 1], triangles[corner + 2])] = index;
                }
            }
        }
        foreach (var (mesh, ids) in assignments)
        {
            _splits.Add(mesh, Split(mesh, ids));
        }
    }

    internal static IEnumerable<(XbxMesh Mesh, int? Material)> Enumerate(XbxMesh[] meshes, Thps4PcOutfitDraws? outfit)
    {
        foreach (var mesh in meshes)
        {
            if (outfit is not null && outfit._splits.TryGetValue(mesh, out var runs))
            {
                foreach (var run in runs)
                {
                    yield return run;
                }
            }
            else
            {
                yield return (mesh, null);
            }
        }
    }

    private static List<(XbxMesh, int?)> Split(XbxMesh mesh, Dictionary<(int, int, int), int> assignments)
    {
        var result = new List<(XbxMesh, int?)>();
        var corners = new List<ushort>();
        var currentMaterial = -1;
        foreach (var face in XbxGeometryWriter.EnumerateTriangleIndices(mesh))
        {
            if (ModelDocumentGeometryAdapter.IsDegenerate(mesh.Vertices[face.I0].Position,
                    mesh.Vertices[face.I1].Position, mesh.Vertices[face.I2].Position))
            {
                continue;
            }

            var index = assignments[face];
            if (currentMaterial != index)
            {
                Flush();
                currentMaterial = index;
            }
            corners.Add((ushort)face.I0);
            corners.Add((ushort)face.I1);
            corners.Add((ushort)face.I2);
        }
        Flush();
        return result;

        void Flush()
        {
            if (corners.Count == 0)
            {
                return;
            }

            result.Add((new XbxMesh
            {
                Vertices = mesh.Vertices,
                ExtraTexCoords = mesh.ExtraTexCoords,
                FaceIndices = corners.ToArray(),
                MaterialChecksum = mesh.MaterialChecksum,
                IsPreTriangulated = true
            }, currentMaterial));
            corners.Clear();
        }
    }
}
