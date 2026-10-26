// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text.Json.Nodes;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Prepares the original Xbox texture stages for the separately admitted display-domain draw route.</summary>
internal static class DdmNativeSceneAdapter
{
    /// <summary>Copies source geometry once and retains original decoded texture levels for the native route.</summary>
    internal static bool TryAdapt(ModelDocument source, string identity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        scene = null;
        reason = DdmNeutralSceneAdapter.SourceGeometryUnsupportedReason(source, token);
        if (reason is not null)
        {
            return false;
        }
        reason = BackgroundUnsupportedReason(source, out var skyMesh, out var backdrop);
        if (reason is not null)
        {
            return false;
        }
        var images = new List<SceneImage>();
        var samplers = new List<SceneSampler>();
        var imageIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        var materials = new List<SceneMaterial>();
        foreach (var material in source.Materials)
        {
            token.ThrowIfCancellationRequested();
            var states = material.NativeMetadata.OfType<DdmBlendRenderMetadata>().ToArray();
            if (states.Length != 1 || Unsupported(states[0]) is not null)
            {
                reason = states.Length != 1 ? "The DDM surface has no unique original material declaration." : Unsupported(states[0]);
                return false;
            }
            var state = states[0];
            var texture = state.TextureState;
            var sampler = new SceneSampler(texture?.ClampU == true ? SceneTextureWrap.ClampToEdge : SceneTextureWrap.Repeat,
                texture?.ClampV == true ? SceneTextureWrap.ClampToEdge : SceneTextureWrap.Repeat,
                texture?.LinearMipFilter == true ? SceneTextureFilter.LinearMipmapLinear : SceneTextureFilter.LinearMipmapNearest,
                SceneTextureFilter.Linear);
            var samplerIndex = samplers.IndexOf(sampler);
            if (samplerIndex < 0)
            {
                samplerIndex = samplers.Count;
                samplers.Add(sampler);
            }
            SceneTextureBinding? binding = state.OriginalTextureDds is { } dds
                ? new SceneTextureBinding(AddImage(state.TextureName, dds), samplerIndex) : null;
            string? detailId = null;
            int? detailOffset = null;
            int? detailSamplerOffset = null;
            if (texture?.DetailDds is { } detail)
            {
                detailOffset = AddImage(texture.DetailName!, detail) - binding!.Value.ImageIndex;
                // The original type-4 detail texture Apply sets these independently of the base header flags.
                var detailSampler = new SceneSampler(SceneTextureWrap.Repeat, SceneTextureWrap.Repeat,
                    SceneTextureFilter.LinearMipmapLinear, SceneTextureFilter.Linear);
                var detailSamplerIndex = samplers.IndexOf(detailSampler);
                if (detailSamplerIndex < 0)
                {
                    detailSamplerIndex = samplers.Count;
                    samplers.Add(detailSampler);
                }
                detailSamplerOffset = detailSamplerIndex - samplerIndex;
                detailId = DdmNativeTexture.Identity(detail);
            }
            var mode = state.SourceAlphaMode;
            var extras = SceneJson.Serialize(new JsonObject
            {
                ["ddmNative"] = new JsonObject
                {
                    ["version"] = 1, ["alphaMode"] = (int)mode,
                    ["runtimeProfile"] = "thps2x-normal-startup",
                    ["antialiasOverride"] = ((texture?.Flags ?? 0) & 0x2000u) != 0,
                    ["detailIdentity"] = detailId, ["detailImageOffset"] = detailOffset,
                    ["detailSamplerOffset"] = detailSamplerOffset,
                    ["detailScale"] = texture?.DetailUvScale ?? 1,
                    ["clampU"] = texture?.ClampU ?? false, ["clampV"] = texture?.ClampV ?? false,
                    ["linearMip"] = texture?.LinearMipFilter ?? false,
                    ["sphereX"] = state.LocalSphereCenter.X, ["sphereY"] = state.LocalSphereCenter.Y,
                    ["sphereZ"] = state.LocalSphereCenter.Z, ["sphereRadius"] = state.SourceSphereRadius,
                    ["polygonOffset"] = texture?.HasPolygonOffset ?? false,
                    ["sourceFlags"] = state.Flags, ["psxTextureIndex"] = state.PsxTextureIndex
                }
            });
            var alphaMode = mode switch
            {
                DdmSourceAlphaMode.Cutout => SceneAlphaMode.Mask,
                DdmSourceAlphaMode.AlphaBlend => SceneAlphaMode.Blend,
                DdmSourceAlphaMode.Additive => SceneAlphaMode.Additive,
                _ => SceneAlphaMode.Opaque
            };
            // The application route, not Shared's stock material interpreter, owns the exact retained raster program.
            materials.Add(new SceneMaterial(material.Name, Vector4.One, binding, alphaMode, 149f / 255f,
                (state.Flags & 2) != 0, true, extras));
        }
        var meshes = source.Meshes.Select(mesh => new SceneMesh(mesh.Name,
            mesh.Primitives.Select((primitive, index) => new ScenePrimitive(primitive.Name,
                NeutralSceneCopy.Vertices(primitive, index, null, token), primitive.Indices, primitive.MaterialIndex,
                SceneColorEncoding.UnsignedByteNormalized)))).ToArray();
        scene = new SharedModelDocument("DDM", source.Name, NeutralSceneCopy.Scenes(source),
            source.Nodes.Select(node => new SceneNode(node.Name, skyMesh is not null && node.MeshIndex == skyMesh ? Matrix4x4.Identity : node.Transform,
                node.ChildNodeIndices, node.MeshIndex, backdrop is { } color
                    ? SceneJson.Serialize(new JsonObject { ["ddmBackdrop"] = color }) : null,
                presentation: skyMesh is not null && node.MeshIndex == skyMesh ? new SceneNodePresentation(isSky: true) : null)),
            meshes, materials, images, samplers, sourceIdentity: identity);
        _ = ScenePoseEvaluator.CreateRetainingSourceGeometry(scene, cancellationToken: token);
        return true;

        int AddImage(string name, byte[] bytes)
        {
            var key = DdmNativeTexture.Identity(bytes);
            if (imageIndices.TryGetValue(key, out var existing))
            {
                return existing;
            }
            var index = images.Count;
            images.Add(DdmNativeTexture.Decode(name, bytes, token));
            imageIndices.Add(key, index);
            return index;
        }
    }

