// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text.Json.Nodes;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Copies already emitted PSX v6 geometry, standard skins and selected ordinary animation channels into Shared.</summary>
/// <remarks>
/// This structural conversion does not admit native preview or qualify game rendering. Prepared portable colors,
/// PNG variants and surfaces remain unchanged; they do not restore source blend equations or per-face dynamic
/// lighting evaluation. Explicitly attributed lighting modes are retained as typed source data, not interpreted here.
/// In particular, material Unlit is not evidence of the original v6 lighting path. Source decoding,
/// visibility selection, character assembly and parent-compensated animation remain the existing parser's work.
/// </remarks>
internal static class PsxV6SceneAdapter
{
    /// <summary>Identifies the unnormalized per-corner source lighting boolean without assigning a rendering policy.</summary>
    internal const string DynamicLightingSemantic = "neversoft.psx.v6.dynamic-lighting";

    /// <summary>Transforms one emitted v6 document without serialization, source mutation or animation reinterpretation.</summary>
    /// <param name="document">The caller-owned parser result, including its exact prepared companion occurrences.</param>
    /// <param name="sourceIdentity">An exact caller-supplied identity, never inferred from names or checksums.</param>
    /// <param name="scene">The fully validated owned snapshot, or null when a capability is not mapped.</param>
    /// <param name="unsupportedReason">A capability refusal, or null after complete transformation.</param>
    /// <param name="cancellationToken">Cancels copying and final structural validation before publication.</param>
    /// <returns>True only after all mapped source domains have been copied and validated.</returns>
    /// <exception cref="ArgumentNullException">The source document is null.</exception>
    /// <exception cref="InvalidDataException">Mapped source references, numeric values or animation layouts are malformed.</exception>
    /// <exception cref="OperationCanceledException">The copy is canceled; no partial scene is published.</exception>
    internal static bool TryAdapt(ModelDocument document, string? sourceIdentity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken = default) =>
        TryAdaptCore(document, sourceIdentity, 6, false, false, out scene, out unsupportedReason, cancellationToken);

    /// <summary>Adds only the native viewer's surface clock after the rigid v6 profile has admitted the source.</summary>
    /// <param name="document">The unchanged original document, with no authored geometry animation.</param>
    /// <param name="sourceIdentity">The exact caller-supplied source identity.</param>
    /// <param name="scene">The owned native presentation, or null after refusal.</param>
    /// <param name="unsupportedReason">An explicit unmapped-domain reason.</param>
    /// <param name="cancellationToken">Cancels copying and validation.</param>
    /// <returns>True after the source copy and any native-only surface clock are validated.</returns>
    internal static bool TryAdaptV6Native(ModelDocument document, string? sourceIdentity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken = default) =>
        TryAdaptCore(document, sourceIdentity, 6, true, false, out scene, out unsupportedReason, cancellationToken);

    /// <summary>Copies the admitted rigid PS1 packet profile, retaining packet colors and original primitive flags.</summary>
    /// <param name="document">The source after PS1 packet capability admission.</param>
    /// <param name="revision">The admitted source revision.</param>
    /// <param name="sourceIdentity">The exact caller-supplied source identity.</param>
    /// <param name="scene">The independently owned scene, or null after refusal.</param>
    /// <param name="unsupportedReason">An unmapped source-domain reason.</param>
    /// <param name="cancellationToken">Cancels source copying.</param>
    /// <param name="stillFrame">
    ///     Keeps colour pulses and texture wibbles: as their stored colours and coordinates for one picture, or, with
    ///     <paramref name="surfaces" />, as the start of the animation the packet route draws.
    /// </param>
    /// <param name="surfaces">
    ///     The admitted surface table and corner streams of an interactive view, or null; with it the scene carries the
    ///     table, the streams and the presentation clock that keeps the view drawing.
    /// </param>
    /// <returns>True only after complete structural validation.</returns>
    internal static bool TryAdaptPacketStatic(ModelDocument document, string? sourceIdentity, ushort revision,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken = default, bool stillFrame = false, PsxPacketSurfaceEffects? surfaces = null) =>
        TryAdaptCore(document, sourceIdentity, revision, false, stillFrame, out scene, out unsupportedReason, cancellationToken,
            surfaces);

