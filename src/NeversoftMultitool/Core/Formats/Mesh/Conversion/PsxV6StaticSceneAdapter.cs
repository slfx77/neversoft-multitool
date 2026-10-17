// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Admits only opaque, untextured, rigid and explicitly source-unlit PSX v6 scenes.</summary>
/// <remarks>
/// The existing adapter owns structural copying and validation. This profile does not lower source effects,
/// infer lighting from portable materials, or discard unused resources to manufacture eligibility. Retained
/// textures, nonneutral materials and unsupported source state keep the original compatibility path available.
/// </remarks>
internal static class PsxV6StaticSceneAdapter
{
    /// <summary>Copies an already emitted document only when its complete retained domains fit the static profile.</summary>
    /// <param name="source">The original parser output, borrowed without mutation or additional source reads.</param>
    /// <param name="identity">The caller's exact source identity, preserved without filename inference.</param>
    /// <param name="scene">An independently owned admitted scene, or null after a capability refusal.</param>
    /// <param name="unsupportedReason">An explicit capability reason, or null after successful admission.</param>
    /// <param name="cancellationToken">Cancels source inspection, structural copying and final validation.</param>
    /// <returns>True only for the complete static, untextured and source-unlit profile.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="InvalidDataException">A mapped geometry or numeric domain is malformed.</exception>
    /// <exception cref="OperationCanceledException">Admission was canceled; no partial scene is published.</exception>
    internal static bool TryAdaptForNativePreview(ModelDocument source, string? identity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        scene = null;
        unsupportedReason = UnsupportedReason(source, cancellationToken);
        if (unsupportedReason is not null)
        {
            return false;
        }
        if (!PsxV6SceneAdapter.TryAdapt(source, identity, out var candidate, out unsupportedReason, cancellationToken))
        {
            return false;
        }
        ValidateScene(candidate, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        scene = candidate;
        return true;
    }

    /// <summary>Checks the exact immutable descriptor again before an application-owned native route accepts it.</summary>
    /// <param name="scene">The complete retained scene; names and portable Unlit flags do not establish source lighting.</param>
    /// <param name="cancellationToken">Cancels provenance, capability and strict geometry validation.</param>
    /// <exception cref="ArgumentNullException">The scene is null.</exception>
    /// <exception cref="InvalidDataException">A source declaration is malformed or outside this native profile.</exception>
    /// <exception cref="OperationCanceledException">Validation was canceled.</exception>
    /// <remarks>Retaining source attributes does not relax existing color, normal, transform or index checks.</remarks>
    internal static void ValidateScene(SharedModelDocument scene, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scene);
        cancellationToken.ThrowIfCancellationRequested();
        if (!HasV6Classification(scene))
        {
            throw new InvalidDataException("The static PSX route requires the explicit PSX v6 adapter classification.");
        }
        if (scene.Images.Count != 0 || scene.Samplers.Count != 0 || scene.Skins.Count != 0 ||
            scene.Animations.Count != 0 || scene.NativeStates.Count != 0 || scene.LayerSets.Count != 0 ||
            scene.Palettes.Count != 0 || scene.Cameras.Count != 0 || scene.ReflectedFaces is not null ||
            scene.Units is not null || scene.SourceBasis is not null || scene.Meshes.Count == 0 || scene.Nodes.Count == 0)
        {
            throw new InvalidDataException("The static PSX route does not admit textures, skins, animation or additional source presentation state.");
        }
        foreach (var material in scene.Materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsPlainMaterial(material))
            {
                throw new InvalidDataException("The static PSX route requires neutral-white, opaque, unlit materials without textures or effects.");
            }
        }
        foreach (var node in scene.Nodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node.SkinIndex is not null || node.RigidSkinBinding is not null || node.CameraIndex is not null ||
                node.Presentation is not null || node.Billboard is not null || node.MorphWeights is not null ||
                node.Granny2Transform is not null || node.LocalLinearTrs is not null ||
                node.WorldComposition != SceneWorldComposition.Standard)
            {
                throw new InvalidDataException("The static PSX route requires ordinary rigid node transforms without additional presentation.");
            }
        }
        foreach (var mesh in scene.Meshes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mesh.MorphWeights is not null || mesh.Primitives.Count == 0)
            {
                throw new InvalidDataException("The static PSX route requires nonempty rigid meshes without morph weights.");
            }
            foreach (var primitive in mesh.Primitives)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (primitive.MaterialIndex is not { } material || (uint)material >= (uint)scene.Materials.Count ||
                    primitive.SkinInfluences is not null || primitive.MorphTargets.Count != 0 ||
                    primitive.Tangents is not null || primitive.AdditionalTextureCoordinates.Count != 0 ||
                    primitive.Faces is not null || primitive.PointIndices is not null ||
                    primitive.PrimaryColorAttributeIndex is not null || primitive.Purpose != ScenePrimitivePurpose.Render ||
                    primitive.NormalMode != SceneNormalMode.Vertex || primitive.Vertices.Count == 0 ||
                    primitive.Indices.Count == 0 || primitive.Attributes.Count != 1)
                {
                    throw new InvalidDataException("The static PSX route requires explicitly material-bound ordinary triangles with one source lighting stream.");
                }
                var lighting = primitive.Attributes[0];
                if (lighting.Semantic != PsxV6SceneAdapter.DynamicLightingSemantic ||
                    lighting.Domain != SceneAttributeDomain.Vertex || lighting.ComponentType != SceneAttributeComponentType.UInt8 ||
                    lighting.Components != 1 || lighting.Normalized || lighting.ByteStride != 1 ||
                    lighting.Count != primitive.Vertices.Count || lighting.ColorSpace != SceneColorSpace.Unknown ||
                    lighting.ColorSpaceProvenance != SceneValueProvenance.Unknown || lighting.ColorSpaceEvidence is not null)
                {
                    throw new InvalidDataException("The static PSX route requires a complete, nonnormalized scalar UInt8 source lighting domain.");
                }
                for (var corner = 0; corner < lighting.Count; corner++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (lighting.GetTupleBytes(corner)[0] != 0 || !IsOpaqueColor(primitive.Vertices[corner].Color))
                    {
                        throw new InvalidDataException("Every static PSX corner must be explicitly source-unlit with normalized opaque color.");
                    }
                }
            }
        }
        _ = ScenePoseEvaluator.CreateRetainingSourceGeometry(scene, cancellationToken: cancellationToken);
    }

    /// <summary>Refuses source behavior before structural copying, without rewriting any retained domain.</summary>
    /// <param name="source">The existing parser output and native source declarations.</param>
    /// <param name="token">Cancels between source meshes, faces, materials and emitted corners.</param>
    /// <returns>A capability reason, or null when the additional static profile checks pass.</returns>
    private static string? UnsupportedReason(ModelDocument source, CancellationToken token)
    {
        if (source.SourceKind != ModelSourceKind.Psx || source.NativeSource is not PsxNativeSource { File.Version: 6 } native)
        {
            return "Native static PSX preview requires an already emitted PSX v6 document.";
        }
        if (source.Skeletons.Count != 0 || source.Animations.Count != 0)
        {
            return "Skeletons and selected animations retain their existing PSX compatibility presentation.";
        }
        if (source.Textures.Count != 0 || native.File.TextureHashes.Length != 0)
        {
            return "Textured PSX v6 surfaces and retained texture resources are outside the native static profile.";
        }
        if (native.File.HasStitchedReferences || native.File.ColourPulses.Count != 0)
        {
            return "Stitched source references and color pulses require their existing PSX presentation.";
        }
        foreach (var mesh in native.File.Meshes)
        {
            token.ThrowIfCancellationRequested();
            if (mesh.StitchFailureCount != 0)
            {
                return "Source sprites and stitched references require their existing PSX presentation.";
            }
            foreach (var vertex in mesh.Vertices)
            {
                token.ThrowIfCancellationRequested();
                if (vertex.IsSpriteVertex || PsxMeshSemantics.IsExactStitchedReference(vertex.Type))
                {
                    return "Source sprites and stitched references require their existing PSX presentation.";
                }
            }
            foreach (var face in mesh.Faces.Concat(mesh.InvisibleFaces))
            {
                token.ThrowIfCancellationRequested();
                if (face.IsTextured || (face.Flags & PsxFaceFlags.TexturePayload) != 0 || face.IsSemiTransparent ||
                    (face.Flags & PsxFaceFlags.SemiTransparent) != 0 || face.TextureWibble is not null)
                {
                    return "Source textures, face semi-transparency and surface wibbles require their existing PSX presentation.";
                }
            }
        }
        foreach (var material in source.Materials)
        {
            token.ThrowIfCancellationRequested();
            if (material.BaseColor != Vector4.One || material.AlphaMode != ModelAlphaMode.Opaque ||
                !material.Unlit || material.TextureIndex is not null)
            {
                return "Native static PSX preview requires neutral-white, opaque, unlit materials without textures.";
            }
        }
        foreach (var mesh in source.Meshes)
        {
            token.ThrowIfCancellationRequested();
            foreach (var primitive in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                if (primitive.Skin is not null || (uint)primitive.MaterialIndex >= (uint)source.Materials.Count ||
                    primitive.Vertices.Length == 0 || primitive.Indices.Length == 0)
                {
                    return "Native static PSX preview requires nonempty rigid geometry with explicit material references.";
                }
                foreach (var vertex in primitive.Vertices)
                {
                    token.ThrowIfCancellationRequested();
                    if (vertex.PsxDynamicLighting != false)
                    {
                        return "Every emitted PSX v6 corner must be explicitly attributed as source-unlit; unknown and dynamic modes retain compatibility.";
                    }
                    if (!IsOpaqueColor(vertex.Color))
                    {
                        return "Native static PSX preview requires finite normalized RGB and alpha exactly one on every corner.";
                    }
                }
            }
        }
        return null;
    }

    /// <summary>Checks the structural adapter's explicit classification instead of inferring it from labels or materials.</summary>
    /// <param name="scene">The descriptor whose source declaration must accompany its typed lighting domain.</param>
    /// <returns>True only for the current PSX v6 structural adapter metadata.</returns>
    private static bool HasV6Classification(SharedModelDocument scene)
    {
        if (scene.SourceFormat != "PSX" || scene.ExtrasJson is null)
        {
            return false;
        }
        using var extras = JsonDocument.Parse(scene.ExtrasJson);
        return extras.RootElement.TryGetProperty("neversoftPsxV6", out var marker) && marker.ValueKind == JsonValueKind.Object &&
            marker.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number &&
            version.TryGetInt32(out var schema) && schema == 1 &&
            marker.TryGetProperty("sourceVersion", out var sourceVersion) && sourceVersion.ValueKind == JsonValueKind.Number &&
            sourceVersion.TryGetInt32(out var revision) && revision == 6 &&
            marker.TryGetProperty("surfacePolicy", out var surface) && surface.ValueKind == JsonValueKind.String &&
            surface.GetString() == "prepared-portable-surface" &&
            marker.TryGetProperty("animationPolicy", out var animation) && animation.ValueKind == JsonValueKind.String &&
            animation.GetString() == "emitted-local-channels-in-seconds";
    }

    /// <summary>Checks the exact portable material defaults consumed by this untextured route.</summary>
    /// <param name="material">The unchanged immutable surface, including any otherwise inactive effect declarations.</param>
    /// <returns>True only for a neutral-white, opaque, unlit surface without additional material behavior.</returns>
    /// <remarks>Constant patterns enforce exact admission declarations; approximate defaults are outside this profile.</remarks>
    private static bool IsPlainMaterial(SceneMaterial material) =>
        material.BaseColor == Vector4.One && material.AlphaMode == SceneAlphaMode.Opaque && material.Unlit &&
        material.Texture is null && material.Source is null && material.RenderState is null && !material.HasLightingMaps &&
        material.LightingModel == SceneLightingModel.Lambert && material.NormalScale is 1f &&
        material.MetallicFactor is 0f && material.RoughnessFactor is 1f && material.IndexOfRefraction is 1.5f &&
        material.TransmissionFactor is 0f && !material.HasClearcoat && material.SpecularFactor is 1f &&
        material.SpecularColorFactor == Vector3.One && material.OcclusionStrength is 1f &&
        material.EmissiveFactor == Vector3.Zero && material.EmissiveStrength is 1f;

    /// <summary>Checks exact opaque alpha and finite unit-range portable RGB without clamping.</summary>
    /// <param name="color">The original emitted or shared corner color.</param>
    /// <returns>True only when the corner needs no normalization or alpha interpretation.</returns>
    /// <remarks>The alpha constant pattern requires the exact opaque admission declaration.</remarks>
    private static bool IsOpaqueColor(Vector4 color) =>
        float.IsFinite(color.X) && float.IsFinite(color.Y) && float.IsFinite(color.Z) &&
        color.X is >= 0 and <= 1 && color.Y is >= 0 and <= 1 && color.Z is >= 0 and <= 1 && color.W is 1f;
}
