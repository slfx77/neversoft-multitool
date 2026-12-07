// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Adapts a PlayStation character, rigid parts on a hierarchy emitted as one bound mesh, for lit inspection.</summary>
/// <remarks>
///     The game lights a character from the light rig of the level it stands in, which the model file does not
///     carry. The inspection route lights it from the viewer instead and keeps the stored packet colours, textures
///     and the half-background, half-foreground blend of textured and untextured faces
///     (<see cref="PsxCharacterBlendMaterials" />). At rest a texture wibble shows its clock-zero texels
///     (<see cref="PsxRestTextureWibble" />); with a clip it is refused.
/// </remarks>
internal static class PsxCharacterSceneAdapter
{
    /// <summary>Adapts a character in the pose its parts are stored in, without a clip.</summary>
    /// <param name="document">The parser's output for one character file.</param>
    /// <param name="identity">The exact source identity carried by the scene.</param>
    /// <param name="scene">The adapted scene.</param>
    /// <param name="reason">Why the character is not adapted.</param>
    /// <param name="token">Cancels between meshes, faces, materials and primitives.</param>
    /// <returns>Whether the character was adapted.</returns>
    internal static bool TryAdaptRest(ModelDocument document, string identity, [NotNullWhen(true)] out SharedModelDocument? scene,
        out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        token.ThrowIfCancellationRequested();
        scene = null;
        if (document.NativeSource is not PsxNativeSource { File: { Version: 3 or 4, IsSuperModel: true, HasHierarchy: true } } native ||
            document.SourceKind != ModelSourceKind.Psx || document.Skeletons.Count != 1 ||
            document.Skeletons[0].BindMode != ModelSkeletonBindMode.Standard || document.Skeletons[0].Bones.Count == 0 ||
            document.Nodes.Count != 1 || document.Nodes[0].MeshIndex != 0 || document.Meshes.Count != 1 ||
            document.Meshes[0].Primitives.Count == 0)
        {
            reason = "A PlayStation character needs one hierarchy of parts and one mesh bound to it.";
            return false;
        }
        if (document.PerspectiveCameras.Count != 0 || document.NativeMetadata.Count != 0 ||
            document.Nodes[0].NativeMetadata.Count != 0 || document.Meshes[0].NativeMetadata.Count != 0)
        {
            reason = "This character declares source effects that the inspection route does not draw.";
            return false;
        }
        return TryBuild(document, native, identity, withClips: false, out scene, out reason, token);
    }

