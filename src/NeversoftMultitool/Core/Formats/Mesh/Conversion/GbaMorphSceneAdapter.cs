using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Maps cartridge skater rest poses and morph clips into the Shared preview scene.</summary>
/// <remarks>The existing parser supplies part masks, outfit colors, corner-expanded target deltas and clip keys.
/// Positions and target deltas already use the selected writer's right-handed (x,z,-y) times-two
/// normalization. Triangle indices retain the original document order, as the existing GLB writer does.
/// THPS3 retains the parser's prepared first part-list page, not a reconstructed runtime outfit selection.
/// The parser retains the GBA preview policies. Zodiac carries stepped holds at its declared inspection cadence.
/// This adapter copies the original clip and vertex domains directly into Shared.</remarks>
internal static class GbaMorphSceneAdapter
{
    private const string CoordinatePolicy =
        "Parser-normalized right-handed Y-up; (x,z,-y)*2 already applied to base positions and targets.";

    /// <summary>Copies one supported original morph document without rebuilding geometry or decoding its ROM again.</summary>
    /// <param name="document">The original single-clip parser result retained by the preview request.</param>
    /// <param name="sourceIdentity">The exact loose or archive-occurrence identity, independent of display labels.</param>
    /// <param name="clipIndex">The original selected GBA clip index, never inferred from the clip name.</param>
    /// <param name="scene">The independent owned Shared scene on success; null when a capability is unsupported.</param>
    /// <param name="unsupportedReason">The capability requiring the original compatibility path, or null on success.</param>
    /// <param name="cancellationToken">Cancels admission and copying before the scene is published.</param>
    /// <returns>True only for a complete supported skater or rider morph scene with the original primitive and clip domains.</returns>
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
        if (document.NativeSource is ZodiacRiderNativeSource { ClipIndex: { } sourceClip } &&
            sourceClip == clipIndex && document.Animations.Count == 0)
        {
            return TryAdaptRestForNativePreview(document, sourceIdentity, out scene, out unsupportedReason,
                cancellationToken);
        }
        unsupportedReason = UnsupportedDocumentReason(document);
        if (document.NativeSource is GbaDhjRiderNativeSource downhill && downhill.PoseClip != clipIndex)
            unsupportedReason = "The requested clip does not match the prepared Downhill Jam rider pose.";
        if (document.NativeSource is ZodiacRiderNativeSource zodiac && zodiac.ClipIndex != clipIndex)
        {
            unsupportedReason = "The requested clip does not match the prepared Zodiac rider pose.";
        }
        unsupportedReason ??= UnsupportedMaterialReason(document, cancellationToken);
        unsupportedReason ??= UnsupportedGeometryReason(document, cancellationToken);
        if (unsupportedReason is not null)
        {
            return false;
        }