    /// <summary>Shares source-preserving structural copying between explicitly selected revision profiles.</summary>
    /// <param name="document">The original emitted document.</param>
    /// <param name="sourceIdentity">The unchanged exact source identity.</param>
    /// <param name="revision">Selects the original revision and its corner attributes.</param>
    /// <param name="nativeSurfaceClock">Adds the viewer clock only to an admitted rigid native presentation.</param>
    /// <param name="stillFrame">Lets a packet scene keep animated surfaces at their stored state.</param>
    /// <param name="scene">The completed owned scene, or null after refusal.</param>
    /// <param name="unsupportedReason">An explicit unmapped-domain reason.</param>
    /// <param name="cancellationToken">Cancels copying and final validation.</param>
    /// <param name="surfaces">A packet scene's admitted surface table and corner streams, or null.</param>
    /// <returns>True only after the complete structural copy succeeds.</returns>
    private static bool TryAdaptCore(ModelDocument document, string? sourceIdentity, ushort revision, bool nativeSurfaceClock,
        bool stillFrame, [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken, PsxPacketSurfaceEffects? surfaces = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        scene = null;
        var packetProfile = revision != 6;
        PsxNativeColourPulse? pulses = null;
        if (!packetProfile && !PsxNativeColourPulse.TryReadSource(document, out pulses, out unsupportedReason, cancellationToken))
            return false;
        unsupportedReason = UnsupportedReason(document, revision, pulses is not null, packetProfile && stillFrame,
            cancellationToken);
        if (unsupportedReason is not null)
        {
            return false;
        }
        if (nativeSurfaceClock && (document.Skeletons.Count != 0 || document.Animations.Count != 0))
        {
            unsupportedReason = "The surface-color clock requires a rigid scene without authored geometry animation.";
            return false;
        }

        var meshSkins = MeshSkinIndices(document, cancellationToken);
        var (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(document, true, cancellationToken);
        if (packetProfile)
        {
            // The existing PS1 compatibility renderer explicitly uses level-zero nearest sampling.
            for (var index = 0; index < samplers.Count; index++)
            {
                var sampler = samplers[index];
                samplers[index] = new SceneSampler(sampler.WrapU, sampler.WrapV,
                    SceneTextureFilter.Nearest, SceneTextureFilter.Nearest);
            }
        }
        // A semi-transparent PS1 group draws its texture as decoded, not the portable alpha bake.
        var blendImages = packetProfile
            ? PsxPacketBlend.AppendRuntimeImages(document, images, samplers, cancellationToken)
            : null;
        var materials = CopyMaterials(document, blendImages, cancellationToken);
        var meshes = CopyMeshes(document, materials, revision, pulses is not null, cancellationToken, surfaces);
        var (nodes, skins, jointNodes, roots) = CopyHierarchy(document, meshSkins, cancellationToken,
            packetProfile ? PsxPacketOverlay.Separations(document, cancellationToken) : null);
        if (packetProfile)
        {
            PsxSceneSky.Present(nodes, document);
            PsxSceneSky.BindBackgroundMaterials(materials, meshes, document);
        }
        var scenes = NeutralSceneCopy.Scenes(document).Select(source =>
            new SceneDefinition(source.Name, source.RootNodeIndices.Concat(roots))).ToArray();
        var animations = CopyAnimations(document, jointNodes, cancellationToken);
        if (nativeSurfaceClock && pulses is not null) animations = [PsxNativeColourPulse.CreatePresentationClock()];
        var extras = PsxStaticSceneClassification.Create(revision);
        if (pulses is not null) extras[PsxNativeColourPulse.ExtrasKey] = pulses.ToJson();
        // An interactive packet view's admitted pulses and wibbles: their table, and the clock that keeps it drawing.
        if (packetProfile && surfaces is not null)
        {
            animations = [PsxPacketSurfaceEffects.CreatePresentationClock()];
            extras[PsxPacketSurfaceEffects.ExtrasKey] = surfaces.ToJson();
        }
        PsxSpriteCornerScene.AddExtras(extras, document);
        if (packetProfile)
        {
            PsxSceneSky.AddExtras(extras, document);
        }
        // Groups that list their nodes become layer sets, which only the pose admission keeps.
        var layerSets = PsxSceneLayerSets.Create(document, cancellationToken);
        var candidate = new SharedModelDocument("PSX", document.Name, scenes, nodes, meshes, materials,
            images, samplers, animations, sourceIdentity: sourceIdentity, skins: skins,
            extrasJson: SceneJson.Serialize(extras), layerSets: layerSets);
        if (layerSets.Count != 0 ||
            meshes.Any(static mesh => mesh.Primitives.Any(static primitive => primitive.Attributes.Count != 0)))
        {
            _ = ScenePoseEvaluator.CreateRetainingSourceGeometry(candidate, cancellationToken: cancellationToken);
        }
        else
        {
            SceneValidation.Validate(candidate, cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
        scene = candidate;
        return true;
    }

    /// <summary>Declines unmapped domains instead of erasing their behavior during an otherwise valid copy.</summary>
    /// <param name="document">The borrowed emitted document; this check does not reparse native payloads.</param>
    /// <param name="revision">Selects the original packet or v6 lighting domain.</param>
    /// <param name="colourPulses">Whether complete prepared v6 pulse bindings have already been validated.</param>
    /// <param name="stillFrame">Whether a packet scene may keep pulses and wibbles at their stored state.</param>
    /// <param name="token">Cancels traversal of source metadata, geometry and channels.</param>
    /// <returns>An actionable capability reason, or null for the mapped structural subset.</returns>
    private static string? UnsupportedReason(ModelDocument document, ushort revision, bool colourPulses, bool stillFrame,
        CancellationToken token)
    {
        var packetProfile = revision != 6;
        var pulseData = colourPulses || stillFrame;
        if (document.SourceKind != ModelSourceKind.Psx ||
            document.NativeSource is not PsxNativeSource native || native.File.Version != revision)
        {
            return packetProfile ? $"Direct packet scene conversion requires an already emitted v{revision} PSX document."
                : "Direct PSX scene conversion requires an already emitted v6 PSX document.";
        }
        if (packetProfile && (document.Skeletons.Count != 0 || document.Animations.Count != 0))
        {
            return "The PS1 packet profile is rigid and does not map skeletons or animation.";
        }
        // A PS1 visibility group without member nodes is a parse option: the emitted geometry already holds the
        // selected state, and the tabs list the groups from the parser's document. One with members becomes a layer set.
        // A packet level's framebuffer clear goes with the scene (PsxSceneSky).
        if (document.NativeMetadata.Any(metadata => !(pulseData && metadata is PsxColourPulseTableMetadata) &&
                !(packetProfile && metadata is PsxSkyBackdropMetadata)) ||
            (!packetProfile && PsxSceneLayerSets.HasParseOptionGroups(document)) ||
            document.PerspectiveCameras.Count != 0 || document.Nodes.Any(static node => node.NativeMetadata.Count != 0))
        {
            return "Native scene metadata, visibility controls and cameras require their existing PSX presentation.";
        }
        if (packetProfile && PsxSceneSky.SourceReason(document, token) is { } skyReason)
        {
            return skyReason;
        }
        if (document.Materials.Any(static material => material.NativeMetadata.Count != 0) ||
            document.Textures.Any(static texture => texture.NativePspMipLevels is not null || texture.PngBytes is not { Length: > 0 }))
        {
            return "Native material extensions, authored mip chains and unresolved images are not mapped by this adapter.";
        }
        if (packetProfile && PsxPacketBlend.SourceReason(document, token) is { } blendReason)
        {
            return blendReason;
        }
        // A sprite primitive needs the source of every vertex, the build's expansion constants and an unrotated node.
        if (packetProfile && PsxSpriteCornerScene.SourceReason(document, revision, token) is { } spriteReason)
        {
            return spriteReason;
        }
        if (document.Meshes.Count == 0 || document.Nodes.Count == 0)
        {
            return "Empty or skeleton-only PSX documents retain the existing conversion path.";
        }
        // A park's semi-transparent faces, split for the glTF viewer's sort, draw in the packet route by the build's
        // ordering table, which needs every drawn triangle's inputs (PsxSceneOrdering).
        var parkFaces = packetProfile && PsxSceneOrdering.HasParkFaces(document);
        if (parkFaces && PsxSceneOrdering.SourceReason(document, token) is { } orderingReason)
        {
            return "A park's faces draw by the ordering table, and " + orderingReason + ".";
        }
        foreach (var mesh in document.Meshes)
        {
            token.ThrowIfCancellationRequested();
            if (mesh.NativeMetadata.Any(metadata => !(parkFaces && metadata is PsxParkOrderingFace)) ||
                mesh.Primitives.Count == 0)
            {
                return "Native mesh metadata and empty meshes are not mapped by this adapter.";
            }
            if (packetProfile && PsxPacketOverlay.SourceReason(mesh) is { } overlayReason)
            {
                return overlayReason;
            }
            var palette = mesh.Primitives[0].Skin?.SkeletonIndex;
            foreach (var primitive in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                if (primitive.Topology != ModelPrimitiveTopology.Triangles ||
                    primitive.NativeMetadata.Any(metadata => !IsMappedPrimitiveMetadata(metadata, packetProfile, pulseData)) ||
                    primitive.MorphTargets is { Count: > 0 })
                {
                    return "Non-triangle topology, native primitive metadata and morph targets require their existing PSX path.";
                }
                if (primitive.Skin?.SkeletonIndex != palette)
                {
                    return "A mesh mixing rigid geometry or different skeleton palettes requires explicit source-preserving splitting.";
                }
                var lightingAttributed = primitive.Vertices.Length > 0 && primitive.Vertices[0].PsxDynamicLighting.HasValue;
                foreach (var vertex in primitive.Vertices)
                {
                    token.ThrowIfCancellationRequested();
                    if (vertex.PsxDynamicLighting.HasValue != lightingAttributed)
                    {
                        return "Partial v6 source lighting attribution requires explicit completion; unknown corners cannot be inferred.";
                    }
                    if ((!packetProfile && (vertex.PsxPacketColor.HasValue || vertex.PsxPrimitiveFlags != Vector3.Zero)) ||
                        (!stillFrame && vertex.TextureWibble.HasValue) || (!pulseData && vertex.ColourPulseChannel != 0))
                    {
                        return "Packet colors, surface wibbles and palette pulses require their application-specific attributes and clock.";
                    }
                }
            }
        }
        foreach (var skeleton in document.Skeletons)
        {
            token.ThrowIfCancellationRequested();
            if (skeleton.BindMode != ModelSkeletonBindMode.Standard)
            {
                return "Joint-local skin interpretation requires a separately mapped bind policy.";
            }
        }
        foreach (var animation in document.Animations)
        {
            token.ThrowIfCancellationRequested();
            if (animation.NativePspPose is not null || animation.MorphChannel is not null || animation.Channels.Count == 0)
            {
                return "Native pose, morph-only and channel-free clips are not mapped by this adapter.";
            }
            foreach (var channel in animation.Channels)
            {
                token.ThrowIfCancellationRequested();
                if (channel.Interpolation is not (ModelAnimationInterpolation.Linear or ModelAnimationInterpolation.Step))
                {
                    return "Only already emitted linear and step channels have an explicit source value layout here.";
                }
                var bone = ChannelBone(document, channel);
                if (!TryExactComponents(bone.LocalTransform, out _))
                {
                    return "An animated bone requires exact authored TRS components without approximating its bind matrix.";
                }
            }
        }
        return null;
    }

    /// <summary>Recognizes primitive metadata whose meaning the selected profile keeps.</summary>
    /// <param name="metadata">One emitted declaration.</param>
    /// <param name="packetProfile">Whether the PS1 packet route draws the scene.</param>
    /// <param name="pulseData">Whether colour pulse bindings are mapped or held at their stored colours.</param>
    /// <returns>
    ///     True for pulse bindings and, in a packet scene, for the glTF layer lift of a semi-transparent group, for
    ///     a coplanar overlay layer, for the two declarations of a sprite primitive and for a sky layer, whose node
    ///     becomes a sky node (<see cref="PsxSceneSky" />).
    /// </returns>
    /// <remarks>
    ///     The lift is already in the vertex positions; the declaration records it and draws nothing. An overlay
    ///     layer's separation moves its node; see <see cref="PsxPacketOverlay" />. A sprite primitive's corner
    ///     sources become two vertex streams, and its axis descriptor serves the glTF viewer alone; see
    ///     <see cref="PsxSpriteCornerScene.SourceReason" />, which refuses a sprite primitive the route cannot expand.
    /// </remarks>
    private static bool IsMappedPrimitiveMetadata(NativeRenderMetadata metadata, bool packetProfile, bool pulseData) =>
        (pulseData && metadata is PsxColourPulseMetadata) ||
        (packetProfile && metadata is PsxSemiTransparentLiftMetadata or MeshDrawOrderMetadata or
            PsxAxialBillboardMetadata or PsxSpriteCornerMetadata or PsxSkyRenderMetadata);

    /// <summary>Reads each mesh's common source palette without merging different per-primitive bindings.</summary>
    /// <param name="document">The document whose mixed-palette capability check has already passed.</param>
    /// <param name="token">Cancels palette traversal.</param>
    /// <returns>One original skeleton ordinal per skinned mesh, or null for rigid geometry.</returns>
    private static int?[] MeshSkinIndices(ModelDocument document, CancellationToken token)
    {
        var indices = new int?[document.Meshes.Count];
        for (var mesh = 0; mesh < indices.Length; mesh++)
        {
            token.ThrowIfCancellationRequested();
            var index = document.Meshes[mesh].Primitives[0].Skin?.SkeletonIndex;
            if (index is { } value && (uint)value >= (uint)document.Skeletons.Count)
            {
                throw new InvalidDataException("A PSX primitive refers to a missing skeleton.");
            }
            indices[mesh] = index;
        }
        return indices;
    }

    /// <summary>Copies prepared surface factors and exact image occurrences without inferring source lighting.</summary>
    /// <param name="document">The source surface and texture index domains.</param>
    /// <param name="blendImages">Runtime images of a packet scene's semi-transparent groups, or null for other profiles.</param>
    /// <param name="token">Cancels between surface occurrences.</param>
    /// <returns>Owned surface definitions followed by the historical default only when a primitive needs it.</returns>
    private static List<SceneMaterial> CopyMaterials(ModelDocument document, Dictionary<int, int>? blendImages,
        CancellationToken token)
    {
        var materials = new List<SceneMaterial>(document.Materials.Count);
        for (var index = 0; index < document.Materials.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var material = document.Materials[index];
            SceneTextureBinding? texture = null;
            if (material.TextureIndex is { } image)
            {
                if ((uint)image >= (uint)document.Textures.Count)
                {
                    throw new InvalidDataException("A PSX material refers to a missing image.");
                }
                texture = new SceneTextureBinding(image, image);
            }
            if (blendImages is not null && material.PsxBlend is { } blend)
            {
                materials.Add(PsxPacketBlend.CreateMaterial(material, blend,
                    blendImages.TryGetValue(index, out var runtimeImage) ? runtimeImage : null,
                    SourceIndex("material", index)));
                continue;
            }
            materials.Add(new SceneMaterial(material.Name, material.BaseColor, texture, Alpha(material.AlphaMode),
                material.AlphaCutoff, material.DoubleSided, material.Unlit, SourceIndex("material", index)));
        }
        if (document.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Any(primitive => (uint)primitive.MaterialIndex >= (uint)document.Materials.Count))
        {
            materials.Add(new SceneMaterial("default", Vector4.One, doubleSided: true));
        }
        return materials;
    }

    /// <summary>Copies exact corner and triangle domains with complete four-slot skin influences.</summary>
    /// <param name="document">The source mesh domain after capability checks.</param>
    /// <param name="materials">Copied surfaces including any required historical fallback.</param>
    /// <param name="revision">Copies packet colors and flags instead of the v6 lighting stream.</param>
    /// <param name="colourPulses">Retains the validated v6 one-based pulse code as an independent corner stream.</param>
    /// <param name="token">Cancels corner copying and influence allocation.</param>
    /// <param name="surfaces">Appends a packet primitive's surface-effect stream when it has one, or null.</param>
    /// <returns>Meshes in original order without smoothing, welding, triangulation or winding changes.</returns>
    private static SceneMesh[] CopyMeshes(ModelDocument document, List<SceneMaterial> materials,
        ushort revision, bool colourPulses, CancellationToken token, PsxPacketSurfaceEffects? surfaces = null)
    {
        var meshes = new SceneMesh[document.Meshes.Count];
        for (var meshIndex = 0; meshIndex < meshes.Length; meshIndex++)
        {
            token.ThrowIfCancellationRequested();
            var mesh = document.Meshes[meshIndex];
            var primitives = new ScenePrimitive[mesh.Primitives.Count];
            for (var index = 0; index < primitives.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var primitive = mesh.Primitives[index];
                var material = (uint)primitive.MaterialIndex < (uint)document.Materials.Count
                    ? primitive.MaterialIndex : materials.Count - 1;
                var vertices = NeutralSceneCopy.Vertices(primitive, index, null, token);
                if (revision != 6)
                {
                    // Compatibility colors can exceed one around the PS1's 128-neutral modulation.
                    // The packet shader consumes the exact COLOR1 stream, so unused portable COLOR0 is neutral.
                    vertices = vertices.Select(static vertex => vertex with { Color = Vector4.One });
                }
                primitives[index] = new ScenePrimitive(primitive.Name,
                    vertices, primitive.Indices, material,
                    SceneColorEncoding.FloatingPoint, extrasJson: SourceIndex("primitive", index),
                    skinInfluences: primitive.Skin is { } skin ? DffSkinnedSceneAdapter.CopyInfluences(skin, token) : null)
                {
                    Attributes = revision != 6
                        ? [.. PsxV3PacketAttributes.Copy(primitive, revision, token),
                            .. PsxPacketSurfaceEffects.CopyAttributes(surfaces, meshIndex, index)]
                        : colourPulses ? [.. LightingAttributes(primitive, token), PsxNativeColourPulse.CopyAttribute(primitive, token)]
                        : LightingAttributes(primitive, token)
                };
            }
            meshes[meshIndex] = new SceneMesh(mesh.Name, primitives, SourceIndex("mesh", meshIndex));
        }
        return meshes;
    }

    /// <summary>Retains a complete original v6 lighting domain without deriving it from colors or material buckets.</summary>
    /// <param name="primitive">The stable emitted corner domain after capability checks.</param>
    /// <param name="token">Cancels each bounded source-value copy.</param>
    /// <returns>One owned scalar UInt8 vertex stream, or no stream when source attribution is unavailable.</returns>
    /// <exception cref="InvalidDataException">The source loses attributed values before copying finishes.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The attribute exceeds the existing shared tuple or byte budget.</exception>
    private static SceneAttributeStream[] LightingAttributes(ModelPrimitive primitive, CancellationToken token)
    {
        if (primitive.Vertices.Length == 0 || !primitive.Vertices[0].PsxDynamicLighting.HasValue)
        {
            return [];
        }
        ArgumentOutOfRangeException.ThrowIfGreaterThan(primitive.Vertices.Length, SceneAttributeStream.DefaultMaximumCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(primitive.Vertices.Length, SceneAttributeStream.DefaultMaximumBytes);
        var values = new byte[primitive.Vertices.Length];
        for (var index = 0; index < values.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var lit = primitive.Vertices[index].PsxDynamicLighting ??
                throw new InvalidDataException("A PSX v6 corner lost its source lighting attribution.");
            values[index] = lit ? (byte)1 : (byte)0;
        }
        return [new SceneAttributeStream("dynamic-lighting", DynamicLightingSemantic, SceneAttributeDomain.Vertex,
            SceneAttributeComponentType.UInt8, 1, values.Length, values)];
    }

    /// <summary>Preserves original node indices and appends each exact armature palette beneath its own synthetic root.</summary>
    /// <param name="document">The borrowed node, bind and already compensated animation domains.</param>
    /// <param name="meshSkins">Original common skeleton ordinal for each mesh.</param>
    /// <param name="token">Cancels between original nodes and appended joints.</param>
    /// <param name="meshSeparations">A packet scene's overlay layer separation for each mesh, or null without overlays.</param>
    /// <returns>Complete nodes, skin palettes, joint-node maps and synthetic roots in skeleton order.</returns>
    internal static (SceneNode[] Nodes, SceneSkin[] Skins, int[][] JointNodes, int[] Roots) CopyHierarchy(
        ModelDocument document, int?[] meshSkins, CancellationToken token, Vector3[]? meshSeparations = null)
    {
        var nodes = new List<SceneNode>(document.Nodes.Count);
        for (var index = 0; index < document.Nodes.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var node = document.Nodes[index];
            if (node.MeshIndex is { } mesh && (uint)mesh >= (uint)meshSkins.Length)
            {
                throw new InvalidDataException("A PSX node refers to a missing mesh.");
            }
            var transform = meshSeparations is not null && node.MeshIndex is { } layer
                ? PsxPacketOverlay.Place(node.Transform, meshSeparations[layer])
                : node.Transform;
            nodes.Add(new SceneNode(node.Name, transform, node.ChildNodeIndices, node.MeshIndex,
                SourceIndex("node", index), node.MeshIndex is { } value ? meshSkins[value] : null));
        }
        var animated = document.Animations.SelectMany(static animation => animation.Channels)
            .Select(static channel => (channel.SkeletonIndex, channel.BoneIndex)).ToHashSet();
        var skins = new SceneSkin[document.Skeletons.Count];
        var jointNodes = new int[skins.Length][];
        var roots = new int[skins.Length];
        for (var skeletonIndex = 0; skeletonIndex < skins.Length; skeletonIndex++)
        {
            token.ThrowIfCancellationRequested();
            var skeleton = document.Skeletons[skeletonIndex];
            var root = nodes.Count;
            var firstJoint = checked(root + 1);
            var children = JointChildren(skeleton, firstJoint, token);
            roots[skeletonIndex] = root;
            nodes.Add(new SceneNode(skeleton.Name + "_root", skeleton.RootTransform, children[0],
                extrasJson: SourceIndex("skeleton", skeletonIndex)));
            jointNodes[skeletonIndex] = Enumerable.Range(firstJoint, skeleton.Bones.Count).ToArray();
            for (var boneIndex = 0; boneIndex < skeleton.Bones.Count; boneIndex++)
            {
                token.ThrowIfCancellationRequested();
                var bone = skeleton.Bones[boneIndex];
                var extras = SourceIndex("bone", boneIndex, bone.NativeChecksum);
                if (animated.Contains((skeletonIndex, boneIndex)))
                {
                    if (!TryExactComponents(bone.LocalTransform, out var components))
                    {
                        throw new InvalidDataException("An animated PSX bind lost its exact component representation.");
                    }
                    nodes.Add(new SceneNode(bone.Name, components, children[boneIndex + 1], extrasJson: extras));
                }
                else
                {
                    nodes.Add(new SceneNode(bone.Name, bone.LocalTransform, children[boneIndex + 1], extrasJson: extras));
                }
            }
            skins[skeletonIndex] = new SceneSkin(skeleton.Name, jointNodes[skeletonIndex],
                skeleton.Bones.Select(static bone => bone.InverseBindMatrix), root, SourceIndex("skeleton", skeletonIndex));
        }
        return (nodes.ToArray(), skins, jointNodes, roots);
    }

    /// <summary>Builds forward-reference-safe joint children while refusing malformed parent identities.</summary>
    /// <param name="skeleton">The exact source bone order and parent declarations.</param>
    /// <param name="firstJoint">The appended scene-node ordinal of source bone zero.</param>
    /// <param name="token">Cancels each parent reference.</param>
    /// <returns>Children of the synthetic root followed by children of each original bone.</returns>
    private static List<int>[] JointChildren(ModelSkeleton skeleton, int firstJoint, CancellationToken token)
    {
        var children = new List<int>[checked(skeleton.Bones.Count + 1)];
        for (var index = 0; index < children.Length; index++)
        {
            children[index] = [];
        }
        for (var index = 0; index < skeleton.Bones.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var parent = skeleton.Bones[index].ParentIndex;
            if (parent < -1 || parent >= skeleton.Bones.Count || parent == index)
            {
                throw new InvalidDataException("A PSX skeleton contains an invalid parent identity.");
            }
            children[parent + 1].Add(checked(firstJoint + index));
        }
        return children;
    }

    /// <summary>Copies selected local component channels without changing seconds, signs, interpolation or clip order.</summary>
    /// <param name="document">The already interpreted source clips.</param>
    /// <param name="jointNodes">Original skeleton/bone identities mapped to appended scene nodes.</param>
    /// <param name="token">Cancels before every complete immutable channel copy.</param>
    /// <returns>
    ///     Owned animation clips whose declared duration is the latest emitted key, or the source's whole-frame length
    ///     (the last frame held for one tick) when that is longer, as the GLB writer states it; no frame rate is
    ///     invented.
    /// </returns>
    internal static SceneAnimation[] CopyAnimations(ModelDocument document, int[][] jointNodes,
        CancellationToken token)
    {
        var animations = new SceneAnimation[document.Animations.Count];
        for (var index = 0; index < animations.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var animation = document.Animations[index];
            var tracks = new List<SceneTransformTrack>(animation.Channels.Count);
            float duration = 0;
            foreach (var channel in animation.Channels)
            {
                token.ThrowIfCancellationRequested();
                var property = channel.Property switch
                {
                    ModelAnimationProperty.Translation => SceneTransformProperty.Translation,
                    ModelAnimationProperty.Rotation => SceneTransformProperty.Rotation,
                    ModelAnimationProperty.Scale => SceneTransformProperty.Scale,
                    _ => throw new InvalidDataException("A PSX channel has an unknown transform component.")
                };
                tracks.Add(new SceneTransformTrack(jointNodes[channel.SkeletonIndex][channel.BoneIndex], property,
                    channel.Times, channel.Values, channel.Interpolation == ModelAnimationInterpolation.Step
                        ? SceneInterpolation.Step : SceneInterpolation.Linear));
                if (channel.Times.Length > 0)
                {
                    duration = Math.Max(duration, channel.Times[^1]);
                }
            }
            animations[index] = new SceneAnimation(animation.Name, [], SourceIndex("animation", index),
                transformTracks: tracks, durationSeconds: Math.Max(animation.DurationSeconds ?? 0f, duration));
        }
        return animations;
    }

    /// <summary>Resolves a channel's exact original bone and refuses invalid references before component inspection.</summary>
    /// <param name="document">The source skeleton domain.</param>
    /// <param name="channel">The already selected source channel.</param>
    /// <returns>The original target bone, never a name-based substitute.</returns>
    private static ModelBone ChannelBone(ModelDocument document, ModelAnimationChannel channel)
    {
        if ((uint)channel.SkeletonIndex >= (uint)document.Skeletons.Count ||
            (uint)channel.BoneIndex >= (uint)document.Skeletons[channel.SkeletonIndex].Bones.Count)
        {
            throw new InvalidDataException("A PSX animation channel refers to a missing skeleton or bone.");
        }
        return document.Skeletons[channel.SkeletonIndex].Bones[channel.BoneIndex];
    }

    /// <summary>Declares component bases only when recomposition preserves every stored matrix coefficient exactly.</summary>
    /// <param name="matrix">The emitted local bind, not a raw game transform.</param>
    /// <param name="components">Exact components on success; otherwise the default value.</param>
    /// <returns>False when decomposition would approximate shear, singular axes or floating-point coefficients.</returns>
    internal static bool TryExactComponents(Matrix4x4 matrix, out SceneTrs components)
    {
        components = default;
        if (!ModelTransformDecomposition.TryDecomposeFiniteAffine(matrix, out var scale, out var rotation,
                out var translation))
        {
            return false;
        }
        components = new SceneTrs(translation, rotation, scale);
        return components.ToMatrix() == matrix;
    }

    /// <summary>Retains an element's source index independently of duplicate labels and appended joint nodes.</summary>
    /// <param name="domain">The original element domain within the emitted document.</param>
    /// <param name="index">The exact zero-based source occurrence.</param>
    /// <param name="checksum">An optional original native identifier, retained even when zero.</param>
    /// <returns>Owned invariant JSON metadata without serializing application objects.</returns>
    private static string SourceIndex(string domain, int index, uint? checksum = null) => SceneJson.Serialize(new JsonObject
    {
        ["neversoftSource"] = new JsonObject { ["domain"] = domain, ["index"] = index, ["nativeChecksum"] = checksum }
    });

    /// <summary>Maps the existing prepared alpha declaration without interpreting PSX blend equations.</summary>
    /// <param name="mode">The portable source surface mode.</param>
    /// <returns>The corresponding Shared surface mode.</returns>
    private static SceneAlphaMode Alpha(ModelAlphaMode mode) => mode switch
    {
        ModelAlphaMode.Opaque => SceneAlphaMode.Opaque,
        ModelAlphaMode.Mask => SceneAlphaMode.Mask,
        ModelAlphaMode.Blend => SceneAlphaMode.Blend,
        _ => throw new InvalidDataException("A PSX material has an unknown alpha mode.")
    };
}
