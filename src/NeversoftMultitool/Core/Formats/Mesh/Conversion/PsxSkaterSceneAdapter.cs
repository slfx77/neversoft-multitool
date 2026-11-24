// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Media.Images;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Lights a THPS1 or THPS2 PlayStation skater for inspection with its original player-select animation.</summary>
internal static class PsxSkaterSceneAdapter
{
    internal static bool TryAdapt(ModelDocument document, string identity, [NotNullWhen(true)] out SharedModelDocument? scene,
        out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        token.ThrowIfCancellationRequested();
        scene = null;
        reason = null;
        if (document.NativeSource is not PsxNativeSource { File: { Version: 4, IsSuperModel: true, HasHierarchy: true } } native ||
            document.SourceKind != ModelSourceKind.Psx || document.Skeletons.Count != 1 ||
            document.Skeletons[0].BindMode != ModelSkeletonBindMode.Standard || document.Skeletons[0].Bones.Count != 19 ||
            document.Nodes.Count != 1 || document.Nodes[0].MeshIndex != 0 || document.Meshes.Count != 1 ||
            document.Meshes[0].Primitives.Count == 0 || document.Animations.Count != 1 ||
            document.Animations[0].Name != PsxSkaterSelectPose.ClipName)
        {
            reason = "The original PlayStation skater and its character-select animation are required.";
            return false;
        }

        var bones = document.Skeletons[0].Bones;
        var animation = document.Animations[0];
        if (bones.Count(b => b.Name.EndsWith("_head", StringComparison.OrdinalIgnoreCase)) != 1 ||
            bones.Count(b => b.Name.EndsWith("_board", StringComparison.OrdinalIgnoreCase)) != 1 ||
            animation.NativePspPose is not null || animation.MorphChannel is not null || animation.Channels.Count == 0 ||
            animation.Channels.Any(c => c.SkeletonIndex != 0 || (uint)c.BoneIndex >= bones.Count ||
                c.Interpolation is not (ModelAnimationInterpolation.Step or ModelAnimationInterpolation.Linear)) ||
            document.VisibilityGroups.Count != 0 || document.PerspectiveCameras.Count != 0 ||
            document.NativeMetadata.Count != 0 || document.Nodes[0].NativeMetadata.Count != 0 ||
            document.Meshes[0].NativeMetadata.Count != 0 || native.File.ColourPulses.Count != 0)
        {
            reason = "The skater needs a named head and board, ordinary skeletal channels, and supported source effects.";
            return false;
        }

        var resolved = document.Textures.Select(t => t.NativeChecksum).ToHashSet();
        var halfBlendTextures = new HashSet<uint>();
        foreach (var mesh in native.File.Meshes)
        {
            token.ThrowIfCancellationRequested();
            if (mesh.StitchFailureCount != 0 || mesh.HasSpriteVertices)
            {
                reason = "Unresolved stitches or camera-facing sprites require the original PSX presentation.";
                return false;
            }
            foreach (var face in mesh.Faces)
            {
                token.ThrowIfCancellationRequested();
                if (face.TextureWibble is not null || (face.IsTextured && !resolved.Contains(face.TextureHash)))
                {
                    reason = "An animated or unresolved skater texture requires the original PSX presentation.";
                    return false;
                }
                if (!face.IsSemiTransparent) continue;
                if (!face.IsTextured || face.BlendRate != 0)
                {
                    reason = "Skater inspection supports the PlayStation half-background, half-foreground blend only.";
                    return false;
                }
                halfBlendTextures.Add(face.TextureHash);
            }
        }

        var meshSource = document.Meshes[0];
        var gains = Enumerable.Repeat(1f, document.Materials.Count).ToArray();
        foreach (var part in meshSource.Primitives)
        {
            if ((uint)part.MaterialIndex >= gains.Length)
            {
                reason = "The skater has an unresolved material index.";
                return false;
            }
            ref var gain = ref gains[part.MaterialIndex];
            for (var i = 0; i < part.Vertices.Length; i++)
            {
                if ((i & 0x3fff) == 0) token.ThrowIfCancellationRequested();
                var rgb = part.Vertices[i].Color;
                var peak = MathF.Max(rgb.X, MathF.Max(rgb.Y, rgb.Z));
                if (!float.IsFinite(peak))
                {
                    reason = "The skater has a nonfinite packet color.";
                    return false;
                }
                // A textured PSX packet can exceed neutral gray. Power-of-two scaling
                // preserves its exact float multiplier through vertex interpolation.
                while (peak > gain) gain *= 2;
                if (!float.IsFinite(gain))
                {
                    reason = "The skater's packet gain exceeds the floating-point material range.";
                    return false;
                }
            }
        }
        var materials = new List<SceneMaterial>(document.Materials.Count);
        foreach (var surface in document.Materials)
        {
            token.ThrowIfCancellationRequested();
            if (surface.NativeMetadata.Count != 0 || surface.TextureIndex is { } i && (uint)i >= document.Textures.Count)
            {
                reason = "The skater has an unresolved surface or native material effects.";
                return false;
            }
            var gain = gains[materials.Count];
            var color = surface.BaseColor * new Vector4(gain, gain, gain, 1);
            var alpha = surface.AlphaMode switch
            {
                ModelAlphaMode.Opaque => SceneAlphaMode.Opaque,
                ModelAlphaMode.Mask => SceneAlphaMode.Mask,
                ModelAlphaMode.Blend => SceneAlphaMode.Blend,
                _ => throw new InvalidDataException("Unknown PSX skater alpha mode.")
            };
            if (alpha == SceneAlphaMode.Blend)
            {
                if (surface.TextureIndex is not { } image || document.Textures[image].NativeChecksum is not { } hash ||
                    !halfBlendTextures.Contains(hash) || color.W != 1 || !OnlyKeyOrHalfAlpha(document.Textures[image], token))
                {
                    reason = "This skater's PSX semi-transparent texels require a different blend equation.";
                    return false;
                }
                // Prepared STP texels have alpha 128/255. In the display-domain blend pass this factor
                // produces exactly 1/2 foreground and 1/2 background; zero-alpha key texels stay clear.
                color.W = 255f / 256f;
            }
            SceneTextureBinding? texture = surface.TextureIndex is { } index ? new SceneTextureBinding(index, index) : null;
            materials.Add(new SceneMaterial(surface.Name, color, texture, alpha, surface.AlphaCutoff,
                surface.DoubleSided, unlit: false));
        }

        var (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(document, true, token);
        for (var i = 0; i < samplers.Count; i++)
            samplers[i] = new SceneSampler(samplers[i].WrapU, samplers[i].WrapV, SceneTextureFilter.Nearest, SceneTextureFilter.Nearest);
        var primitives = new List<ScenePrimitive>(meshSource.Primitives.Count);
        foreach (var part in meshSource.Primitives)
        {
            token.ThrowIfCancellationRequested();
            if (part.Topology != ModelPrimitiveTopology.Triangles || part.Skin is not { SkeletonIndex: 0 } skin ||
                skin.Influences.Length != part.Vertices.Length || part.NativeMetadata.Count != 0 ||
                part.MorphTargets is { Count: > 0 } || (uint)part.MaterialIndex >= materials.Count)
            {
                reason = "The skater's indexed triangles require complete original material and skin bindings.";
                return false;
            }
            var vertices = NeutralSceneCopy.Vertices(part, primitives.Count, null, token);
            var gain = gains[part.MaterialIndex];
            if (gain > 1)
            {
                var divisor = new Vector4(gain, gain, gain, 1);
                vertices = vertices.Select(v => v with { Color = v.Color / divisor });
            }
            primitives.Add(new ScenePrimitive(part.Name, vertices,
                part.Indices, part.MaterialIndex, skinInfluences: DffSkinnedSceneAdapter.CopyInfluences(skin, token)));
        }

        var (nodes, skins, jointNodes, roots) = PsxV6SceneAdapter.CopyHierarchy(document, [0], token);
        var definitions = NeutralSceneCopy.Scenes(document).Select(s =>
            new SceneDefinition(s.Name, s.RootNodeIndices.Concat(roots)));
        var candidate = new SharedModelDocument("PSX", document.Name, definitions, nodes,
            [new SceneMesh(meshSource.Name, primitives)], materials, images, samplers,
            PsxV6SceneAdapter.CopyAnimations(document, jointNodes, token), sourceIdentity: identity, skins: skins);
        // The stock native shader multiplies the sampled material (including HDR RGB)
        // by the bounded vertex color and the texture. Alpha is independent of this gain.
        if (gains.Any(static gain => gain > 1))
            _ = ScenePoseEvaluator.CreateRetainingSourceMaterials(candidate, token);
        else
            SceneValidation.Validate(candidate, token);
        scene = candidate;
        return true;
    }

    /// <summary>Material ordinals requiring stock display-RGB averaging over an opaque backing in this inspection scene.</summary>
    internal static int[] DisplayBlendMaterials(SharedModelDocument scene) => Enumerable.Range(0, scene.Materials.Count)
        .Where(i => scene.Materials[i].AlphaMode == SceneAlphaMode.Blend).ToArray();

    private static bool OnlyKeyOrHalfAlpha(ModelTexture texture, CancellationToken token)
    {
        if (texture.PngBytes is not { Length: > 0 } png)
            return false;
        using var stream = new MemoryStream(png, false);
        var pixels = ImageFrameDecoder.Decode(stream, 16 * 1024 * 1024, 16384, token).Pixels.Span;
        var anyHalf = false;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if ((i & 0x3fff) == 3) token.ThrowIfCancellationRequested();
            if (pixels[i] is not (0 or 128)) return false;
            anyHalf |= pixels[i] == 128;
        }
        return anyHalf;
    }
}
