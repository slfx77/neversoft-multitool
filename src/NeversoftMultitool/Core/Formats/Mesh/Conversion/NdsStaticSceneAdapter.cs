// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Copies static GX triangles and their resolved texture, culling and vertex-colour state.</summary>
internal static class NdsStaticSceneAdapter
{
    internal const string SkaterSourceFormat = "NDS Skater";

    internal static bool TryAdaptSkater(ModelDocument document, string identity, [NotNullWhen(true)] out SharedModelDocument? scene,
        out string? reason, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (document.NativeSource is not NdsSkaterNativeSource skater || document.Meshes.Count == 0 ||
            document.Skeletons.Count != 0 || document.Animations.Count != 0 || document.PerspectiveCameras.Count != 0 ||
            document.NativeMetadata.Count != 0)
        {
            scene = null;
            reason = "A sampled American Sk8land skater selection is required.";
            return false;
        }
        return TryAdapt(document, identity, skater.Surfaces, true, false, out scene, out reason, token, skater.SelectionClip);
    }

    internal static bool TryAdapt(ModelDocument document, string identity, IReadOnlyDictionary<int, NdsLevelSurface> surfaces,
        bool skater, bool hasOverlay, [NotNullWhen(true)] out SharedModelDocument? scene, out string? reason,
        CancellationToken token, NdsSkaterSelectionClip? skaterClip = null)
    {
        scene = null;
        reason = null;
        var meshes = new List<SceneMesh>(document.Meshes.Count);
        var skyMeshes = new HashSet<int>();
        foreach (var mesh in document.Meshes)
        {
            token.ThrowIfCancellationRequested();
            if (mesh.NativeMetadata.Count != 0 || mesh.Primitives.Count == 0)
            {
                reason = "The DS model contains an unsupported mesh declaration.";
                return false;
            }
            var primitives = new List<ScenePrimitive>(mesh.Primitives.Count);
            bool? sky = null;
            foreach (var p in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                var isSky = !skater && p.NativeMetadata is [PsxSkyRenderMetadata { LayerIndex: 0, SkyColor: null }];
                if (p.Skin is not null || p.MorphTargets is { Count: > 0 } || p.SecondaryTexCoords is not null ||
                    p.Topology != ModelPrimitiveTopology.Triangles || !isSky && p.NativeMetadata.Count != 0 ||
                    sky.HasValue && sky.Value != isSky || (uint)p.MaterialIndex >= document.Materials.Count)
                {
                    reason = "The DS model contains unsupported geometry or a mixed sky layer.";
                    return false;
                }
                sky = isSky;
                var material = document.Materials[p.MaterialIndex];
                var indices = p.Indices;
                var vertices = NeutralSceneCopy.Vertices(p, primitives.Count, null, token);
                if (surfaces.TryGetValue(p.MaterialIndex, out var surface))
                {
                    var boardToon = skater && (surface.Material.PolygonAttr >> 4 & 3) == 2 &&
                                    p.Name.StartsWith("board_", StringComparison.Ordinal);
                    reason = UnsupportedSurface(surface, material, boardToon);
                    if (reason is not null) return false;
                    // GX back-only submits the same authored triangles with opposite culling.
                    if ((surface.Material.PolygonAttr >> 6 & 3) == 1)
                    {
                        indices = (int[])indices.Clone();
                        for (var i = 0; i + 2 < indices.Length; i += 3)
                            (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
                    }
                    if (boardToon && skaterClip?.UsesFragmentToon(meshes.Count) != true)
                    {
                        var shaded = vertices.Select(ApplySelectionToon).ToArray();
                        // Per-pixel lookup equals one constant vertex shade only when each triangle lies
                        // wholly within one ramp band. All retail selection-pose decks have this property.
                        for (var i = 0; i < indices.Length; i += 3)
                        {
                            var shade = shaded[indices[i]].Color.X;
                            if (shade == shaded[indices[i + 1]].Color.X && shade == shaded[indices[i + 2]].Color.X) continue;
                            reason = "The DS deck needs per-pixel toon shading across a ramp boundary.";
                            return false;
                        }
                        vertices = shaded;
                    }
                }
                else if (!hasOverlay || isSky || material.TextureIndex is not null || material.AlphaMode != ModelAlphaMode.Blend)
                {
                    reason = "The DS surface has no corresponding GX draw or collision overlay.";
                    return false;
                }
                primitives.Add(new ScenePrimitive(p.Name, vertices, indices, p.MaterialIndex)
                {
                    Attributes = NdsPolygonMetadata.VertexOrdinals(p, token)
                });
            }
            if (sky == true) skyMeshes.Add(meshes.Count);
            meshes.Add(new SceneMesh(mesh.Name, primitives));
        }

        var materials = new List<SceneMaterial>(document.Materials.Count);
        for (var materialIndex = 0; materialIndex < document.Materials.Count; materialIndex++)
        {
            token.ThrowIfCancellationRequested();
            var material = document.Materials[materialIndex];
            if ((!skater && !material.Unlit) || material.NativeMetadata.Count > 0 ||
                material.TextureIndex is { } image && ((uint)image >= document.Textures.Count ||
                    document.Textures[image] is not { NearestFilter: true, PngBytes.Length: > 0 }))
            {
                reason = "The DS model requires an unsupported material or sampler.";
                return false;
            }
            var alpha = material.AlphaMode switch
            {
                ModelAlphaMode.Opaque => SceneAlphaMode.Opaque,
                ModelAlphaMode.Mask => SceneAlphaMode.Mask,
                ModelAlphaMode.Blend => SceneAlphaMode.Blend,
                _ => throw new InvalidDataException("Unknown Nintendo DS level alpha mode.")
            };
            var extras = !skater && surfaces.TryGetValue(materialIndex, out var original)
                ? NdsPolygonMetadata.MaterialExtras(original) : null;
            materials.Add(new SceneMaterial(material.Name, material.BaseColor,
                material.TextureIndex is { } index ? new SceneTextureBinding(index, index) : null,
                alpha, material.AlphaCutoff, material.DoubleSided, unlit: material.Unlit, extrasJson: extras));
        }
        var nodes = new List<SceneNode>(document.Nodes.Count);
        foreach (var node in document.Nodes)
        {
            token.ThrowIfCancellationRequested();
            if (node.NativeMetadata.Count != 0)
            {
                reason = "The DS model contains an unsupported placement.";
                return false;
            }
            nodes.Add(new SceneNode(node.Name, node.Transform, node.ChildNodeIndices, node.MeshIndex,
                presentation: node.MeshIndex is { } mesh && skyMeshes.Contains(mesh) ? new SceneNodePresentation(isSky: true) : null));
        }
        var (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(document, true, token);
        var candidate = new SharedModelDocument(skater ? SkaterSourceFormat : "NDS", document.Name, NeutralSceneCopy.Scenes(document),
            nodes, meshes, materials, images, samplers, sourceIdentity: identity);
        SceneValidation.ValidateStructure(candidate, token);
        scene = candidate;
        return true;
    }

    private static SceneVertex ApplySelectionToon(SceneVertex vertex)
    {
        // The retail ARM9 copies 32 RGB555 entries at 0210be60 into the hardware toon table.
        var index = (int)MathF.Round(vertex.Color.X * 31);
        var shade = SelectionToonShade(index) / 31f;
        return vertex with { Color = new Vector4(shade, shade, shade, vertex.Color.W) };
    }

    internal static int SelectionToonShade(int red) => red switch { < 16 => 8, < 28 => 31, _ => 16 };

    private static string? UnsupportedSurface(NdsLevelSurface surface, RenderMaterial material, bool boardToon)
    {
        var state = surface.Material;
        if (state.HasTexture && material.TextureIndex is null)
            return $"DS surface '{material.Name}' requires an unresolved texture bank entry.";
        if (surface.UsesUnresolvedVertexState)
            return $"DS surface '{material.Name}' requires GX lighting or generated texture coordinates.";
        if (state.Alpha == 0 || !boardToon && (state.PolygonAttr >> 4 & 3) != 0 || (state.PolygonAttr >> 6 & 3) == 0)
            return $"DS surface '{material.Name}' requires unsupported GX polygon state 0x{state.PolygonAttr:X8}.";
        return null;
    }
}
