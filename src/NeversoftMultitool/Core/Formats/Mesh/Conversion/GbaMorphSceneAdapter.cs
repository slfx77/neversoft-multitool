using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text.Json.Nodes;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Maps one source-complete THPS2 GBA skater morph clip directly to Shared native scene contracts.</summary>
/// <remarks>The existing parser supplies part masks, outfit colors, corner-expanded target deltas and clip keys.
/// Positions and target deltas already use GbaModelGeometryWriter.ToGlb's right-handed (x,z,-y) times-two
/// normalization. Triangle indices retain the original document order, as the existing GLB writer does.
/// This adapter retains its 60 Hz, linear preview policy; it does not assert a verified engine clock or introduce
/// a skeleton, weld vertices, change normals, prune targets or generate an interchange file.</remarks>
internal static class GbaMorphSceneAdapter
{
    /// <summary>Copies one supported original morph document without rebuilding geometry or decoding its ROM again.</summary>
    /// <param name="document">The original single-clip parser result retained by the preview request.</param>
    /// <param name="sourceIdentity">The exact loose or archive-occurrence identity, independent of display labels.</param>
    /// <param name="clipIndex">The original selected GBA clip index, never inferred from the clip name.</param>
    /// <param name="scene">The independent owned Shared scene on success; null when a capability is unsupported.</param>
    /// <param name="unsupportedReason">The capability requiring the original compatibility path, or null on success.</param>
    /// <param name="cancellationToken">Cancels admission and copying before the scene is published.</param>
    /// <returns>True only for a complete THPS2 skater morph scene with the original primitive and clip domains.</returns>
    /// <exception cref="ArgumentNullException">The original document is null.</exception>
    /// <exception cref="ArgumentException">The exact source identity is blank.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The native clip index is negative.</exception>
    /// <exception cref="InvalidDataException">The admitted original geometry or animation contains malformed values.</exception>
    /// <exception cref="OperationCanceledException">The owning request is canceled.</exception>
    /// <remarks>The caller retains its original document, source and lease for lazy compatibility encoding and retirement.
    /// No source or native resource ownership is acquired here. Other GBA families, skeletal data and native rendering
    /// extensions remain on their existing paths instead of being silently simplified.</remarks>
    internal static bool TryAdaptForNativePreview(ModelDocument document, string sourceIdentity, int clipIndex,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        ArgumentOutOfRangeException.ThrowIfNegative(clipIndex);
        cancellationToken.ThrowIfCancellationRequested();
        scene = null;
        unsupportedReason = UnsupportedDocumentReason(document);
        unsupportedReason ??= UnsupportedMaterialReason(document, cancellationToken);
        unsupportedReason ??= UnsupportedGeometryReason(document, cancellationToken);
        if (unsupportedReason is not null)
        {
            return false;
        }

        var original = document.Animations[0];
        var channel = original.MorphChannel!;
        var native = (GbaModelNativeSource)document.NativeSource!;
        var sourceMesh = document.Meshes[0];
        var primitives = new List<ScenePrimitive>(sourceMesh.Primitives.Count);
        foreach (var primitive in sourceMesh.Primitives)
        {
            cancellationToken.ThrowIfCancellationRequested();
            primitives.Add(new ScenePrimitive(primitive.Name, CopyVertices(primitive, cancellationToken),
                primitive.Indices, primitive.MaterialIndex, SceneColorEncoding.FloatingPoint,
                CopyTargets(primitive.MorphTargets!, cancellationToken)));
        }
        var materials = new List<SceneMaterial>(document.Materials.Count);
        foreach (var material in document.Materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            materials.Add(new SceneMaterial(material.Name, material.BaseColor, alphaMode: SceneAlphaMode.Opaque,
                alphaCutoff: material.AlphaCutoff, doubleSided: material.DoubleSided, unlit: material.Unlit));
        }
        var timing = new SceneAnimationTiming(GbaAnimatedModelWriter.TicksPerSecond,
            provenance: SceneValueProvenance.Assumed,
            evidence: "Retains NMT's existing 60 Hz, LINEAR GBA preview/export policy; the engine clock is unverified.");
        var animation = new SceneAnimation(original.Name,
            [new SceneMorphTrack(0, channel.TargetCount, channel.Times, channel.Weights, SceneInterpolation.Linear)],
            durationSeconds: channel.Times[^1], timing: timing);
        var extras = SceneJson.Serialize(new JsonObject
        {
            ["neversoftGbaCharacterIndex"] = native.CharacterIndex,
            ["neversoftGbaOutfit"] = native.Outfit,
            ["neversoftGbaClipIndex"] = clipIndex,
            ["neversoftGbaCoordinatePolicy"] = "Parser-normalized right-handed Y-up; (x,z,-y)*2 already applied to base positions and targets."
        });
        var node = document.Nodes[0];
        var candidate = new SharedModelDocument("GBA", document.Name,
            [new SceneDefinition(document.Scenes[0].Name, document.Scenes[0].RootNodeIndices)],
            [new SceneNode(node.Name, node.Transform, node.ChildNodeIndices, node.MeshIndex)],
            [new SceneMesh(sourceMesh.Name, primitives)], materials, animations: [animation],
            sourceIdentity: sourceIdentity, extrasJson: extras);
        SceneValidation.Validate(candidate, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        scene = candidate;
        return true;
    }

    /// <summary>Rejects source families and domains that the complete THPS2 morph projection does not represent.</summary>
    /// <param name="document">The original parser output, without mutating its source declarations.</param>
    /// <returns>An explicit compatibility reason, or null for the supported document shape.</returns>
    private static string? UnsupportedDocumentReason(ModelDocument document)
    {
        if (document.SourceKind != ModelSourceKind.GbaModel || document.NativeSource is not GbaModelNativeSource)
        {
            return "Native GBA morph preview requires the original THPS2 skater source.";
        }
        if (document.Scenes.Count != 1 || document.Nodes.Count != 1 || document.Meshes.Count != 1 ||
            document.Scenes[0].RootNodeIndices.Count != 1 || document.Scenes[0].RootNodeIndices[0] != 0 ||
            document.Nodes[0].MeshIndex != 0 || document.Nodes[0].ChildNodeIndices.Count != 0 ||
            document.Meshes[0].Primitives.Count == 0)
        {
            return "Native GBA morph preview requires the original single mesh and node binding.";
        }
        if (document.Skeletons.Count != 0 || document.PerspectiveCameras.Count != 0 || document.Textures.Count != 0 ||
            document.NativeMetadata.Count != 0 || document.Nodes[0].NativeMetadata.Count != 0 ||
            document.Meshes[0].NativeMetadata.Count != 0 ||
            document.VisibilityGroups.Count != 0)
        {
            return "GBA skin, camera, texture, visibility or native extension data retains compatibility.";
        }
        if (document.Animations.Count != 1 || document.Animations[0].Channels.Count != 0 ||
            document.Animations[0].NativePspPose is not null || document.Animations[0].MorphChannel is not { } channel)
        {
            return "Native GBA morph preview requires one complete morph-only clip.";
        }
        if (channel.MeshIndex != 0 || channel.TargetCount <= 0 || channel.Times.Length < 2 ||
            !float.IsFinite(channel.Times[^1]) || channel.Times[^1] <= 0)
        {
            return "Native GBA morph preview requires a complete positive-duration mesh-weight channel.";
        }
        return null;
    }

    /// <summary>Admits only the original untextured opaque outfit-color materials supported by this source family.</summary>
    /// <param name="document">The admitted THPS2 document.</param>
    /// <param name="token">Cancels each material admission.</param>
    /// <returns>An explicit compatibility reason, or null when every original material is represented.</returns>
    private static string? UnsupportedMaterialReason(ModelDocument document, CancellationToken token)
    {
        foreach (var material in document.Materials)
        {
            token.ThrowIfCancellationRequested();
            if (!material.Unlit || material.TextureIndex is not null || material.AlphaMode != ModelAlphaMode.Opaque ||
                material.NativeMetadata.Count != 0)
            {
                return "GBA lighting, texture, transparency or native material behavior retains compatibility.";
            }
        }
        return null;
    }

    /// <summary>Requires complete per-corner target domains and rejects unsupported primitive or vertex extensions.</summary>
    /// <param name="document">The admitted THPS2 morph document.</param>
    /// <param name="token">Cancels each primitive and vertex admission.</param>
    /// <returns>An explicit compatibility reason, or null when no source behavior would be discarded.</returns>
    private static string? UnsupportedGeometryReason(ModelDocument document, CancellationToken token)
    {
        var targetCount = document.Animations[0].MorphChannel!.TargetCount;
        foreach (var primitive in document.Meshes[0].Primitives)
        {
            token.ThrowIfCancellationRequested();
            if (primitive.Topology != ModelPrimitiveTopology.Triangles || primitive.Skin is not null ||
                primitive.NativeMetadata.Count != 0 || primitive.MorphTargets?.Count != targetCount ||
                (uint)primitive.MaterialIndex >= (uint)document.Materials.Count)
            {
                return "GBA primitive, skin, material or incomplete morph domains retain compatibility.";
            }
            foreach (var vertex in primitive.Vertices)
            {
                token.ThrowIfCancellationRequested();
                if (vertex.PsxPacketColor is not null || vertex.PsxPrimitiveFlags != Vector3.Zero ||
                    vertex.TextureWibble is not null || vertex.ColourPulseChannel != 0)
                {
                    return "GBA vertex rendering extensions retain compatibility.";
                }
            }
        }
        return null;
    }

    /// <summary>Copies original vertex components in their exact corner order without smoothing or welding.</summary>
    /// <param name="primitive">The admitted original primitive.</param>
    /// <param name="token">Cancels each vertex before Shared takes its immutable snapshot.</param>
    /// <returns>Original position, normal, color and UV values in the source vertex domain.</returns>
    private static IEnumerable<SceneVertex> CopyVertices(ModelPrimitive primitive, CancellationToken token)
    {
        foreach (var vertex in primitive.Vertices)
        {
            token.ThrowIfCancellationRequested();
            yield return new SceneVertex(vertex.Position, vertex.Normal, vertex.Color, vertex.TexCoord);
        }
    }

    /// <summary>Copies every named position-delta target in its original order without removing zero deltas.</summary>
    /// <param name="targets">The admitted complete target list for one original primitive.</param>
    /// <param name="token">Cancels before each target snapshot is constructed.</param>
    /// <returns>Owned target snapshots retaining the source's complete per-corner position deltas.</returns>
    private static IEnumerable<SceneMorphTarget> CopyTargets(IReadOnlyList<ModelMorphTarget> targets,
        CancellationToken token)
    {
        foreach (var target in targets)
        {
            token.ThrowIfCancellationRequested();
            yield return new SceneMorphTarget(target.Name, target.PositionDeltas);
        }
    }
}
