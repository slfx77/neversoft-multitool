// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Shows the registered isometric GBA map or the original Downhill Jam polygon course.</summary>
internal static class GbaLevelSceneAdapter
{
    internal static bool TryAdapt(ModelDocument document, string identity, [NotNullWhen(true)] out SharedModelDocument? scene,
        out string? reason, CancellationToken token) =>
        Prepare(document, identity, out scene, out reason, token, null);

    internal static bool TryAdaptForInspection(ModelDocument document, string identity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? reason, CancellationToken token,
        IReadOnlyList<SceneNativeState> nativeStates) =>
        Prepare(document, identity, out scene, out reason, token, nativeStates);

    private static bool Prepare(ModelDocument document, string identity, [NotNullWhen(true)] out SharedModelDocument? scene,
        out string? reason, CancellationToken token, IReadOnlyList<SceneNativeState>? nativeStates)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        token.ThrowIfCancellationRequested();
        scene = null;
        reason = null;
        var polygonCourse = document.NativeSource is GbaDhjCourseNativeSource;
        if (document.SourceKind != ModelSourceKind.GbaLevel ||
            (!polygonCourse && document.NativeSource is not GbaLevelNativeSource { StoredArtOrigin: not null }) ||
            document.Scenes.Count != 1 || document.Meshes.Count == 0 || document.Meshes.Count != document.Nodes.Count ||
            document.Animations.Count != 0 || document.Skeletons.Count != 0 ||
            document.PerspectiveCameras.Count != 0 || document.NativeMetadata.Count != 0)
        {
            reason = "A prepared polygon course or a collision surface registered to its original artwork is required.";
            return false;
        }
        if (polygonCourse)
        {
            if (document.Meshes.Count != 1 || document.Materials.Count == 0 ||
                document.Textures.Any(t => t is not { PngBytes.Length: > 0, NearestFilter: true, WrapU: ModelTextureWrap.Repeat,
                    WrapV: ModelTextureWrap.Repeat, NativePspMipLevels: null }) ||
                document.Materials.Any(m => !ValidCourseMaterial(m, document.Textures.Count)))
            {
                reason = "The polygon course requires its original flat palette fills or nearest-sampled, repeating cutout pages.";
                return false;
            }
        }
        else if (!ValidRegisteredMapMaterials(document))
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
            // Display vertices already include every UV and normal seam. Original cartridge point IDs
            // are useful to inspectors across those seams but are not a GPU vertex attribute.
            var sourcePoints = nativeStates is null ? null : (document.NativeSource as GbaDhjCourseNativeSource)?.Points;
            var primitives = mesh.Primitives.Select((p, i) => new ScenePrimitive(p.Name,
                NeutralSceneCopy.Vertices(p, i, null, token), p.Indices, p.MaterialIndex)
            {
                PointIndices = sourcePoints?[p]
            });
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
            m.AlphaMode == ModelAlphaMode.Mask ? SceneAlphaMode.Mask : SceneAlphaMode.Opaque, m.AlphaCutoff, m.DoubleSided,
            unlit: true, extrasJson: m.NativeMetadata.FirstOrDefault() is GbaDhjCourseMaterialMetadata course ?
                JsonSerializer.Serialize(NativeRenderMetadataJson.ToDictionary(course), NativeRenderMetadataJsonContext.Default.NativeMetadata) : null));
        var (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(document, true, token);
        var candidate = new SharedModelDocument("GBA", document.Name,
            [new SceneDefinition(document.Scenes[0].Name, Enumerable.Range(0, nodes.Count))],
            nodes, meshes, materials, images, samplers, sourceIdentity: identity, nativeStates: nativeStates);
        if (nativeStates is null)
            SceneValidation.Validate(candidate, token);
        else
            SceneValidation.ValidateStructure(candidate, token);
        token.ThrowIfCancellationRequested();
        scene = candidate;
        return true;
    }

    private static bool ValidRegisteredMapMaterials(ModelDocument document)
    {
        if (document.Textures.Count != 1 || document.Textures[0] is not
            {
                PngBytes.Length: > 0, WrapU: ModelTextureWrap.ClampToEdge,
                WrapV: ModelTextureWrap.ClampToEdge, NativePspMipLevels: null
            }
            || document.Materials.Count(material => material.TextureIndex == 0) != 1)
        {
            return false;
        }

        var markers = document.Meshes
            .Where(mesh => mesh.Name.StartsWith(GbaLaterObjectMarkers.MeshPrefix, StringComparison.Ordinal))
            .SelectMany(mesh => mesh.Primitives)
            .Select(primitive => primitive.MaterialIndex)
            .ToHashSet();
        if (markers.Any(index => index < 0 || index >= document.Materials.Count ||
                document.Materials[index] is not { TextureIndex: null, DoubleSided: true }) ||
            document.Materials.Count - markers.Count is < 1 or > 2)
        {
            return false;
        }
        return document.Materials.All(material => material.Unlit && material.AlphaMode == ModelAlphaMode.Opaque &&
            material.TextureIndex is null or 0 && material.NativeMetadata.Count == 0);
    }

    private static bool ValidCourseMaterial(RenderMaterial material, int imageCount) =>
        material.Unlit && material.DoubleSided && material.NativeMetadata is [GbaDhjCourseMaterialMetadata source] &&
        (source.Flat
            ? material.TextureIndex is null && material.AlphaMode == ModelAlphaMode.Opaque
            : material.TextureIndex is { } image && (uint)image < imageCount && material.AlphaMode == ModelAlphaMode.Mask);
}