        var original = document.Animations[0];
        var channel = original.MorphChannel!;
        var sourceMesh = document.Meshes[0];
        var primitives = CopyPrimitives(sourceMesh, cancellationToken);
        var materials = CopyMaterials(document, cancellationToken);
        List<SceneImage>? images = null;
        List<SceneSampler>? samplers = null;
        if (document.Textures.Count > 0)
        {
            (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(document, includeSamplers: true,
                token: cancellationToken);
        }
        var ticksPerSecond = document.NativeSource switch
        {
            GbaDhjRiderNativeSource => GbaDhjAnimatedModelWriter.PoseRecordsPerSecond,
            GbaS3DNativeSource => GbaS3DAnimatedWriter.FramesPerSecond,
            GbaThps4RiderNativeSource => GbaThps4RiderAnimatedWriter.TicksPerSecond,
            GbaThps3RiderNativeSource => GbaThps3RiderAnimatedWriter.TicksPerSecond,
            ZodiacRiderNativeSource => ZodiacRiderNativeSource.InspectionTicksPerSecond,
            _ => GbaAnimatedModelWriter.TicksPerSecond
        };
        var timingEvidence = document.NativeSource switch
        {
            GbaDhjRiderNativeSource => "One key per original pose record. Downhill Jam exports at 30 records per second with linear interpolation; the game cadence varies.",
            GbaThps3RiderNativeSource => "Retains NMT's existing THPS3 GBA tick/60 seconds and LINEAR export/preview policy; the engine clock and interpolation are unverified.",
            ZodiacRiderNativeSource => ZodiacRiderNativeSource.TimingEvidence,
            _ => "Retains NMT's existing 60 Hz, LINEAR GBA preview/export policy; the engine clock is unverified."
        };
        var timing = new SceneAnimationTiming(ticksPerSecond, provenance: SceneValueProvenance.Assumed,
            evidence: timingEvidence);
        var interpolation = channel.Interpolation == ModelAnimationInterpolation.Step
            ? SceneInterpolation.Step : SceneInterpolation.Linear;
        var animation = new SceneAnimation(original.Name,
            [new SceneMorphTrack(0, channel.TargetCount, channel.Times, channel.Weights, interpolation)],
            durationSeconds: channel.Times[^1], timing: timing);
        var extras = SourceExtras(document.NativeSource!, clipIndex);
        var node = document.Nodes[0];
        var format = document.SourceKind == ModelSourceKind.ZodiacRider ? "Zodiac" : "GBA";
        var candidate = new SharedModelDocument(format, document.Name,
            [new SceneDefinition(document.Scenes[0].Name, document.Scenes[0].RootNodeIndices)],
            [new SceneNode(node.Name, node.Transform, node.ChildNodeIndices, node.MeshIndex)],
            [new SceneMesh(sourceMesh.Name, primitives)], materials, images, samplers, animations: [animation],
            sourceIdentity: sourceIdentity, extrasJson: extras);
        SceneValidation.Validate(candidate, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        scene = candidate;
        return true;
    }

    /// <summary>Copies the original THPS2 standing skater or THPS3 rider rest geometry and appearance.</summary>
    /// <param name="document">The original static parser output with its outfit colors or prepared texture page.</param>
    /// <param name="sourceIdentity">The exact loose or archive-occurrence identity retained by the request.</param>
    /// <param name="scene">An independent complete rest scene on success; null for unsupported behavior.</param>
    /// <param name="unsupportedReason">The explicit capability retaining compatibility, or null on success.</param>
    /// <param name="cancellationToken">Cancels admission and copying before publication.</param>
    /// <param name="inspectionLightDirection">Optional direction toward the inspection light in THPS2 model space.</param>
    /// <returns>True for a complete static skater or rider scene.</returns>
    /// <exception cref="ArgumentNullException">The original document is null.</exception>
    /// <exception cref="ArgumentException">The original source identity is blank.</exception>
    /// <exception cref="InvalidDataException">An admitted geometry or material value is malformed.</exception>
    /// <exception cref="OperationCanceledException">The owning request is canceled.</exception>
    /// <remarks>The caller retains source leases until native retirement. Existing morph clips must use the clip adapter;
    /// no animation, morph, skin or rendering extension is silently removed to manufacture static artwork.</remarks>
    internal static bool TryAdaptRestForNativePreview(ModelDocument document, string sourceIdentity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken, Vector3? inspectionLightDirection = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        cancellationToken.ThrowIfCancellationRequested();
        scene = null;
        unsupportedReason = UnsupportedDocumentReason(document, restOnly: true);
        unsupportedReason ??= UnsupportedMaterialReason(document, cancellationToken);
        unsupportedReason ??= UnsupportedGeometryReason(document, cancellationToken, restOnly: true);
        if (unsupportedReason is not null)
        {
            return false;
        }

        GbaSkaterInspectionLight? light = null;
        var palette = document.NativeSource is GbaModelNativeSource;
        if (palette && inspectionLightDirection is { } direction)
        {
            light = GbaSkaterInspectionLight.TryCreate(document, direction);
            if (light == null)
            {
                unsupportedReason = "THPS2 inspection lighting requires an original outfit ramp for every material and a finite light direction.";
                return false;
            }
        }
        var sourceMesh = document.Meshes[0];
        var primitives = CopyPrimitives(sourceMesh, cancellationToken, light);
        var materials = CopyMaterials(document, cancellationToken, displayPalette: palette, useVertexShades: light != null);
        var (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(document, includeSamplers: true,
            token: cancellationToken);
        var node = document.Nodes[0];
        var format = document.SourceKind == ModelSourceKind.ZodiacRider ? "Zodiac" : "GBA";
        var candidate = new SharedModelDocument(format, document.Name,
            [new SceneDefinition(document.Scenes[0].Name, document.Scenes[0].RootNodeIndices)],
            [new SceneNode(node.Name, node.Transform, node.ChildNodeIndices, node.MeshIndex)],
            [new SceneMesh(sourceMesh.Name, primitives)], materials, images, samplers,
            sourceIdentity: sourceIdentity, extrasJson: RestSourceExtras(document.NativeSource!, light != null));
        SceneValidation.Validate(candidate, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        scene = candidate;
        return true;
    }

    /// <summary>Rejects source families and domains that the supported complete morph projections do not represent.</summary>
    /// <param name="document">The original parser output, without mutating its source declarations.</param>
    /// <param name="restOnly">Requires a static source with no animation declarations.</param>
    /// <returns>An explicit compatibility reason, or null for the supported document shape.</returns>
    private static string? UnsupportedDocumentReason(ModelDocument document, bool restOnly = false)
    {
        var gbaRider = document.SourceKind == ModelSourceKind.GbaModel &&
                       document.NativeSource is (GbaThps3RiderNativeSource or GbaModelNativeSource or GbaDhjRiderNativeSource or
                           GbaThps4RiderNativeSource { Pro: not null } or GbaS3DNativeSource { Pro: not null });
        var zodiacRider = document is { SourceKind: ModelSourceKind.ZodiacRider, NativeSource: ZodiacRiderNativeSource };
        if (!gbaRider && !zodiacRider)
        {
            return "Native handheld preview requires a supported original character record.";
        }
        if (document.Scenes.Count != 1 || document.Nodes.Count != 1 || document.Meshes.Count != 1 ||
            document.Scenes[0].RootNodeIndices.Count != 1 || document.Scenes[0].RootNodeIndices[0] != 0 ||
            document.Nodes[0].MeshIndex != 0 || document.Nodes[0].ChildNodeIndices.Count != 0 ||
            document.Meshes[0].Primitives.Count == 0)
        {
            return "Native GBA morph preview requires the original single mesh and node binding.";
        }
        if (document.Skeletons.Count != 0 || document.PerspectiveCameras.Count != 0 ||
            (document.NativeSource is GbaModelNativeSource && document.Textures.Count != 0) ||
            document.NativeMetadata.Count != 0 || document.Nodes[0].NativeMetadata.Count != 0 ||
            document.Meshes[0].NativeMetadata.Count != 0 ||
            document.VisibilityGroups.Count != 0)
        {
            return "GBA skin, camera, texture, visibility or native extension data retains compatibility.";
        }
        if (restOnly)
        {
            return document.Animations.Count == 0 ? null
                : "Native GBA rest artwork cannot discard declared animation; select the existing morph preview instead.";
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

    /// <summary>Admits opaque unlit outfit colors or opaque/binary-masked THPS3 materials bound to the prepared page.</summary>
    /// <param name="document">The admitted original THPS2 or THPS3 document.</param>
    /// <param name="token">Cancels each material admission.</param>
    /// <returns>An explicit compatibility reason, or null when every original material is represented.</returns>
    private static string? UnsupportedMaterialReason(ModelDocument document, CancellationToken token)
    {
        var downhill = document.NativeSource is GbaDhjRiderNativeSource;
        var usesRiderPage = downhill || document.NativeSource is GbaThps3RiderNativeSource or GbaThps4RiderNativeSource or
            GbaS3DNativeSource or ZodiacRiderNativeSource;
        if (usesRiderPage && (document.Textures.Count != 1 ||
            document.Textures[0].PngBytes is not { Length: > 0 } ||
            document.Textures[0].NativePspMipLevels is not null ||
            document.Textures[0].WrapU != ModelTextureWrap.ClampToEdge ||
            document.Textures[0].WrapV != ModelTextureWrap.ClampToEdge))
        {
            return "Native rider preview requires its complete prepared clamp-to-edge page without native mip extensions.";
        }
        foreach (var material in document.Materials)
        {
            token.ThrowIfCancellationRequested();
            var unsupportedTexture = downhill ? material.TextureIndex is not (null or 0) :
                usesRiderPage ? material.TextureIndex != 0 : material.TextureIndex is not null;
            var unsupportedAlpha = usesRiderPage
                ? material.AlphaMode is not (ModelAlphaMode.Opaque or ModelAlphaMode.Mask)
                : material.AlphaMode != ModelAlphaMode.Opaque;
            if (!material.Unlit || unsupportedTexture || unsupportedAlpha ||
                material.NativeMetadata.Count != 0)
            {
                return "GBA lighting, texture, transparency or native material behavior retains compatibility.";
            }
        }
        return null;
    }

    /// <summary>Requires complete per-corner target domains and rejects unsupported primitive or vertex extensions.</summary>
    /// <param name="document">The admitted original THPS2 or THPS3 document.</param>
    /// <param name="token">Cancels each primitive and vertex admission.</param>
    /// <param name="restOnly">Requires no nonempty morph-target declarations.</param>
    /// <returns>An explicit compatibility reason, or null when no source behavior would be discarded.</returns>
    private static string? UnsupportedGeometryReason(ModelDocument document, CancellationToken token, bool restOnly = false)
    {
        var targetCount = restOnly ? 0 : document.Animations[0].MorphChannel!.TargetCount;
        foreach (var primitive in document.Meshes[0].Primitives)
        {
            token.ThrowIfCancellationRequested();
            var unsupportedTargets = restOnly ? primitive.MorphTargets is { Count: > 0 }
                : primitive.MorphTargets?.Count != targetCount;
            if (primitive.Topology != ModelPrimitiveTopology.Triangles || primitive.Skin is not null ||
                primitive.NativeMetadata.Count != 0 || unsupportedTargets ||
                (uint)primitive.MaterialIndex >= (uint)document.Materials.Count)
            {
                return "GBA primitive, skin, material or incomplete morph domains retain compatibility.";
            }
            foreach (var vertex in primitive.Vertices)
            {
                token.ThrowIfCancellationRequested();
                if (vertex.PsxPacketColor is not null || vertex.PsxPrimitiveFlags != Vector3.Zero ||
                    vertex.TextureWibble is not null || vertex.ColourPulseChannel != 0 ||
                    ((restOnly || document.NativeSource is not GbaModelNativeSource) && vertex.PsxDynamicLighting is not null))
                {
                    return "GBA vertex rendering extensions retain compatibility.";
                }
            }
        }
        return null;
    }

    /// <summary>Copies the admitted original primitive domains for either static rest or complete morph presentation.</summary>
    /// <param name="mesh">The original single mesh, retaining its material grouping and corner order.</param>
    /// <param name="token">Cancels each primitive, vertex and target copy.</param>
    /// <param name="light">Optional THPS2 palette treatment for inspection artwork.</param>
    /// <returns>Independent Shared primitive snapshots without smoothing, welding or target pruning.</returns>
    private static List<ScenePrimitive> CopyPrimitives(ModelMesh mesh, CancellationToken token, GbaSkaterInspectionLight? light = null)
    {
        var primitives = new List<ScenePrimitive>(mesh.Primitives.Count);
        foreach (var primitive in mesh.Primitives)
        {
            token.ThrowIfCancellationRequested();
            primitives.Add(new ScenePrimitive(primitive.Name, CopyVertices(primitive, token, light),
                primitive.Indices, primitive.MaterialIndex, SceneColorEncoding.FloatingPoint,
                primitive.MorphTargets is { } targets ? CopyTargets(targets, token) : null));
        }
        return primitives;
    }

    /// <summary>Copies original admitted material values and prepared-page bindings without selecting a new appearance.</summary>
    /// <param name="document">The original document whose material order is authoritative.</param>
    /// <param name="token">Cancels each material copy.</param>
    /// <param name="displayPalette">Converts the THPS2 outfit's display RGB to linear native material factors.</param>
    /// <param name="useVertexShades">The selected palette colors are already supplied by the inspected vertices.</param>
    /// <returns>Independent Shared material declarations in their original order.</returns>
    private static List<SceneMaterial> CopyMaterials(ModelDocument document, CancellationToken token,
        bool displayPalette = false, bool useVertexShades = false)
    {
        var materials = new List<SceneMaterial>(document.Materials.Count);
        foreach (var material in document.Materials)
        {
            token.ThrowIfCancellationRequested();
            SceneTextureBinding? texture = material.TextureIndex is { } textureIndex
                ? new SceneTextureBinding(textureIndex, textureIndex) : null;
            var alphaMode = material.AlphaMode == ModelAlphaMode.Mask ? SceneAlphaMode.Mask : SceneAlphaMode.Opaque;
            var baseColor = displayPalette ? PsxGeometryHelpers.DisplayRgbToLinear(material.BaseColor) : material.BaseColor;
            if (useVertexShades)
            {
                baseColor = new Vector4(1f, 1f, 1f, material.BaseColor.W);
            }
            materials.Add(new SceneMaterial(material.Name, baseColor, texture, alphaMode: alphaMode,
                alphaCutoff: material.AlphaCutoff, doubleSided: material.DoubleSided, unlit: material.Unlit));
        }
        return materials;
    }

    /// <summary>Identifies the prepared rest geometry and its original appearance.</summary>
    private static string RestSourceExtras(ModelNativeSource native, bool inspectionLight)
    {
        if (ProSourceExtras(native, clipIndex: null) is { } extras) return extras;
        if (native is ZodiacRiderNativeSource zodiac)
        {
            return SceneJson.Serialize(new JsonObject
            {
                ["neversoftZodiacModelIndex"] = 0,
                ["neversoftZodiacOutfitIndex"] = zodiac.OutfitIndex,
                ["neversoftZodiacBoardIndex"] = 0,
                ["neversoftZodiacClipIndex"] = zodiac.ClipIndex
            });
        }
        if (native is GbaModelNativeSource skater)
        {
            return SceneJson.Serialize(new JsonObject
            {
                ["neversoftGbaSourceFamily"] = "thps2-skater",
                ["neversoftGbaCharacterIndex"] = skater.CharacterIndex,
                ["neversoftGbaOutfit"] = skater.Outfit,
                ["neversoftGbaFrameIndex"] = GbaModelGeometryWriter.StaticFrame,
                ["neversoftGbaLighting"] = inspectionLight ? "inspection-outfit-ramp" : "outfit-middle-shade",
                ["neversoftGbaCoordinatePolicy"] = CoordinatePolicy
            });
        }
        return SceneJson.Serialize(new JsonObject
        {
            ["neversoftGbaSourceFamily"] = "thps3-rider",
            ["neversoftGbaPosePolicy"] = "Retains parser rest geometry; no engine idle or actor portrait is inferred.",
            ["neversoftGbaTexturePolicy"] = GbaThps3RiderGeometryWriter.TexturePolicy,
            ["neversoftGbaCoordinatePolicy"] = CoordinatePolicy
        });
    }

    /// <summary>Retains source-family identity and the selected clip without inventing THPS3 character or outfit bindings.</summary>
    /// <param name="native">The original source family already checked by document admission.</param>
    /// <param name="clipIndex">The exact source clip selected by the owning preview request.</param>
    /// <returns>Owned JSON identifying normalization and any explicitly selected appearance policy.</returns>
    private static string SourceExtras(ModelNativeSource native, int clipIndex)
    {
        if (ProSourceExtras(native, clipIndex) is { } extras) return extras;
        if (native is ZodiacRiderNativeSource)
        {
            return RestSourceExtras(native, inspectionLight: false);
        }
        if (native is GbaModelNativeSource skater)
        {
            return SceneJson.Serialize(new JsonObject
            {
                ["neversoftGbaCharacterIndex"] = skater.CharacterIndex,
                ["neversoftGbaOutfit"] = skater.Outfit,
                ["neversoftGbaClipIndex"] = clipIndex,
                ["neversoftGbaCoordinatePolicy"] = CoordinatePolicy
            });
        }
        return SceneJson.Serialize(new JsonObject
        {
            ["neversoftGbaSourceFamily"] = "thps3-rider",
            ["neversoftGbaClipIndex"] = clipIndex,
            ["neversoftGbaTexturePolicy"] = GbaThps3RiderGeometryWriter.TexturePolicy,
            ["neversoftGbaCoordinatePolicy"] = CoordinatePolicy
        });
    }

    private static string? ProSourceExtras(ModelNativeSource native, int? clipIndex)
    {
        if (native is GbaDhjRiderNativeSource downhill)
        {
            return SceneJson.Serialize(new JsonObject
            {
                ["neversoftGbaSourceFamily"] = "downhill-jam-rider",
                ["neversoftGbaCharacterIndex"] = downhill.Rider.Index,
                ["neversoftGbaModelResource"] = downhill.Skin.ResourceIndex - 1,
                ["neversoftGbaSkinResource"] = downhill.Skin.ResourceIndex,
                ["neversoftGbaPalettePolicy"] = downhill.HasUnboundPalette
                    ? "The _unbound flat material shows neutral gray for a palette slot outside this rider's 48 colors."
                    : downhill.Rider.Index >= 10 ? "Stored custom-body palette, before player color selection." : "Original rider palette.",
                ["neversoftGbaClipIndex"] = downhill.PoseClip,
                ["neversoftGbaCoordinatePolicy"] = "Posed rider (x,-z,-y)*2 in Y-up presentation space."
            });
        }
        var (family, index) = native switch
        {
            GbaThps3RiderNativeSource { Pro: { } pro } => ("thps3-rider", pro.Index),
            GbaThps4RiderNativeSource { Pro: { } pro } => ("thps4-rider", pro.Index),
            GbaS3DNativeSource { Pro: { } pro } => ("s3d-v11-pro", pro.Index),
            _ => (null, 0)
        };
        if (family is null) return null;
        var data = new JsonObject
        {
            ["neversoftGbaSourceFamily"] = family,
            ["neversoftGbaCharacterIndex"] = index,
            ["neversoftGbaCoordinatePolicy"] = CoordinatePolicy
        };
        if (clipIndex is int clip) data["neversoftGbaClipIndex"] = clip;
        else data["neversoftGbaFrameIndex"] = 0;
        return SceneJson.Serialize(data);
    }

    /// <summary>Copies original vertex components in their exact corner order without smoothing or welding.</summary>
    /// <param name="primitive">The admitted original primitive.</param>
    /// <param name="token">Cancels each vertex before Shared takes its immutable snapshot.</param>
    /// <param name="light">Optional THPS2 inspection shade selector.</param>
    /// <returns>Original position, normal, color and UV values in the source vertex domain.</returns>
    private static IEnumerable<SceneVertex> CopyVertices(ModelPrimitive primitive, CancellationToken token, GbaSkaterInspectionLight? light)
    {
        foreach (var vertex in primitive.Vertices)
        {
            token.ThrowIfCancellationRequested();
            var color = light?.VertexColor(vertex, primitive.MaterialIndex) ?? vertex.Color;
            yield return new SceneVertex(vertex.Position, vertex.Normal, color, vertex.TexCoord);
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
