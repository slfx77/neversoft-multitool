// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.N64;
using Slfx77.Multitool.Core.Models;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Transfers a prepared rigid Nintendo 64 model to the shared renderer.</summary>
internal static class N64StaticSceneAdapter
{
    internal const string SourceFormat = "Nintendo 64";

    internal static bool TryAdapt(ModelDocument document, string sourceIdentity,
        [NotNullWhen(true)] out SharedDocument? scene, out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        token.ThrowIfCancellationRequested();
        scene = null;
        if (document.SourceKind != ModelSourceKind.N64Model || document.NativeSource is not N64ModelNativeSource ||
            document.NativeMetadata is not [N64ModelRenderMetadata { GeometryDecoded: true, RenderBankId: { } bank }] ||
            document.Animations.Count > 0 || document.PerspectiveCameras.Count > 0 || document.VisibilityGroups.Count > 0)
        {
            reason = "Native Nintendo 64 preview requires a prepared rigid model with its original render bank.";
            return false;
        }

        var materials = new List<SceneMaterial>(document.Materials.Count);
        foreach (var material in document.Materials)
        {
            token.ThrowIfCancellationRequested();
            if (!material.Unlit || material.NativeMetadata.Count != 0 ||
                material.AlphaMode == ModelAlphaMode.Blend && HasLegacyBlendEquation(material.Name) ||
                material.TextureIndex is { } index && (uint)index >= (uint)document.Textures.Count)
            {
                reason = "This Nintendo 64 model uses a material outside the native preview path.";
                return false;
            }
            SceneTextureBinding? binding = material.TextureIndex is { } image ? new SceneTextureBinding(image, image) : null;
            materials.Add(new SceneMaterial(material.Name, material.BaseColor, binding,
                NeutralSceneCopy.Alpha(material.AlphaMode), material.AlphaCutoff, material.DoubleSided, unlit: true));
        }

        var meshes = new List<SceneMesh>(document.Meshes.Count);
        var separation = new Vector3[document.Meshes.Count];
        var orderedMaterials = new Dictionary<(int Material, int DrawIndex), int>();
        foreach (var mesh in document.Meshes)
        {
            token.ThrowIfCancellationRequested();
            if (mesh.NativeMetadata.Count > 0 || mesh.Primitives.Count == 0)
            {
                reason = "This Nintendo 64 model has mesh-level rendering state outside the native preview path.";
                return false;
            }
            var primitives = new List<ScenePrimitive>(mesh.Primitives.Count);
            MeshDrawOrderMetadata? drawOrder = null;
            var hasUnorderedPrimitives = false;
            foreach (var primitive in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                if (primitive.Topology != ModelPrimitiveTopology.Triangles || primitive.Indices.Length == 0 ||
                    primitive.Skin is not null || primitive.MorphTargets is { Count: > 0 } ||
                    primitive.SecondaryTexCoords is not null ||
                    primitive.Vertices.Any(vertex => vertex.PsxPacketColor is not null ||
                        vertex.PsxPrimitiveFlags != Vector3.Zero || vertex.TextureWibble is not null ||
                        vertex.ColourPulseChannel != 0))
                {
                    reason = "This Nintendo 64 model has draw state or deformation outside the native preview path.";
                    return false;
                }
                if (primitive.NativeMetadata.Count == 0)
                {
                    hasUnorderedPrimitives = true;
                    continue;
                }
                if (primitive.NativeMetadata is not [MeshDrawOrderMetadata { DrawIndex: >= 0 } order] ||
                    drawOrder is not null && drawOrder != order || !float.IsFinite(order.BlendOffsetX) ||
                    !float.IsFinite(order.BlendOffsetY) || !float.IsFinite(order.BlendOffsetZ))
                {
                    reason = "This Nintendo 64 mesh cannot be drawn with a single decal placement and rank.";
                    return false;
                }
                drawOrder = order;
            }
            if (drawOrder is not null)
            {
                if (hasUnorderedPrimitives)
                {
                    reason = "This Nintendo 64 mesh combines ordered decals and ordinary geometry.";
                    return false;
                }
                separation[meshes.Count] = new Vector3(drawOrder.BlendOffsetX, drawOrder.BlendOffsetY, drawOrder.BlendOffsetZ);
            }
            foreach (var primitive in mesh.Primitives)
            {
                int? materialIndex = primitive.MaterialIndex < 0 ? null : primitive.MaterialIndex;
                if (drawOrder is not null)
                {
                    if (materialIndex is not { } original || (uint)original >= (uint)document.Materials.Count ||
                        materials[original].AlphaMode == SceneAlphaMode.Blend)
                    {
                        reason = "Native Nintendo 64 decal ordering requires an opaque or masked material.";
                        return false;
                    }
                    materialIndex = GetOrderedMaterial(materials, orderedMaterials, original, drawOrder.DrawIndex);
                }
                primitives.Add(new ScenePrimitive(primitive.Name, NeutralSceneCopy.Vertices(primitive, 0, null, token),
                    primitive.Indices, materialIndex));
            }
            meshes.Add(new SceneMesh(mesh.Name, primitives));
        }

        if (document.Nodes.Any(node => node.NativeMetadata.Count != 0) ||
            document.Textures.Any(texture => texture.PngBytes is not { Length: > 0 } || texture.NativePspMipLevels is not null))
        {
            reason = "This Nintendo 64 model has node or texture state outside the native preview path.";
            return false;
        }

        // Keep source corners in place. The prepared decal separation is local to the mesh,
        // and applies before its node transform, just as it does in the portable preview.
        var nodes = document.Nodes.Select(node => new SceneNode(node.Name,
            node.MeshIndex is { } index ? Matrix4x4.CreateTranslation(separation[index]) * node.Transform : node.Transform,
            node.ChildNodeIndices, node.MeshIndex));
        var (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(document, includeSamplers: true, token);
        var candidate = new SharedDocument(SourceFormat, document.Name, NeutralSceneCopy.Scenes(document), nodes,
            meshes, materials, images, samplers, sourceIdentity: sourceIdentity,
            extrasJson: SceneJson.Serialize(new JsonObject { ["neversoftN64RenderBank"] = bank }));
        if (orderedMaterials.Count > 0)
        {
            _ = ScenePoseEvaluator.CreateRetainingSourceMaterials(candidate, token);
        }
        else
        {
            SceneValidation.Validate(candidate, token);
        }
        token.ThrowIfCancellationRequested();
        scene = candidate;
        reason = null;
        return true;
    }

    private static int GetOrderedMaterial(List<SceneMaterial> materials,
        Dictionary<(int Material, int DrawIndex), int> orderedMaterials, int original, int drawIndex)
    {
        var key = (original, drawIndex);
        if (orderedMaterials.TryGetValue(key, out var index))
        {
            return index;
        }

        var source = materials[original];
        index = materials.Count;
        materials.Add(new SceneMaterial(source.Name, source.BaseColor, source.Texture, source.AlphaMode,
            source.AlphaCutoff, source.DoubleSided, source.Unlit)
        {
            RenderState = new SceneRenderState(drawOrder: new SceneDrawOrder(drawIndex))
        });
        orderedMaterials.Add(key, index);
        return index;
    }

    private static bool HasLegacyBlendEquation(string materialName)
    {
        const string doubleSided = "__2sided";
        var tag = materialName.EndsWith(doubleSided, StringComparison.Ordinal)
            ? materialName.AsSpan()[..^doubleSided.Length] : materialName.AsSpan();
        return tag.EndsWith("__st1", StringComparison.Ordinal) || tag.EndsWith("__st2", StringComparison.Ordinal) ||
               tag.EndsWith("__st3", StringComparison.Ordinal);
    }
}
