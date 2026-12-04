// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Models;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Prepares the roster skater, selected board artwork and shop idle for native scene inspection.</summary>
internal static class XbxShopSkaterSceneAdapter
{
    private const string Thps4Format = "THPS4 Windows skater";
    private const string Thps4Ps2Format = "THPS4 PS2 skater";
    internal const string Thug2Format = "THUG2 skater";
    internal const string RemixFormat = "THUG2 Remix PSP skater";
    internal const string ThawXenFormat = "THAW Xbox 360 skater";
    internal const string P8Ps3Format = "Project 8 PS3 skater";
    internal const string P8XenFormat = "Project 8 Xbox 360 skater";
    internal const string P8PspFormat = "Project 8 PSP portrait";
    internal const int JointCount = 50;
    internal const int Thug2HeadJoint = 28;
    internal const int Thps4HeadJoint = 5;

    internal static bool UsesNativeRoute(SharedDocument scene) =>
        scene.SourceFormat is Thps4Format or Thps4Ps2Format or Thug2Format or RemixFormat or ThawXenFormat or
            P8Ps3Format or P8XenFormat or P8PspFormat;

    internal static bool KeepsAuthoredBackFaceNormals(SharedDocument scene) =>
        scene.SourceFormat is (RemixFormat or P8PspFormat) && scene.Materials.Any(static material =>
            material.RenderState?.BackFaceLighting == SceneBackFaceLighting.AuthoredNormal);

    /// <summary>The source-over depth-writing profile preserves an already opaque framebuffer alpha.</summary>
    internal static bool RequiresOpaqueCapture(SharedDocument scene) =>
        scene.SourceFormat == P8PspFormat && scene.Materials.Any(static material =>
            material.RenderState is { Blend.Enabled: true, Depth.Write: true });

    internal static bool RetainsSourceMaterials(SharedDocument scene) =>
        KeepsAuthoredBackFaceNormals(scene) || RequiresOpaqueCapture(scene);