    /// <summary>Builds the lit scene for an already checked character document.</summary>
    /// <param name="document">One skeleton, one node and one mesh whose primitives are all bound to that skeleton.</param>
    /// <param name="native">The parsed file the document was emitted from.</param>
    /// <param name="identity">The exact source identity carried by the scene.</param>
    /// <param name="withClips">Whether the document's clips are copied; a picture at rest needs none.</param>
    /// <param name="scene">The adapted scene.</param>
    /// <param name="reason">Why the character is not adapted.</param>
    /// <param name="token">Cancels between meshes, faces, materials and primitives.</param>
    /// <returns>Whether the scene was built.</returns>
    internal static bool TryBuild(ModelDocument document, PsxNativeSource native, string identity, bool withClips,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? reason, CancellationToken token)
    {
        scene = null;
        reason = null;
        var resolved = document.Textures.Select(t => t.NativeChecksum).ToHashSet();
        // A lower level of detail is never drawn, so its textures and effects are not asked for.
        var lowerDetail = PsxGeometryHelpers.BuildPsxLodVariantSet(native.File);
        for (var meshIndex = 0; meshIndex < native.File.Meshes.Count; meshIndex++)
        {
            token.ThrowIfCancellationRequested();
            if (lowerDetail.Contains(meshIndex))
            {
                continue;
            }
            var mesh = native.File.Meshes[meshIndex];
            if (mesh.StitchFailureCount != 0 || mesh.HasSpriteVertices)
            {
                reason = "Unresolved stitches or camera-facing sprites require the original PSX presentation.";
                return false;
            }
            foreach (var face in mesh.Faces)
            {
                token.ThrowIfCancellationRequested();
                if (face.IsTextured && !resolved.Contains(face.TextureHash))
                {
                    reason = "An unresolved character texture requires the original PSX presentation.";
                    return false;
                }
                // A clip runs the wibble's clock; the picture at rest is evaluated at clock zero below.
                if (withClips && face.TextureWibble is not null)
                {
                    reason = "A texture wibble on an animated character requires the original PSX presentation.";
                    return false;
                }
            }
        }

        var meshSource = document.Meshes[0];
        var gains = Enumerable.Repeat(1f, document.Materials.Count).ToArray();
        foreach (var part in meshSource.Primitives)
        {
            if ((uint)part.MaterialIndex >= gains.Length)
            {
                reason = "The character has an unresolved material index.";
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
                    reason = "The character has a nonfinite packet color.";
                    return false;
                }
                // A textured PSX packet can exceed neutral gray. Power-of-two scaling
                // preserves its exact float multiplier through vertex interpolation.
                while (peak > gain) gain *= 2;
                if (!float.IsFinite(gain))
                {
                    reason = "The character's packet gain exceeds the floating-point material range.";
                    return false;
                }
            }
        }
        var (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(document, true, token);
        for (var i = 0; i < samplers.Count; i++)
        {
            samplers[i] = new SceneSampler(samplers[i].WrapU, samplers[i].WrapV, SceneTextureFilter.Nearest, SceneTextureFilter.Nearest);
        }
        // Rate-0 surfaces map onto stock materials; a texture holding solid and STP texels gains a blended copy.
        if (!PsxCharacterBlendMaterials.TryCreate(document, gains, images, samplers, out var materials, out var blendedCopies,
                out reason, token))
        {
            return false;
        }
        PsxRestTextureWibble? atRest = null;
        if (!withClips && !PsxRestTextureWibble.TryCreate(document, native.File, lowerDetail,
                native.EngineProfile.WibbleSineGate, out atRest, out reason, token))
        {
            return false;
        }

        var primitives = new List<ScenePrimitive>(meshSource.Primitives.Count);
        var blendedPrimitives = new List<ScenePrimitive>();
        foreach (var part in meshSource.Primitives)
        {
            token.ThrowIfCancellationRequested();
            if (part.Topology != ModelPrimitiveTopology.Triangles || part.Skin is not { SkeletonIndex: 0 } skin ||
                skin.Influences.Length != part.Vertices.Length || part.NativeMetadata.Count != 0 ||
                part.MorphTargets is { Count: > 0 } || (uint)part.MaterialIndex >= gains.Length)
            {
                reason = "The character's indexed triangles require complete original material and skin bindings.";
                return false;
            }
            Vector2?[]? texCoords = null;
            if (atRest is not null && !atRest.TryResolve(part, out texCoords, out reason, token))
            {
                return false;
            }
            var vertices = NeutralSceneCopy.Vertices(part, primitives.Count, null, token);
            if (texCoords is { } moved)
            {
                vertices = vertices.Select((v, i) => moved[i] is { } uv ? v with { TexCoord = uv } : v);
            }
            var gain = gains[part.MaterialIndex];
            if (gain > 1)
            {
                var divisor = new Vector4(gain, gain, gain, 1);
                vertices = vertices.Select(v => v with { Color = v.Color / divisor });
            }
            if (blendedCopies.TryGetValue(part.MaterialIndex, out var blended))
            {
                // The STP texels of the same corners draw again in the blended pass, after every solid group.
                var shared = vertices.ToArray();
                vertices = shared;
                blendedPrimitives.Add(new ScenePrimitive($"{part.Name}__stp", shared, part.Indices, blended,
                    skinInfluences: DffSkinnedSceneAdapter.CopyInfluences(skin, token)));
            }
            primitives.Add(new ScenePrimitive(part.Name, vertices,
                part.Indices, part.MaterialIndex, skinInfluences: DffSkinnedSceneAdapter.CopyInfluences(skin, token)));
        }
        primitives.AddRange(blendedPrimitives);

        var (nodes, skins, jointNodes, roots) = PsxV6SceneAdapter.CopyHierarchy(document, [0], token);
        var definitions = NeutralSceneCopy.Scenes(document).Select(s =>
            new SceneDefinition(s.Name, s.RootNodeIndices.Concat(roots)));
        var candidate = new SharedModelDocument("PSX", document.Name, definitions, nodes,
            [new SceneMesh(meshSource.Name, primitives)], materials, images, samplers,
            withClips ? PsxV6SceneAdapter.CopyAnimations(document, jointNodes, token) : [], sourceIdentity: identity, skins: skins);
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
    /// <remarks>Only materials a primitive draws are listed, since the display-blend declaration requires each to occur.</remarks>
    internal static int[] DisplayBlendMaterials(SharedModelDocument scene)
    {
        var drawn = scene.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Select(static primitive => primitive.MaterialIndex).OfType<int>().ToHashSet();
        return Enumerable.Range(0, scene.Materials.Count)
            .Where(i => scene.Materials[i].AlphaMode == SceneAlphaMode.Blend && drawn.Contains(i)).ToArray();
    }
}
