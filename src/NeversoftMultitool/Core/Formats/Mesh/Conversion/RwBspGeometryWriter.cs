using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     RenderWare BSP worlds: atomic-section triangle emission over the shared
///     RW material path. Optional material offsets and name/metadata tags let
///     the THPS3 level loader append its separately-authored sky world without
///     merging either world's TXD/material namespace.
/// </summary>
internal static class RwBspGeometryWriter
{
    public static void PopulateRwBsp(
        ModelDocument document,
        RwBspWorld world,
        MeshNamedTextureResolver? textureProvider,
        int materialStartIndex = 0,
        string? namePrefix = null,
        NativeRenderMetadata? primitiveMetadata = null,
        string? textureNamePrefix = null,
        bool includeUntexturedMaterials = false,
        CancellationToken cancellationToken = default,
        IReadOnlySet<int>? absentSections = null)
    {
        if (materialStartIndex < 0 || materialStartIndex > document.Materials.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(materialStartIndex));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var prefix = namePrefix ?? string.Empty;
        for (var i = 0;
             i < world.Materials.Length && materialStartIndex + i < document.Materials.Count;
             i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RwGeometryWriter.ApplyRwMaterial(
                document,
                document.Materials[materialStartIndex + i],
                world.Materials[i],
                textureProvider,
                true,
                textureNamePrefix);
        }

        var mesh = new ModelMesh { Name = prefix + "level" };
        if (document.NativeSource is RenderWareBspNativeSource { LoadedDraws: { } draws } loaded &&
            ReferenceEquals(loaded.World, world))
        {
            foreach (var bucket in draws)
            {
                var material = bucket.Material.MaterialIndex;
                var writer = new RwBspPrimitiveWriter(mesh, material, materialStartIndex + material, primitiveMetadata,
                    (uint)material < (uint)world.Materials.Length &&
                    RwGeometryWriter.AddsOrSubtracts(world.Materials[material]));
                foreach (var batch in bucket.Batches) writer.AddBatch(batch, cancellationToken);
                writer.Flush();
            }
        }
        else
        {
            AddLegacyGroups(document, mesh, world, textureProvider, materialStartIndex, primitiveMetadata,
                textureNamePrefix, includeUntexturedMaterials, absentSections, cancellationToken);
        }
        ModelDocumentGeometryAdapter.AddMeshNode(document, prefix + "world", mesh);
        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
    }

    private static void AddLegacyGroups(ModelDocument document, ModelMesh mesh, RwBspWorld world,
        MeshNamedTextureResolver? textureProvider, int materialStartIndex, NativeRenderMetadata? primitiveMetadata,
        string? textureNamePrefix, bool includeUntexturedMaterials, IReadOnlySet<int>? absentSections,
        CancellationToken cancellationToken)
    {
        var submittedSectors = new Dictionary<RwBspSection, bool>();
        foreach (var group in EnumerateTriangles(world, absentSections, cancellationToken)
                     .GroupBy(item => item.section.MatListWindowBase + item.tri.MaterialIndex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var localMaterialIndex = group.Key;
            if (localMaterialIndex < 0 || localMaterialIndex >= world.Materials.Length)
            {
                continue;
            }

            var rwMaterial = world.Materials[localMaterialIndex];
            var needsDrawBatch = !includeUntexturedMaterials && string.IsNullOrEmpty(rwMaterial.TextureName);
            if (needsDrawBatch && (!world.HasIndependentMaterialTable || rwMaterial.BspTextureFlag != 0 ||
                rwMaterial.NeversoftMaterial is not { Slot0.Texture: null, Slot1.Texture: null } program ||
                (program.PassHeader2 & 0x80) != 0))
            {
                continue;
            }
            if (rwMaterial.NeversoftMaterial is { } pass && RwBspDrawMaterial.IsHiddenAtLoad(pass.PassHeader2))
            {
                continue;
            }
            if (rwMaterial.TextureName is { Length: > 0 } textureName &&
                RwGeometryWriter.IsRwDevTexture(Path.GetFileNameWithoutExtension(textureName)))
            {
                continue;
            }

            var materialIndex = materialStartIndex + localMaterialIndex;
            if (materialIndex >= document.Materials.Count)
            {
                materialIndex = RwGeometryWriter.AddRwMaterial(
                    document, rwMaterial, textureProvider, true, textureNamePrefix);
            }

            var writer = new RwBspPrimitiveWriter(mesh, localMaterialIndex, materialIndex, primitiveMetadata,
                RwGeometryWriter.AddsOrSubtracts(rwMaterial));
            foreach (var (section, tri) in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (needsDrawBatch)
                {
                    // The PS2 renderer draws these colored faces with texturing off. A collision
                    // triangle on its own does not establish submission to the material queue.
                    if (!submittedSectors.TryGetValue(section, out var submitted))
                    {
                        submitted = section.MatListWindowBase == 0 &&
                            RwBinMeshTopology.TryMap(section, world.Materials.Length, out _, cancellationToken);
                        submittedSectors.Add(section, submitted);
                    }
                    if (!submitted || tri.V0 == tri.V1 || tri.V1 == tri.V2 || tri.V2 == tri.V0) continue;
                }
                writer.AddLegacyTriangle(section, tri);
            }
            writer.Flush();
        }
    }

    private static IEnumerable<(RwBspSection section, RwTriangle tri)> EnumerateTriangles(RwBspWorld world,
        IReadOnlySet<int>? absentSections, CancellationToken token)
    {
        for (var index = 0; index < world.Sections.Length; index++)
        {
            if (absentSections?.Contains(index) == true)
            {
                continue;
            }

            var section = world.Sections[index];
            foreach (var triangle in section.Triangles)
            {
                token.ThrowIfCancellationRequested();
                yield return (section, triangle);
            }
        }
    }

    internal static ModelVertex MakeRwBspVertex(RwBspSection section, int index)
    {
        var position = (uint)index < section.Vertices.Length ? section.Vertices[index] : Vector3.Zero;
        var normal = section.Normals != null && (uint)index < section.Normals.Length
            ? ModelDocumentGeometryAdapter.NormalizeOrDefault(section.Normals[index])
            : Vector3.UnitY;
        var color = section.Colors != null && (uint)index < section.Colors.Length
            ? RwGeometryWriter.ToColor(section.Colors[index])
            : Vector4.One;
        var uv = section.UVs != null && (uint)index < section.UVs.Length ? section.UVs[index] : Vector2.Zero;
        return new ModelVertex(position, normal, color, uv);
    }
}