    /// <summary>Snapshots the assembled model directly, retaining its draw order, textures and shared joint palette.</summary>
    internal static bool TryAdapt(ModelDocument document, string sourceIdentity, [NotNullWhen(true)] out SharedDocument? scene,
        out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        token.ThrowIfCancellationRequested();
        scene = null;
        var shop = document.NativeMetadata.OfType<Thps4PcSkaterMetadata>().SingleOrDefault();
        var ps2 = document.NativeMetadata.OfType<Thps4Ps2ShopMetadata>().SingleOrDefault();
        var underground = document.NativeMetadata.OfType<Thug2XbxSkaterMetadata>().SingleOrDefault();
        var wasteland = document.NativeMetadata.OfType<ThawXenSkaterMetadata>().SingleOrDefault();
        var project8 = document.NativeMetadata.OfType<P8SkaterMetadata>().SingleOrDefault();
        var pspPortrait = document.NativeMetadata.OfType<PspProject8SkaterPortraitMetadata>().SingleOrDefault();
        var idleName = pspPortrait is not null ? PspProject8SkaterMotion.IdleName :
            project8?.IdleName ?? wasteland?.IdleName ?? underground?.IdleName ?? shop?.IdleName ?? ps2?.IdleName;
        var duration = pspPortrait?.IdleDurationSeconds ?? project8?.IdleDurationSeconds ??
                       wasteland?.IdleDurationSeconds ?? underground?.IdleDurationSeconds ??
                       shop?.IdleDurationSeconds ?? ps2?.IdleDurationSeconds ?? 0f;
        var validRigs = (shop, underground, ps2, wasteland, project8, pspPortrait) switch
        {
            (null, null, null, null, null, not null) => document.Skeletons is [var pspHuman] &&
                PspProject8SkaterPortraitModel.IsHumanHeadRig(pspHuman),
            (null, null, null, null, not null, null) => document.Skeletons is [var human] && P8SkaterModel.IsHumanHeadRig(human) &&
                document.NativeSource is XbxSceneNativeSource
                {
                    Scene.NativeSkinProfile: XbxNativeSkinProfile.LaterPs3 or XbxNativeSkinProfile.LaterXen
                } source && source.Scene.NativeSkinProfile == project8.Profile,
            (null, null, null, not null, null, null) => document.Skeletons is [{ Bones.Count: 52 } xen] &&
                xen.Bones[ThawXenSkaterModel.HeadJoint].NativeChecksum == 0xDDEC28AF,
            (not null, null, null, null, null, null) => document.Skeletons is ([{ Bones.Count: JointCount }] or
                [{ Bones.Count: JointCount }, { Bones.Count: 2 }]),
            (null, not null, null, null, null, null) => document.Skeletons is [{ Bones.Count: >= JointCount } human] &&
                human.Bones[Thug2HeadJoint].NativeChecksum == 0xDDEC28AF,
            (null, null, not null, null, null, null) => document.Skeletons is ([{ Bones.Count: JointCount }] or
                [{ Bones.Count: JointCount }, { Bones.Count: 2 }]) &&
                document.Skeletons[0].Bones[Thps4HeadJoint].NativeChecksum == 0x580C0963,
            _ => false
        };
        if (!validRigs ||
            document.Meshes.Count == 0 || document.Nodes.Count == 0 ||
            document.Animations is not [var idle] || idle.Name != idleName ||
            !float.IsFinite(duration) || duration <= 0 ||
            idle.MorphChannel != null || idle.NativePspPose != null || idle.Channels.Count == 0 ||
            idle.Channels.Any(channel => (uint)channel.SkeletonIndex >= (uint)document.Skeletons.Count ||
                (uint)channel.BoneIndex >= (uint)document.Skeletons[channel.SkeletonIndex].Bones.Count ||
                channel.Interpolation != ModelAnimationInterpolation.Linear) ||
            idle.Channels.Select(channel => channel.SkeletonIndex).Distinct().Count() != document.Skeletons.Count)
        {
            reason = "The selected skater requires its original rig and shop idle.";
            return false;
        }

        var rigBinds = new Dictionary<int, Matrix4x4[]?>();
        var meshBindings = new (int Mesh, int Rig)?[document.Meshes.Count];
        var meshes = new List<SceneMesh>(document.Meshes.Count);
        for (var meshIndex = 0; meshIndex < document.Meshes.Count; meshIndex++)
        {
            var mesh = document.Meshes[meshIndex];
            // The Underground 2 frontend hides the board while the selected character runs SkateshopAI.
            if (underground is not null && mesh.Name.StartsWith(Thug2XbxSkaterModel.BoardPrefix, StringComparison.Ordinal))
            {
                continue;
            }
            if (mesh.Primitives.FirstOrDefault()?.Skin is not { } firstSkin ||
                (uint)firstSkin.SkeletonIndex >= (uint)document.Skeletons.Count)
            {
                reason = "A skater mesh requires a source rig.";
                return false;
            }

            var rig = firstSkin.SkeletonIndex;
            meshBindings[meshIndex] = (meshes.Count, rig);
            var bind = firstSkin.InverseBindMatrices;
            if (bind != null && bind.Length != document.Skeletons[rig].Bones.Count ||
                rigBinds.TryGetValue(rig, out var previous) && !SameBind(previous, bind))
            {
                reason = "The skater mesh has incompatible inverse binds for its source rig.";
                return false;
            }
            rigBinds.TryAdd(rig, bind);
            var draws = new List<ScenePrimitive>(mesh.Primitives.Count);
            foreach (var primitive in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                if (primitive.Topology != ModelPrimitiveTopology.Triangles || primitive.MorphTargets is { Count: > 0 } ||
                    (uint)primitive.MaterialIndex >= (uint)document.Materials.Count ||
                    primitive.Skin is not { } skin || skin.SkeletonIndex != rig || !SameBind(skin.InverseBindMatrices, bind) ||
                    skin.Influences.Length != primitive.Vertices.Length)
                {
                    reason = "A character draw does not reference its roster material and shared skin.";
                    return false;
                }
                draws.Add(new ScenePrimitive(primitive.Name, NeutralSceneCopy.Vertices(primitive, draws.Count, null, token),
                    primitive.Indices, primitive.MaterialIndex,
                    additionalTextureCoordinates: primitive.SecondaryTexCoords is { } uv1
                        ? [new SceneTextureCoordinates(uv1, token)] : null,
                    skinInfluences: DffSkinnedSceneAdapter.CopyInfluences(skin, token)));
            }
            meshes.Add(new SceneMesh(mesh.Name, draws));
        }

        var (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(document, true, token);
        Dictionary<(int Image, float Bias), int>? biasedSamplers = null;
        if (pspPortrait is not null)
        {
            ApplyProject8PspSamplers(document, images, samplers, token);
        }
        var materials = new List<SceneMaterial>(document.Materials.Count);
        foreach (var material in document.Materials)
        {
            token.ThrowIfCancellationRequested();
            SceneTextureBinding? texture = material.TextureIndex is { } index ? new SceneTextureBinding(index, index) : null;
            // The gallery lights the original textures and vertex normals from the camera side.
            // Prepared texture layers and alpha are shared with the other model-document consumers.
            SceneRenderState? renderState = null;
            float? blendAlphaCutoff = null;
            if ((pspPortrait is not null || underground is { IsRemixPsp: true }) &&
                material.NativeMetadata is [PspGeMaterialRenderMetadata ge])
            {
                if (material.DoubleSided && ge.HasAuthoredNormals && ge.State.CullEnable == 0)
                {
                    renderState = new SceneRenderState(backFaceLighting: SceneBackFaceLighting.AuthoredNormal);
                }
                if (material.AlphaMode == ModelAlphaMode.Blend && texture.HasValue)
                {
                    blendAlphaCutoff = ge.BoundBlendAlphaCutoff;
                }
                if (pspPortrait is not null && texture is { } binding &&
                    samplers[binding.SamplerIndex].MinFilter == SceneTextureFilter.LinearMipmapLinear &&
                    ge.AutomaticMipBias(PspProject8SkaterPortraitMetadata.InheritedTextureLevel) is { } bias &&
                    bias is not 0f)
                {
                    biasedSamplers ??= [];
                    texture = BindProject8PspSampler(binding, bias, samplers, biasedSamplers);
                }
            }
            if (pspPortrait is not null &&
                !PspProject8PortraitRasterState.TryCreate(material, renderState?.BackFaceLighting,
                    out renderState, out blendAlphaCutoff, out reason))
            {
                return false;
            }
            materials.Add(project8 is not null
                ? P8SkinSceneAdapter.CreateMaterial(material, texture)
                : new SceneMaterial(material.Name, material.BaseColor, texture, NeutralSceneCopy.Alpha(material.AlphaMode),
                    material.AlphaCutoff, material.DoubleSided, unlit: false)
                {
                    RenderState = renderState,
                    BlendAlphaCutoff = blendAlphaCutoff
                });
        }

        var meshNodes = new SceneNode[document.Nodes.Count];
        for (var i = 0; i < meshNodes.Length; i++)
        {
            var node = document.Nodes[i];
            if (node.MeshIndex is { } index && (uint)index >= (uint)meshBindings.Length)
            {
                reason = "A skater node references a missing mesh.";
                return false;
            }

            var binding = node.MeshIndex is { } mesh ? meshBindings[mesh] : null;
            meshNodes[i] = new SceneNode(node.Name, node.Transform, node.ChildNodeIndices, binding?.Mesh, skinIndex: binding?.Rig);
        }
        var (nodes, scenes, skins) = DffSkinnedSceneAdapter.CreateHierarchy(document, meshNodes,
            NeutralSceneCopy.Scenes(document), token);
        foreach (var (index, overrides) in rigBinds)
        {
            if (overrides != null)
            {
                var rig = skins[index];
                skins[index] = new SceneSkin(rig.Name, rig.JointNodeIndices, overrides, rig.SkeletonRootNodeIndex);
            }
        }
        var firstJoints = skins.Select(rig => rig.JointNodeIndices[0]).ToArray();
        var action = NeutralSceneCopy.BoneAnimation(idle, firstJoints, duration, token);
        var sourceFormat = (underground, ps2, wasteland, project8, pspPortrait) switch
        {
            (not null, _, _, _, _) => underground.IsRemixPsp ? RemixFormat : Thug2Format,
            (_, not null, _, _, _) => Thps4Ps2Format,
            (_, _, not null, _, _) => ThawXenFormat,
            (_, _, _, not null, _) => project8.Profile == XbxNativeSkinProfile.LaterXen ? P8XenFormat : P8Ps3Format,
            (_, _, _, _, not null) => P8PspFormat,
            _ => Thps4Format
        };
        var result = new SharedDocument(sourceFormat, document.Name, scenes, nodes, meshes, materials, images, samplers,
            skins: skins, animations: [action], sourceIdentity: sourceIdentity);
        if (RetainsSourceMaterials(result))
        {
            _ = ScenePoseEvaluator.CreateRetainingSourceMaterials(result, token);
        }
        else
        {
            SceneValidation.Validate(result, token);
        }
        scene = result;
        reason = null;
        return true;
    }

    private static void ApplyProject8PspSamplers(ModelDocument document, List<SceneImage> images,
        List<SceneSampler> samplers, CancellationToken token)
    {
        var boundTextures = document.Materials.Where(static material => material.TextureIndex.HasValue)
            .GroupBy(static material => material.TextureIndex.GetValueOrDefault());
        foreach (var materials in boundTextures)
        {
            token.ThrowIfCancellationRequested();
            var index = materials.Key;
            var texture = document.Textures[index];
            // C6=0x107 declares linear magnification and linear filtering across authored mips.
            // The base sampler and authored mip images can be shared by all materials using the texture.
            if (texture.NearestFilter || texture.NativePspMipLevels is not { Count: > 1 } ||
                materials.Any(static material => material.NativeMetadata is not
                    [PspGeMaterialRenderMetadata { State.TextureFilter: 0x107 }]))
            {
                continue;
            }

            var image = images[index];
            images[index] = new SceneImage(image.Name, image.LegacyContent, image.ExtrasJson,
                PspLevelSceneTextures.CopyLowerMipLevels(texture, token));
            samplers[index] = samplers[index] with
            {
                MinFilter = SceneTextureFilter.LinearMipmapLinear,
                MagFilter = SceneTextureFilter.Linear
            };
        }
    }

    private static SceneTextureBinding BindProject8PspSampler(SceneTextureBinding binding, float bias,
        List<SceneSampler> samplers, Dictionary<(int Image, float Bias), int> biasedSamplers)
    {
        var key = (binding.ImageIndex, bias);
        if (!biasedSamplers.TryGetValue(key, out var index))
        {
            index = samplers.Count;
            samplers.Add(samplers[binding.SamplerIndex] with { MipLodBias = bias });
            biasedSamplers.Add(key, index);
        }

        return binding with { SamplerIndex = index };
    }

    private static bool SameBind(Matrix4x4[]? left, Matrix4x4[]? right) =>
        ReferenceEquals(left, right) || left != null && right != null && left.AsSpan().SequenceEqual(right);
}
