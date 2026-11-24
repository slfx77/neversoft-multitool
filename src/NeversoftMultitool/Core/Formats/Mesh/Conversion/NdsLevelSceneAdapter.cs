// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Native inspection of a composed, cartridge-named DS level and its authored sky.</summary>
internal static class NdsLevelSceneAdapter
{
    internal static bool TryAdapt(ModelDocument document, string identity, [NotNullWhen(true)] out SharedModelDocument? scene,
        out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        token.ThrowIfCancellationRequested();
        scene = null;
        reason = null;
        if (document.SourceKind != ModelSourceKind.NdsLevel || document.NativeSource is not NdsLevelNativeSource source ||
            !document.NativeMetadata.OfType<NdsLevelCompositionMetadata>().Any(meta => meta.SetId == source.SetId) ||
            document.NativeMetadata.Any(meta => meta is not (NdsLevelCompositionMetadata or CollisionOverlayRenderMetadata or NdsCollisionOverlayRenderMetadata)) ||
            document.Meshes.Count == 0 || document.Skeletons.Count != 0 || document.Animations.Count != 0 ||
            document.PerspectiveCameras.Count != 0)
        {
            reason = "A static Nintendo DS level composed from one named cartridge set is required.";
            return false;
        }

        bool hasOverlay = document.NativeMetadata.OfType<NdsCollisionOverlayRenderMetadata>().Any();
        var meshes = new List<SceneMesh>(document.Meshes.Count);
        var skyMeshes = new HashSet<int>();
        foreach (var mesh in document.Meshes)
        {
            token.ThrowIfCancellationRequested();
            if (mesh.NativeMetadata.Count != 0 || mesh.Primitives.Count == 0)
            {
                reason = "The DS level contains an unsupported mesh declaration.";
                return false;
            }
            var primitives = new List<ScenePrimitive>(mesh.Primitives.Count);
            bool? sky = null;
            foreach (var p in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                var isSky = p.NativeMetadata is [PsxSkyRenderMetadata { LayerIndex: 0, SkyColor: null }];
                if (p.Skin is not null || p.MorphTargets is { Count: > 0 } || p.SecondaryTexCoords is not null ||
                    p.Topology != ModelPrimitiveTopology.Triangles || !isSky && p.NativeMetadata.Count != 0 ||
                    sky.HasValue && sky.Value != isSky || (uint)p.MaterialIndex >= document.Materials.Count)
                {
                    reason = "The DS level contains unsupported geometry or a mixed sky layer.";
                    return false;
                }
                sky = isSky;
                var material = document.Materials[p.MaterialIndex];
                var indices = p.Indices;
                if (source.Surfaces.TryGetValue(p.MaterialIndex, out var surface))
                {
                    reason = UnsupportedSurface(surface, material);
                    if (reason is not null) return false;
                    // GX back-only submits the same authored triangles with opposite culling.
                    if ((surface.Material.PolygonAttr >> 6 & 3) == 1)
                    {
                        indices = (int[])indices.Clone();
                        for (var i = 0; i + 2 < indices.Length; i += 3)
                            (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
                    }
                }
                else if (!hasOverlay || isSky || material.TextureIndex is not null || material.AlphaMode != ModelAlphaMode.Blend)
                {
                    reason = "The DS surface has no corresponding GX draw or collision overlay.";
                    return false;
                }
                primitives.Add(new ScenePrimitive(p.Name, NeutralSceneCopy.Vertices(p, primitives.Count, null, token),
                    indices, p.MaterialIndex));
            }
            if (sky == true) skyMeshes.Add(meshes.Count);
            meshes.Add(new SceneMesh(mesh.Name, primitives));
        }

        var materials = new List<SceneMaterial>(document.Materials.Count);
        foreach (var material in document.Materials)
        {
            token.ThrowIfCancellationRequested();
            if (!material.Unlit || material.NativeMetadata.Count > 0 ||
                material.TextureIndex is { } image && ((uint)image >= document.Textures.Count ||
                    document.Textures[image] is not { NearestFilter: true, PngBytes.Length: > 0 }))
            {
                reason = "The DS level requires an unsupported material or sampler.";
                return false;
            }
            var alpha = material.AlphaMode switch
            {
                ModelAlphaMode.Opaque => SceneAlphaMode.Opaque,
                ModelAlphaMode.Mask => SceneAlphaMode.Mask,
                ModelAlphaMode.Blend => SceneAlphaMode.Blend,
                _ => throw new InvalidDataException("Unknown Nintendo DS level alpha mode.")
            };
            materials.Add(new SceneMaterial(material.Name, material.BaseColor,
                material.TextureIndex is { } index ? new SceneTextureBinding(index, index) : null,
                alpha, material.AlphaCutoff, material.DoubleSided, unlit: true));
        }
        var nodes = new List<SceneNode>(document.Nodes.Count);
        foreach (var node in document.Nodes)
        {
            token.ThrowIfCancellationRequested();
            if (node.NativeMetadata.Count != 0)
            {
                reason = "The DS level contains an unsupported placement.";
                return false;
            }
            nodes.Add(new SceneNode(node.Name, node.Transform, node.ChildNodeIndices, node.MeshIndex,
                presentation: node.MeshIndex is { } mesh && skyMeshes.Contains(mesh) ? new SceneNodePresentation(isSky: true) : null));
        }
        var (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(document, true, token);
        var candidate = new SharedModelDocument("NDS", document.Name, NeutralSceneCopy.Scenes(document),
            nodes, meshes, materials, images, samplers, sourceIdentity: identity);
        SceneValidation.ValidateStructure(candidate, token);
        scene = candidate;
        return true;
    }

    private static string? UnsupportedSurface(NdsLevelSurface surface, RenderMaterial material)
    {
        var state = surface.Material;
        if (state.HasTexture && material.TextureIndex is null)
            return $"DS surface '{material.Name}' requires an unresolved texture bank entry.";
        if (surface.UsesUnresolvedVertexState)
            return $"DS surface '{material.Name}' requires GX lighting or generated texture coordinates.";
        if (state.Alpha == 0 || (state.PolygonAttr >> 4 & 3) != 0 || (state.PolygonAttr >> 6 & 3) == 0)
            return $"DS surface '{material.Name}' requires unsupported GX polygon state 0x{state.PolygonAttr:X8}.";
        return null;
    }
}