    /// <summary>Admits only one complete authored background object, independently of display names.</summary>
    private static string? BackgroundUnsupportedReason(ModelDocument source, out int? skyMesh, out uint? backdrop)
    {
        skyMesh = null;
        backdrop = null;
        var colors = source.NativeMetadata.OfType<PsxSkyBackdropMetadata>().ToArray();
        if (colors.Length > 1 || colors.Any(static value => value.SkyColor > 0xffffff))
            return "The DDM framebuffer-clear declaration is ambiguous or outside RGB24.";
        backdrop = colors.FirstOrDefault()?.SkyColor;
        for (var meshIndex = 0; meshIndex < source.Meshes.Count; meshIndex++)
        {
            var mesh = source.Meshes[meshIndex];
            var tagged = mesh.Primitives.Where(static primitive => primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>().Any()).ToArray();
            if (tagged.Length == 0)
                continue;
            if (skyMesh is not null || tagged.Length != mesh.Primitives.Count)
                return "The native DDM background requires one complete authored layer.";
            foreach (var primitive in tagged)
            {
                var declarations = primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>().ToArray();
                if (declarations.Length != 1 || declarations[0].LayerIndex != 0 ||
                    declarations[0].SkyColor is { } color && (color > 0xffffff || backdrop != color))
                    return "The DDM background rank or clear color is incomplete or inconsistent.";
            }
            var nodes = source.Nodes.Select((node, index) => (node, index)).Where(row => row.node.MeshIndex == meshIndex).ToArray();
            if (nodes.Length != 1 || nodes[0].node.ChildNodeIndices.Count != 0 ||
                source.Nodes.Any(node => node.ChildNodeIndices.Contains(nodes[0].index)))
                return "The native DDM background requires one root placement without children.";
            skyMesh = meshIndex;
        }
        return null;
    }

    /// <summary>Reads the retained original framebuffer clear and converts its display RGB to linear capture input.</summary>
    internal static Vector3? Background(SharedModelDocument document)
    {
        uint? color = null;
        foreach (var node in document.Nodes)
        {
            if (node.ExtrasJson is null || JsonNode.Parse(node.ExtrasJson)?["ddmBackdrop"] is not { } value)
                continue;
            var next = value.GetValue<uint>();
            if (next > 0xffffff || color is { } previous && previous != next)
                throw new InvalidDataException("The composed DDM framebuffer-clear declarations disagree.");
            color = next;
        }
        return color is { } rgb ? new Vector3(Linear((rgb >> 16) & 255), Linear((rgb >> 8) & 255), Linear(rgb & 255)) : null;

        static float Linear(uint channel)
        {
            var value = channel / 255f;
            return value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
        }
    }

    /// <summary>Refuses incomplete or unsupported source programs before any texture decode.</summary>
    internal static string? Unsupported(DdmBlendRenderMetadata state)
    {
        if ((state.Flags & ~3u) != 0)
        {
            return "The DDM material contains unimplemented source flags.";
        }
        if (state.SourceAlphaMode == DdmSourceAlphaMode.Unknown)
        {
            return "The original DDM alpha state is unknown.";
        }
        if (!float.IsFinite(state.SourceSphereRadius) || state.SourceSphereRadius < 0)
        {
            return "The original DDM bounding sphere is invalid.";
        }
        var named = !string.IsNullOrWhiteSpace(state.TextureName) &&
            !state.TextureName.Equals("No_Texture_Map", StringComparison.OrdinalIgnoreCase);
        if (state.TextureDeclarationUnresolved || named && (state.TextureState is null || state.OriginalTextureDds is null))
        {
            return "The original DDM texture or its companion declaration is missing or ambiguous.";
        }
        if (state.TextureState is { } texture)
        {
            // Normal startup initializes the global and per-material AA states equally (0x1121), so 0x2000 is
            // a proven no-op in this profile. Alternate runtime AA overrides are not reproduced by this route.
            if ((texture.Flags & (0x400u | 0x800u | 0x1000u | 0x4000u)) != 0)
            {
                return "The DDM texture requests an unimplemented cube, auxiliary or hidden-surface program.";
            }
            if (texture.HasDetail && (texture.DetailDds is null || texture.DetailUvScale is not { } scale || !float.IsFinite(scale)))
            {
                return "The original DDM detail texture or its finite UV scale is unresolved.";
            }
        }
        return null;
    }
}
