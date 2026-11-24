// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Shows the GBA collision surface and selected layers when the cartridge supplies the artwork registration.</summary>
internal static class GbaLevelSceneAdapter
{
    internal static bool TryAdapt(ModelDocument document, string identity, [NotNullWhen(true)] out SharedModelDocument? scene,
        out string? reason, CancellationToken token, IReadOnlyList<SceneNativeState>? nativeStates = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        token.ThrowIfCancellationRequested();
        scene = null;
        reason = null;
        // Match the exact cartridge registration used by the geometry writer for its UVs.
        if (document.SourceKind != ModelSourceKind.GbaLevel ||
            document.NativeSource is not GbaLevelNativeSource { StoredArtOrigin: not null } ||
            document.Scenes.Count != 1 || document.Meshes.Count == 0 || document.Meshes.Count != document.Nodes.Count ||
            document.Animations.Count != 0 || document.Skeletons.Count != 0 ||
            document.PerspectiveCameras.Count != 0 || document.NativeMetadata.Count != 0)
        {
            reason = "A GBA collision surface registered to the cartridge's stored artwork origin is required.";
            return false;
        }
        if (document.Textures.Count != 1 || document.Textures[0] is not
            { PngBytes.Length: > 0, WrapU: ModelTextureWrap.ClampToEdge, WrapV: ModelTextureWrap.ClampToEdge, NativePspMipLevels: null } ||
            document.Materials.Count is < 1 or > 2 || document.Materials.Count(m => m.TextureIndex == 0) != 1 ||
            document.Materials.Any(m => !m.Unlit || m.AlphaMode != ModelAlphaMode.Opaque ||
                m.TextureIndex is not (null or 0) || m.NativeMetadata.Count != 0))
        {
            reason = "The level requires its original clamped artwork and opaque, unlit surfaces.";
            return false;
        }

        var meshes = new List<SceneMesh>(document.Meshes.Count);
        var nodes = new List<SceneNode>(document.Nodes.Count);
        foreach (var root in document.Scenes[0].RootNodeIndices)
        {
            token.ThrowIfCancellationRequested();
            if ((uint)root >= document.Nodes.Count || document.Nodes[root] is not
                { MeshIndex: { } meshIndex, ChildNodeIndices.Count: 0, NativeMetadata.Count: 0 } node ||
                (uint)meshIndex >= document.Meshes.Count)
            {
                reason = "The level requires independently placed surface and overlay meshes.";
                return false;
            }
            var mesh = document.Meshes[meshIndex];
            if (mesh.NativeMetadata.Count != 0 || mesh.Primitives.Count == 0 ||
                mesh.Primitives.Any(p => p.Topology != ModelPrimitiveTopology.Triangles ||
                    p.Skin is not null || p.MorphTargets is { Count: > 0 } || p.NativeMetadata.Count != 0))
            {
                reason = "The level contains geometry beyond its prepared static triangles.";
                return false;
            }
            var primitives = mesh.Primitives.Select((p, i) => new ScenePrimitive(p.Name,
                NeutralSceneCopy.Vertices(p, i, null, token), p.Indices, p.MaterialIndex));
            nodes.Add(new SceneNode(node.Name, node.Transform, meshIndex: meshes.Count));
            meshes.Add(new SceneMesh(mesh.Name, primitives));
        }
        if (meshes.Count == 0)
        {
            reason = "The level has no visible playing surface.";
            return false;
        }
        var materials = document.Materials.Select(m => new SceneMaterial(m.Name, m.BaseColor,
            m.TextureIndex is { } image ? new SceneTextureBinding(image, image) : null,
            SceneAlphaMode.Opaque, m.AlphaCutoff, m.DoubleSided, unlit: true));
        var (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(document, true, token);
        var candidate = new SharedModelDocument("GBA", document.Name,
            [new SceneDefinition(document.Scenes[0].Name, Enumerable.Range(0, nodes.Count))],
            nodes, meshes, materials, images, samplers, sourceIdentity: identity, nativeStates: nativeStates);
        SceneValidation.Validate(candidate, token);
        token.ThrowIfCancellationRequested();
        scene = candidate;
        return true;
    }
}
