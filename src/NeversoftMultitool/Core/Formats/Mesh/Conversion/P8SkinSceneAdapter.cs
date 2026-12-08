// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Models;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Copies the base diffuse materials of Project 8 PS3 and Xbox 360 skins and Proving Ground PS3 skins for static model inspection.</summary>
/// <remarks>This copies the prepared geometry and original diffuse images, not the original console shader.
/// Normal/specular programs remain in the retained source document. Explicit rigs and actions keep their existing
/// preparation route; this adapter never replaces a requested pose with unbound geometry.</remarks>
internal static class P8SkinSceneAdapter
{
    internal const string Ps3Format = "Project 8 PS3 diffuse preview";
    internal const string XenFormat = "Project 8 Xbox 360 diffuse preview";
    internal const string ProvingGroundPs3Format = "Proving Ground PS3 diffuse preview";

    internal static bool IsDiffusePreview(string format) => format is Ps3Format or XenFormat or ProvingGroundPs3Format;

    /// <summary>Copies an exact parsed skin's prepared static scene without any source/provider reads.</summary>
    /// <param name="document">The source-qualified model, already populated by the normal model parser.</param>
    /// <param name="sourceIdentity">The retained loose path or exact archive occurrence identity.</param>
    /// <param name="scene">An independent complete snapshot, or null on capability refusal.</param>
    /// <param name="reason">The concise capability refusal.</param>
    /// <param name="token">Cancels before publication and during bounded geometry copying.</param>
    /// <returns>Whether the entire static diffuse projection is represented.</returns>
    /// <exception cref="ArgumentNullException">The document is null.</exception>
    /// <exception cref="ArgumentException">The source identity is empty.</exception>
    /// <exception cref="InvalidDataException">The prepared graph or attribute domains are invalid.</exception>
    /// <exception cref="OperationCanceledException">Preparation is canceled.</exception>
    internal static bool TryAdapt(ModelDocument document, string sourceIdentity,
        [NotNullWhen(true)] out SharedDocument? scene, out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        token.ThrowIfCancellationRequested();
        scene = null;
        reason = Admit(document, token);
        if (reason is not null)
        {
            return false;
        }

        var (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(document, true, token);
        var materials = new List<SceneMaterial>(document.Materials.Count);
        foreach (var material in document.Materials)
        {
            token.ThrowIfCancellationRequested();
            SceneTextureBinding? binding = material.TextureIndex is { } image ? new SceneTextureBinding(image, image) : null;
            materials.Add(CreateMaterial(material, binding));
        }
        var meshes = new List<SceneMesh>(document.Meshes.Count);
        foreach (var mesh in document.Meshes)
        {
            token.ThrowIfCancellationRequested();
            var primitives = new List<ScenePrimitive>(mesh.Primitives.Count);
            foreach (var primitive in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                primitives.Add(new ScenePrimitive(primitive.Name,
                    NeutralSceneCopy.Vertices(primitive, primitives.Count, null, token), primitive.Indices,
                    primitive.MaterialIndex, additionalTextureCoordinates: primitive.SecondaryTexCoords is { } uv
                        ? [new SceneTextureCoordinates(uv, token)] : null));
            }
            meshes.Add(new SceneMesh(mesh.Name, primitives));
        }
        var nodes = document.Nodes.Select(static node =>
            new SceneNode(node.Name, node.Transform, node.ChildNodeIndices, node.MeshIndex)).ToArray();
        var source = (XbxSceneNativeSource)document.NativeSource!;
        var format = source.Scene.NativeSkinProfile switch
        {
            XbxNativeSkinProfile.LaterXen => XenFormat,
            XbxNativeSkinProfile.ProvingGroundPs3 => ProvingGroundPs3Format,
            _ => Ps3Format
        };
        var result = new SharedDocument(format, document.Name, NeutralSceneCopy.Scenes(document),
            nodes, meshes, materials, images, samplers, sourceIdentity: sourceIdentity);
        SceneValidation.Validate(result, token);
        scene = result;
        return true;
    }

    /// <summary>Shares the source coverage settings between a loose skin and its posed roster entry.</summary>
    internal static SceneMaterial CreateMaterial(RenderMaterial material, SceneTextureBinding? binding)
    {
        string? extras = null;
        var exactTest = false;
        var cutoff = material.AlphaCutoff;
        if (material.NativeMetadata.Count == 1 && material.NativeMetadata[0] is NextGenSkinAlphaMetadata alpha)
        {
            extras = JsonSerializer.Serialize(alpha.ToDictionary(), NativeRenderMetadataJsonContext.Default.NativeMetadata);
            // The original PS3 SkinShader uses an inclusive hardware alpha test.
            exactTest = alpha.Profile == XbxNativeSkinProfile.LaterPs3 && alpha.AlphaTestEnabled;
            if (alpha.ProvingGroundPreviewCutoff is { } ps3Cutoff)
            {
                cutoff = ps3Cutoff;
                exactTest = true;
            }
            else if (alpha is { Profile: XbxNativeSkinProfile.LaterXen, AlphaTestEnabled: true, CutoffByte: > 0 and < 255 })
            {
                // Project 8 Xbox 360 uses GREATER and computes the reference by multiplying by float32 1/255.
                // The stock inclusive test starts at the next representable alpha.
                cutoff = MathF.BitIncrement(alpha.CutoffByte * (1f / 255f));
                exactTest = true;
            }
        }
        var mode = NeutralSceneCopy.Alpha(material.AlphaMode);
        return new SceneMaterial(material.Name, material.BaseColor, binding, mode,
            cutoff, material.DoubleSided, material.Unlit, extras)
        {
            LightingModel = SceneLightingModel.MetallicRoughness,
            BlendAlphaCutoff = exactTest && mode == SceneAlphaMode.Blend ? cutoff : null,
            MaskEdge = exactTest && mode == SceneAlphaMode.Mask ? SceneMaskEdge.Exact : SceneMaskEdge.Smoothed
        };
    }

    private static string? Admit(ModelDocument document, CancellationToken token)
    {
        if (document.SourceKind != ModelSourceKind.XbxScene || document.NativeSource is not
            XbxSceneNativeSource { Scene.NativeSkinProfile: XbxNativeSkinProfile.LaterPs3 or XbxNativeSkinProfile.LaterXen or XbxNativeSkinProfile.ProvingGroundPs3 } source)
        {
            return "An exact Project 8 or Proving Ground character skin is required.";
        }
        if (document.Skeletons.Count != 0 || document.Animations.Count != 0)
        {
            return "Explicit rigs and animation retain the existing model preview.";
        }
        if (document.Meshes.Count == 0 || document.Nodes.Count == 0 || document.NativeMetadata.Count != 0 ||
            document.PerspectiveCameras.Count != 0 || document.VisibilityGroups.Count != 0 ||
            document.Materials.Count != source.Scene.Materials.Length)
        {
            return "A complete static diffuse model is required.";
        }
        if (document.Nodes.Any(static node => node.NativeMetadata.Count != 0))
        {
            return "Additional model-node behavior retains the existing preview.";
        }
        foreach (var mesh in document.Meshes)
        {
            token.ThrowIfCancellationRequested();
            if (mesh.NativeMetadata.Count != 0 || mesh.Primitives.Count == 0)
            {
                return "Additional mesh behavior retains the existing preview.";
            }
            foreach (var primitive in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                if (primitive.Topology != ModelPrimitiveTopology.Triangles || primitive.Indices.Length == 0 ||
                    primitive.Skin is not null || primitive.MorphTargets is { Count: > 0 } || primitive.NativeMetadata.Count != 0)
                {
                    return "Rigged or animated draws retain the existing model preview.";
                }
                if ((uint)primitive.MaterialIndex >= (uint)document.Materials.Count)
                {
                    return "A character draw has no prepared diffuse material.";
                }
                if (!HasOriginalDiffuse(document, source, primitive.MaterialIndex))
                {
                    return "A character draw requires its resolved original diffuse image.";
                }
                foreach (var vertex in primitive.Vertices)
                {
                    token.ThrowIfCancellationRequested();
                    if (vertex.PsxPacketColor is not null || vertex.PsxDynamicLighting is not null ||
                        vertex.PsxUntexturedBlendRate is not null || vertex.PsxPrimitiveFlags != Vector3.Zero ||
                        vertex.TextureWibble is not null || vertex.ColourPulseChannel != 0)
                    {
                        return "Additional per-corner behavior retains the existing model preview.";
                    }
                }
            }
        }
        return null;
    }

    internal static bool HasOriginalDiffuse(ModelDocument document, XbxSceneNativeSource source, int materialIndex)
    {
        if ((uint)materialIndex >= (uint)source.Scene.Materials.Length ||
            (uint)materialIndex >= (uint)document.Materials.Count)
        {
            return false;
        }
        var material = document.Materials[materialIndex];
        var native = source.Scene.Materials[materialIndex];
        (int? slot, IReadOnlyList<uint>? textures) = source.Scene.NativeSkinProfile switch
        {
            XbxNativeSkinProfile.LaterPs3 or XbxNativeSkinProfile.ProvingGroundPs3 when native.NextGenPs3 is { } ps3 => (ps3.DiffuseTextureIndex, ps3.TextureChecksums),
            XbxNativeSkinProfile.LaterXen when native.NextGenXen is { } xen => (xen.DiffuseTextureIndex, xen.TextureChecksums),
            _ => (null, null)
        };
        return slot is { } index && textures is not null && (uint)index < (uint)textures.Count &&
               native.Passes is [var pass] && pass.TextureChecksum != 0 && textures[index] == pass.TextureChecksum &&
               (material.NativeMetadata.Count == 0 || material.NativeMetadata is [NextGenSkinAlphaMetadata alpha] &&
               alpha.Profile == source.Scene.NativeSkinProfile && alpha.Checksum == native.Checksum) &&
               material.TextureIndex is { } image && (uint)image < (uint)document.Textures.Count &&
               document.Textures[image].NativeChecksum == pass.TextureChecksum &&
               document.Textures[image].PngBytes is { Length: > 0 } &&
               document.Textures[image].NativePspMipLevels is null;
    }
}
