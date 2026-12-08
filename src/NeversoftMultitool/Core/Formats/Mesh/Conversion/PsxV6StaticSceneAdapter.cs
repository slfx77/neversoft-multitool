// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Media.Images;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Admits separate rigid source-unlit v6 and PS1 packet profiles with opaque surfaces or textured cutouts.</summary>
/// <remarks>
/// The existing adapter owns structural copying and validation. This profile does not lower source effects,
/// infer lighting from portable materials, or discard unused resources to manufacture eligibility. Retained
/// images retain their prepared pixels, sampling and alpha coverage. Nonneutral materials and unsupported source
/// state keep the original compatibility path available. The PS1 packet entry points retain complete packet data
/// and use the existing compatibility renderer's nearest-sampled opaque PS1 arithmetic. A PS1 lit face arrives with
/// the engine light already multiplied into its packet colour by the writer.
/// </remarks>
internal static class PsxV6StaticSceneAdapter
{
    // Native preview capability bounds, not limits on the PSX source format or compatibility exporter.
    private const int MaximumEncodedImageBytes = 64 * 1024 * 1024;
    private const int MaximumImagePixels = 16 * 1024 * 1024;
    private const int MaximumImageEdge = 16384;
    private static readonly ImageFramePolicy ImagePolicy = new(MaximumImagePixels, MaximumImageEdge, 1,
        3L * MaximumImagePixels * 4);

    /// <summary>Copies an already emitted document only when its complete retained domains fit the static profile.</summary>
    /// <param name="source">The original parser output, borrowed without mutation or additional source reads.</param>
    /// <param name="identity">The caller's exact source identity, preserved without filename inference.</param>
    /// <param name="scene">An independently owned admitted scene, or null after a capability refusal.</param>
    /// <param name="unsupportedReason">An explicit capability reason, or null after successful admission.</param>
    /// <param name="cancellationToken">Cancels source inspection, structural copying and final validation.</param>
    /// <returns>True only for the complete static, source-unlit and prepared-surface profile.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="InvalidDataException">A mapped geometry or numeric domain is malformed.</exception>
    /// <exception cref="OperationCanceledException">Admission was canceled; no partial scene is published.</exception>
    internal static bool TryAdaptForNativePreview(ModelDocument source, string? identity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken = default) =>
        TryAdaptCore(source, identity, 6, false, out scene, out unsupportedReason, cancellationToken);

    /// <summary>Admits only rigid source-unlit v3 geometry with complete packet data and opaque or binary-cutout surfaces.</summary>
    /// <param name="source">The unchanged parser result and its original v3 declarations.</param>
    /// <param name="identity">The exact original source identity.</param>
    /// <param name="scene">The independently owned scene, or null after refusal.</param>
    /// <param name="unsupportedReason">An explicit unsupported-domain reason.</param>
    /// <param name="cancellationToken">Cancels admission and copying.</param>
    /// <param name="stillFrame">Keeps pulses and wibbles at their stored state for one picture, not as their build runs them.</param>
    /// <returns>True only after v3 packet-domain and geometry validation.</returns>
    internal static bool TryAdaptV3ForNativePreview(ModelDocument source, string? identity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken = default, bool stillFrame = false) =>
        TryAdaptCore(source, identity, 3, stillFrame, out scene, out unsupportedReason, cancellationToken);

    /// <summary>Admits original rigid v4 packet geometry with resolved texture rectangles.</summary>
    /// <param name="source">The unchanged parser result and its original v4 declarations.</param>
    /// <param name="identity">The exact original source identity.</param>
    /// <param name="scene">The independently owned scene, or null after refusal.</param>
    /// <param name="unsupportedReason">An explicit unsupported-domain reason.</param>
    /// <param name="cancellationToken">Cancels admission and copying.</param>
    /// <param name="stillFrame">Keeps pulses and wibbles at their stored state for one picture, not as their build runs them.</param>
    /// <returns>True only after v4 packet-domain and geometry validation.</returns>
    internal static bool TryAdaptV4ForNativePreview(ModelDocument source, string? identity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken = default, bool stillFrame = false) =>
        TryAdaptCore(source, identity, 4, stillFrame, out scene, out unsupportedReason, cancellationToken);

    /// <summary>Combines source admission, the existing structural copy and independent immutable validation.</summary>
    /// <param name="source">The original parser result.</param>
    /// <param name="identity">The exact caller-supplied source identity.</param>
    /// <param name="revision">The expected original revision, selecting the packet or v6 rendering profile.</param>
    /// <param name="stillFrame">Lets a packet scene keep animated surfaces at their stored state for one picture.</param>
    /// <param name="scene">The completed scene, or null after refusal.</param>
    /// <param name="unsupportedReason">An unmapped-domain reason.</param>
    /// <param name="cancellationToken">Cancels source admission and copying.</param>
    /// <returns>True only after the entire selected profile validates.</returns>
    private static bool TryAdaptCore(ModelDocument source, string? identity, ushort revision, bool stillFrame,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        scene = null;
        stillFrame &= revision != 6;
        // Every other refusal comes first, with a packet file's pulses and wibbles taken as kept; only then are they
        // admitted, as stored for a still or as the build runs them for an interactive view.
        unsupportedReason = UnsupportedReason(source, revision, revision != 6, cancellationToken);
        if (unsupportedReason is not null)
        {
            return false;
        }
        if (!PsxPacketSurfaceAdmission.TryAdmit(source, revision, stillFrame, out var surfaces, out var keepsSurfaces,
                out unsupportedReason, cancellationToken))
        {
            return false;
        }
        var copied = revision != 6
            ? PsxV6SceneAdapter.TryAdaptPacketStatic(source, identity, revision, out var candidate, out unsupportedReason,
                cancellationToken, keepsSurfaces, surfaces)
            : PsxV6SceneAdapter.TryAdaptV6Native(source, identity, out candidate, out unsupportedReason, cancellationToken);
        if (!copied)
        {
            return false;
        }
        ValidateSceneCore(candidate!, revision, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        scene = candidate!;
        return true;
    }

    /// <summary>Checks the exact immutable descriptor again before an application-owned native route accepts it.</summary>
    /// <param name="scene">The complete retained scene; names and portable Unlit flags do not establish source lighting.</param>
    /// <param name="cancellationToken">Cancels provenance, capability and strict geometry validation.</param>
    /// <exception cref="ArgumentNullException">The scene is null.</exception>
    /// <exception cref="InvalidDataException">A source declaration is malformed or outside this native profile.</exception>
    /// <exception cref="OperationCanceledException">Validation was canceled.</exception>
    /// <remarks>Retaining source attributes does not relax existing color, normal, transform or index checks.</remarks>
    internal static void ValidateScene(SharedModelDocument scene, CancellationToken cancellationToken = default) =>
        ValidateSceneCore(scene, 6, cancellationToken);

    /// <summary>Validates the immutable v3 classification and full packet domain before native preparation.</summary>
    /// <param name="scene">The exact immutable scene retained by its source owner.</param>
    /// <param name="cancellationToken">Cancels image, packet and geometry validation.</param>
    internal static void ValidateV3Scene(SharedModelDocument scene, CancellationToken cancellationToken = default) =>
        ValidateSceneCore(scene, 3, cancellationToken);

    /// <summary>Validates original v4 source attribution before allocating GPU resources.</summary>
    internal static void ValidateV4Scene(SharedModelDocument scene, CancellationToken cancellationToken = default) =>
        ValidateSceneCore(scene, 4, cancellationToken);

    /// <summary>Validates common static geometry and the explicitly selected per-corner source interpretation.</summary>
    /// <param name="scene">The immutable owned scene.</param>
    /// <param name="revision">The source revision whose stream semantics and classification must agree.</param>
    /// <param name="cancellationToken">Cancels bounded image and geometry checks.</param>
    private static void ValidateSceneCore(SharedModelDocument scene, ushort revision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scene);
        cancellationToken.ThrowIfCancellationRequested();
        var packetProfile = revision != 6;
        if (!PsxStaticSceneClassification.Matches(scene, revision))
        {
            throw new InvalidDataException(packetProfile
                ? $"The static packet route requires the explicit PSX v{revision} adapter classification."
                : "The static PSX route requires the explicit PSX v6 adapter classification.");
        }
        var pulses = PsxNativeColourPulse.ReadScene(scene, cancellationToken);
        if (packetProfile && pulses is not null)
            throw new InvalidDataException("PS1 packet rendering requires a static color palette.");
        if (pulses is not null) PsxNativeColourPulse.ValidatePresentationClock(scene);
        // A packet scene's own surface table and clock, which its per-frame corner streams are drawn from.
        var surfaces = packetProfile ? PsxPacketSurfaceEffects.ReadScene(scene, cancellationToken) : null;
        if (surfaces is not null)
        {
            PsxPacketSurfaceEffects.ValidatePresentationClock(scene);
        }
        if (scene.Skins.Count != 0 ||
            (pulses is null && surfaces is null && scene.Animations.Count != 0) || scene.NativeStates.Count != 0 || scene.LayerSets.Count != 0 ||
            scene.Palettes.Count != 0 || scene.Cameras.Count != 0 || scene.ReflectedFaces is not null ||
            scene.Units is not null || scene.SourceBasis is not null || scene.Meshes.Count == 0 || scene.Nodes.Count == 0)
        {
            throw new InvalidDataException("The static PSX route does not admit skins, animation or additional source presentation state.");
        }
        // A semi-transparent group's image keeps the decoder's STP marks in alpha; only solid surfaces need hard alpha.
        var solidImages = new bool[scene.Images.Count];
        foreach (var material in scene.Materials)
        {
            if (material.Texture is { } binding && (uint)binding.ImageIndex < (uint)solidImages.Length &&
                !(packetProfile && PsxPacketBlend.IsDeclared(material)))
            {
                solidImages[binding.ImageIndex] = true;
            }
        }
        var imageAlpha = new ImageAlphaFacts[scene.Images.Count];
        var imageSize = new (int Width, int Height)[scene.Images.Count];
        for (var imageIndex = 0; imageIndex < scene.Images.Count; imageIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var image = scene.Images[imageIndex];
            if (image.Source is not null || image.MipLevels.Count != 0 ||
                image.ByteLength is <= 0 or > MaximumEncodedImageBytes)
            {
                throw new InvalidDataException("The static PSX route requires bounded prepared level-zero PNG images without authored mips.");
            }
            imageAlpha[imageIndex] = ReadImageAlpha(image.CopyContent(), out imageSize[imageIndex], cancellationToken);
            if (packetProfile && solidImages[imageIndex] && imageAlpha[imageIndex].HasSoftAlpha)
            {
                throw new InvalidDataException("PS1 packet rendering requires opaque or binary-cutout texels on solid surfaces.");
            }
        }
        foreach (var sampler in scene.Samplers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsSupportedSampler(sampler) || (packetProfile &&
                (sampler.MinFilter != SceneTextureFilter.Nearest || sampler.MagFilter != SceneTextureFilter.Nearest)))
            {
                throw new InvalidDataException("The static PSX route requires supported wrapping and level-zero nearest or linear sampling.");
            }
        }
        foreach (var material in scene.Materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (packetProfile && PsxPacketBlend.IsDeclared(material))
            {
                if (!IsPlainMaterial(material, true) || !HasSemiTransparentBinding(material, scene))
                {
                    throw new InvalidDataException("A PS1 semi-transparent surface requires a neutral-white unlit declaration with a resolved nearest image.");
                }
                continue;
            }
            if (!IsPlainMaterial(material) || !HasSupportedSceneCoverage(material, scene, imageAlpha))
            {
                throw new InvalidDataException("The static PSX route requires neutral-white unlit opaque surfaces or resolved textured cutouts without effects.");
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
        // A v3 or v4 sprite primitive carries two more streams, which PsxV3PacketAttributes validates with its packets.
        PsxSpriteCornerScene.ValidateScene(scene, revision, cancellationToken);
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
                var surfaceStream = surfaces is not null && PsxPacketSurfaceEffects.IsDeclared(primitive) ? 1 : 0;
                if (primitive.MaterialIndex is not { } material || (uint)material >= (uint)scene.Materials.Count ||
                    primitive.SkinInfluences is not null || primitive.MorphTargets.Count != 0 ||
                    primitive.Tangents is not null || primitive.AdditionalTextureCoordinates.Count != 0 ||
                    primitive.Faces is not null || primitive.PointIndices is not null ||
                    primitive.PrimaryColorAttributeIndex is not null || primitive.Purpose != ScenePrimitivePurpose.Render ||
                    primitive.NormalMode != SceneNormalMode.Vertex || primitive.Vertices.Count == 0 ||
                    primitive.Indices.Count == 0 ||
                    (primitive.Attributes.Count - surfaceStream != (packetProfile || pulses is not null ? 2 : 1) &&
                     !(PsxSpriteCornerStreams.IsEstablishedRevision(revision) && PsxSpriteCornerStreams.IsDeclared(primitive))))
                {
                    throw new InvalidDataException(packetProfile
                        ? "The PS1 packet route requires material-bound ordinary triangles with complete packet color and flag streams."
                        : "The static PSX route requires explicitly material-bound ordinary triangles with one source lighting stream.");
                }
                if (packetProfile)
                {
                    var binding = scene.Materials[material].Texture;
                    var bound = binding is { } texture && (uint)texture.ImageIndex < (uint)imageSize.Length &&
                                (uint)texture.SamplerIndex < (uint)scene.Samplers.Count
                        ? texture
                        : (SceneTextureBinding?)null;
                    PsxV3PacketAttributes.Validate(primitive, binding is not null,
                        bound is { } sized ? imageSize[sized.ImageIndex] : default,
                        bound is { } u && scene.Samplers[u.SamplerIndex].WrapU == SceneTextureWrap.Repeat,
                        bound is { } v && scene.Samplers[v.SamplerIndex].WrapV == SceneTextureWrap.Repeat,
                        revision, cancellationToken);
                    if (surfaceStream != 0)
                    {
                        surfaces!.ValidateAttribute(primitive, cancellationToken);
                    }
                    continue;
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
                pulses?.ValidateAttribute(primitive, 1, cancellationToken);
            }
        }
        _ = ScenePoseEvaluator.CreateRetainingSourceGeometry(scene, cancellationToken: cancellationToken);
    }

    /// <summary>Refuses source behavior before structural copying, without rewriting any retained domain.</summary>
    /// <param name="source">The existing parser output and native source declarations.</param>
    /// <param name="revision">The required source revision and associated rendering profile.</param>
    /// <param name="stillFrame">Whether a packet scene keeps its pulses and wibbles, stored or admitted to animate.</param>
    /// <param name="token">Cancels between source meshes, faces, materials and emitted corners.</param>
    /// <returns>A capability reason, or null when the additional static profile checks pass.</returns>
    private static string? UnsupportedReason(ModelDocument source, ushort revision, bool stillFrame, CancellationToken token)
    {
        var packetProfile = revision != 6;
        if (source.SourceKind != ModelSourceKind.Psx || source.NativeSource is not PsxNativeSource native ||
            native.File.Version != revision)
        {
            return packetProfile ? $"Native packet preview requires an already emitted PSX v{revision} document."
                : "Native static PSX preview requires an already emitted PSX v6 document.";
        }
        if (source.Skeletons.Count != 0 || source.Animations.Count != 0 || (packetProfile && native.File.IsSuperModel))
        {
            return NeversoftStrings.Get("Psx.NativePreview.Animated");
        }
        if (revision == 4 && native.File.HasHierarchy)
            return "The rigid PSX v4 profile requires independent object placements.";
        PsxNativeColourPulse? pulses = null;
        if (!packetProfile && !PsxNativeColourPulse.TryReadSource(source, out pulses, out var pulseReason, token))
            return pulseReason;
        // The portable alpha bake of a semi-transparent group is not drawn; the packet scene binds the GPU texture.
        var solidTextures = PsxPacketBlend.SolidTextureUse(source);
        var textureAlpha = new ImageAlphaFacts[source.Textures.Count];
        var textureSize = new (int Width, int Height)[source.Textures.Count];
        for (var textureIndex = 0; textureIndex < source.Textures.Count; textureIndex++)
        {
            token.ThrowIfCancellationRequested();
            var texture = source.Textures[textureIndex];
            if (texture.NativePspMipLevels is not null || texture.PngBytes is not { Length: > 0 } png ||
                png.Length > MaximumEncodedImageBytes || !IsSupportedWrap(texture.WrapU) || !IsSupportedWrap(texture.WrapV))
            {
                return "Native static PSX preview requires bounded resolved level-zero PNG textures with supported wrapping.";
            }
            try
            {
                textureAlpha[textureIndex] = ReadImageAlpha(png, out textureSize[textureIndex], token);
                if (packetProfile && solidTextures[textureIndex] && textureAlpha[textureIndex].HasSoftAlpha)
                {
                    return "Native PS1 packet preview requires opaque or binary-cutout prepared texels on solid surfaces.";
                }
            }
            catch (InvalidDataException)
            {
                return "A retained PSX image is malformed or outside the bounded native PNG profile.";
            }
        }
        var resolvedHashes = ResolvedTextureHashes(source, token);
        // A PS1 file lists every texture it carries, including ones no face of its own draws. Each face's
        // texture is checked below; the v6 profile keeps requiring every listed texture. Checksum 0 is an
        // ordinary entry: it passes only when a primitive binds its image like any other checksum.
        foreach (var hash in packetProfile ? [] : native.File.TextureHashes)
        {
            token.ThrowIfCancellationRequested();
            if (!resolvedHashes.Contains(hash))
            {
                return "Every retained PSX texture hash must resolve to a prepared material-bound image.";
            }
        }
        if (native.File.HasStitchedReferences || (native.File.ColourPulses.Count != 0 && pulses is null && !stillFrame))
        {
            return "Stitched source references and color pulses require their existing PSX presentation.";
        }
        // An item draws its own mesh, the nearest level of detail. The writer emits only meshes an object names,
        // so a mesh reached only through another mesh's NextLOD is never drawn. A lit face carries the engine
        // light in its packet colour (PsxEngineLightBake); a file whose game executable does not prove the rig is refused.
        var unlit = packetProfile && PsxEngineLight.ForStaticItems(native.File, native.EngineProfile) is null;
        foreach (var mesh in native.File.Meshes)
        {
            token.ThrowIfCancellationRequested();
            if (unlit && (mesh.UsesDynamicLighting || (mesh.Flags & 4) != 0))
            {
                return "Native PS1 packet preview has no engine light rig for this game's source dynamic lighting.";
            }
            if (mesh.StitchFailureCount != 0)
            {
                return "Source sprites and stitched references require their existing PSX presentation.";
            }
            // A v3 or v4 mesh with sprite vertices is admitted whole or refused for its own reason: its corners must be
            // in the one established arrangement, which holds no other vertex type, on items the game draws unrotated,
            // in a build whose executable gave the expansion constants.
            var spriteMesh = PsxSpriteCornerStreams.IsEstablishedRevision(revision) && mesh.HasSpriteVertices;
            if (spriteMesh && PsxSpriteCornerAdmission.SourceReason(native.File, mesh,
                    native.EngineProfile.SpriteExpansion) is { } spriteReason)
            {
                return spriteReason;
            }
            foreach (var vertex in spriteMesh ? [] : mesh.Vertices)
            {
                token.ThrowIfCancellationRequested();
                if ((revision == 4 && vertex.Type != 0) || vertex.IsSpriteVertex || PsxMeshSemantics.IsExactStitchedReference(vertex.Type))
                {
                    return "Source sprites and stitched references require their existing PSX presentation.";
                }
            }
            // A PS1 file also holds faces this document does not draw: invisible faces, other levels of detail
            // and hidden objects, whose textures no primitive binds. An emitted textured corner without its
            // image fails the packet corner check below; the v6 profile keeps requiring every face's texture.
            foreach (var face in mesh.Faces.Concat(mesh.InvisibleFaces))
            {
                token.ThrowIfCancellationRequested();
                if (unlit && PsxEngineLightBake.IsLit(face))
                {
                    return "Native PS1 packet preview has no engine light rig for this game's source face lighting.";
                }
                if (packetProfile && !PsxV3PacketAttributes.HasSupportedSourcePacket(face, native.File.GouraudPalette))
                {
                    return "PS1 packet preview requires modulated polygons with complete Gouraud palettes and supported GPU commands.";
                }
                var semiTransparentFlag = (face.Flags & PsxFaceFlags.SemiTransparent) != 0;
                // The packet route draws the four PS1 blend equations; the v6 profile has no source blend state.
                if ((packetProfile ? face.IsSemiTransparent != semiTransparentFlag : face.IsSemiTransparent || semiTransparentFlag) ||
                    (face.TextureWibble is not null && !stillFrame))
                {
                    return "Source face semi-transparency and surface wibbles require their existing PSX presentation.";
                }
                // The face flag says whether the face is textured; its identifier says which texture. An index
                // past the checksum table names none, while checksum 0 is checked like any other.
                var hasTexturePayload = (face.Flags & PsxFaceFlags.TexturePayload) != 0;
                if (face.IsTextured != hasTexturePayload ||
                    (!packetProfile && (face.IsTextured || hasTexturePayload) &&
                     (face.TextureId is not { } textureId || !resolvedHashes.Contains(textureId))))
                {
                    return "A source textured face must retain its resolved material-bound image; untextured fallbacks are not native substitutes.";
                }
            }
        }
        foreach (var material in source.Materials)
        {
            token.ThrowIfCancellationRequested();
            if (packetProfile && material.PsxBlend is not null)
            {
                // PsxPacketBlend.SourceReason checks the equation and texture during the structural copy.
                if (material.BaseColor != Vector4.One || !material.Unlit)
                {
                    return "A PS1 semi-transparent surface requires a neutral-white unlit declaration.";
                }
                continue;
            }
            if (material.BaseColor != Vector4.One || !material.Unlit ||
                !HasSupportedSourceCoverage(material, textureAlpha))
            {
                return "Native static PSX preview requires neutral-white unlit opaque surfaces or resolved textured cutouts.";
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
                    if (packetProfile)
                    {
                        if (revision == 4 && source.Materials[primitive.MaterialIndex].TextureIndex is { } addressed &&
                            ((uint)addressed >= (uint)textureSize.Length ||
                             !PsxV3PacketAttributes.IsAddressable(vertex.TexCoord, textureSize[addressed],
                                 source.Textures[addressed].WrapU == ModelTextureWrap.Repeat,
                                 source.Textures[addressed].WrapV == ModelTextureWrap.Repeat)))
                        {
                            return "PSX v4 packet UVs outside the resolved image require a texture page or atlas.";
                        }
                        if (vertex.PsxDynamicLighting == true || !PsxV3PacketAttributes.IsSupported(vertex.PsxPacketColor,
                            vertex.PsxPrimitiveFlags, source.Materials[primitive.MaterialIndex].TextureIndex is not null))
                        {
                            return "Every PS1 packet corner requires its opaque packet color and consistent textured/Gouraud/valid flags.";
                        }
                    }
                    else if (vertex.PsxDynamicLighting != false)
                    {
                        return "Every emitted PSX v6 corner must be explicitly attributed as source-unlit; unknown and dynamic modes retain compatibility.";
                    }
                    if (!packetProfile && !IsOpaqueColor(vertex.Color))
                    {
                        return "Native static PSX preview requires finite normalized RGB and alpha exactly one on every corner.";
                    }
                }
            }
        }
        return null;
    }

    /// <summary>Collects prepared texture identities bound by emitted primitives without resolving source data again.</summary>
    /// <param name="source">The borrowed image and material index domains after image admission.</param>
    /// <param name="token">Cancels between original emitted primitive bindings.</param>
    /// <returns>Exact native checksums with a referenced prepared image binding, independent of names or ordering.</returns>
    private static HashSet<uint> ResolvedTextureHashes(ModelDocument source, CancellationToken token)
    {
        var hashes = new HashSet<uint>();
        foreach (var mesh in source.Meshes)
        {
            token.ThrowIfCancellationRequested();
            foreach (var materialIndex in mesh.Primitives.Select(static primitive => primitive.MaterialIndex))
            {
                token.ThrowIfCancellationRequested();
                if ((uint)materialIndex < (uint)source.Materials.Count &&
                    source.Materials[materialIndex].TextureIndex is { } image &&
                    (uint)image < (uint)source.Textures.Count && source.Textures[image].NativeChecksum is { } hash)
                {
                    hashes.Add(hash);
                }
            }
        }
        return hashes;
    }

    /// <summary>Checks source coverage without changing prepared alpha, the cutoff or material/image identities.</summary>
    /// <param name="material">The original neutral unlit material.</param>
    /// <param name="imageAlpha">Measured facts in the unchanged source image order.</param>
    /// <returns>True for an untextured opaque surface, an opaque image, or an explicit textured cutout.</returns>
    private static bool HasSupportedSourceCoverage(RenderMaterial material, ImageAlphaFacts[] imageAlpha)
    {
        if (material.TextureIndex is not { } image)
        {
            return material.AlphaMode == ModelAlphaMode.Opaque;
        }
        if ((uint)image >= (uint)imageAlpha.Length)
        {
            return false;
        }
        return material.AlphaMode switch
        {
            ModelAlphaMode.Opaque => !imageAlpha[image].HasTransparency,
            ModelAlphaMode.Mask => IsValidCutoff(material.AlphaCutoff),
            _ => false
        };
    }

    /// <summary>Checks the immutable route's image, sampler, coordinate and coverage declarations independently of producer admission.</summary>
    /// <param name="material">The unchanged neutral unlit surface.</param>
    /// <param name="scene">The complete original image and sampler index domains.</param>
    /// <param name="imageAlpha">Measured facts in the unchanged image order.</param>
    /// <returns>True only for supported opaque coverage or an explicit texture-alpha cutout.</returns>
    private static bool HasSupportedSceneCoverage(SceneMaterial material, SharedModelDocument scene,
        ImageAlphaFacts[] imageAlpha)
    {
        if (material.Texture is not { } binding)
        {
            return material.AlphaMode == SceneAlphaMode.Opaque;
        }
        if ((uint)binding.ImageIndex >= (uint)imageAlpha.Length ||
            (uint)binding.SamplerIndex >= (uint)scene.Samplers.Count ||
            binding.TextureCoordinateSet != 0 || binding.Transform is not null)
        {
            return false;
        }
        return material.AlphaMode switch
        {
            SceneAlphaMode.Opaque => !imageAlpha[binding.ImageIndex].HasTransparency,
            SceneAlphaMode.Mask => IsValidCutoff(material.AlphaCutoff),
            _ => false
        };
    }

    /// <summary>Measures prepared eight-bit PNG alpha through Shared's bounded static-image decoder and cancellable alpha scan.</summary>
    /// <param name="png">Borrowed complete encoded PNG bytes; no pixels or source metadata are rewritten.</param>
    /// <param name="size">The root frame's width and height in texels.</param>
    /// <param name="token">Cancels structural inspection, bounded decoding and alpha measurement.</param>
    /// <returns>Root-frame alpha facts without retaining a decoded image or making another pixel copy.</returns>
    /// <exception cref="InvalidDataException">The image is malformed or exceeds this native preview capability.</exception>
    /// <exception cref="OperationCanceledException">The image inspection was canceled.</exception>
    /// <remarks>
    /// The native capability is limited to 64 MiB encoded, 16 Mi pixels and 16384 pixels per edge. Shared's
    /// decoder additionally bounds allocation groups; codec workspace is not a total-memory guarantee.
    /// Sixteen-bit PNGs retain compatibility rather than rounding source alpha to eight bits to prove opacity.
    /// Shared's later native PNG preparation still owns its stricter complete chunk/CRC/zlib admission.
    /// </remarks>
    private static ImageAlphaFacts ReadImageAlpha(byte[] png, out (int Width, int Height) size, CancellationToken token)
    {
        size = default;
        token.ThrowIfCancellationRequested();
        if (png.Length is < 33 or > MaximumEncodedImageBytes || !PngExporter.IsPng(png))
        {
            throw new InvalidDataException("The static PSX route requires a bounded prepared PNG image.");
        }
        try
        {
            using var input = new MemoryStream(png, false);
            var frames = ImageFrameDecoder.InspectFrames(input, ImagePolicy, token);
            if (!frames.IsComplete || frames.FrameCount != 1 || png[24] > 8)
            {
                throw new InvalidDataException("The static PSX route requires one bounded PNG frame with at most eight-bit samples.");
            }
            var decoded = ImageFrameDecoder.Decode(input, MaximumImagePixels, MaximumImageEdge, token);
            size = (decoded.Width, decoded.Height);
            return ImageAlphaAnalyzer.Analyze(decoded.Pixels.Span, token);
        }
        catch (Exception error) when (error is NotSupportedException or
                                     EndOfStreamException or OverflowException)
        {
            throw new InvalidDataException("The prepared PSX PNG cannot be decoded within the native image profile.", error);
        }
    }

    /// <summary>Recognizes the complete finite normalized cutoff domain without changing its comparison boundary.</summary>
    /// <param name="cutoff">The original portable cutout threshold.</param>
    /// <returns>True only for a finite threshold from zero through one, inclusive.</returns>
    private static bool IsValidCutoff(float cutoff) => float.IsFinite(cutoff) && cutoff is >= 0 and <= 1;

    /// <summary>Recognizes source wrapping supported by the unchanged level-zero texture binding.</summary>
    /// <param name="wrap">The original source texture wrap value.</param>
    /// <returns>True for repeat, edge clamp or mirrored repeat, without inferring invalid enum values.</returns>
    private static bool IsSupportedWrap(ModelTextureWrap wrap) =>
        wrap is ModelTextureWrap.Repeat or ModelTextureWrap.ClampToEdge or ModelTextureWrap.MirroredRepeat;

    /// <summary>Recognizes the immutable route's supported wrap declarations.</summary>
    /// <param name="wrap">The copied source wrap value.</param>
    /// <returns>True for repeat, edge clamp or mirrored repeat.</returns>
    private static bool IsSupportedWrap(SceneTextureWrap wrap) =>
        wrap is SceneTextureWrap.Repeat or SceneTextureWrap.ClampToEdge or SceneTextureWrap.MirroredRepeat;

    /// <summary>Requires known wrapping and filtering confined to the prepared base level.</summary>
    /// <param name="sampler">The exact copied sampler, including its minification policy.</param>
    /// <returns>True only for the existing automatic, nearest or linear level-zero filters.</returns>
    /// <remarks>Shared's Automatic sampler is linear at level zero; only explicit mip filters require lower levels.</remarks>
    private static bool IsSupportedSampler(SceneSampler sampler) =>
        IsSupportedWrap(sampler.WrapU) && IsSupportedWrap(sampler.WrapV) &&
        sampler.MinFilter is SceneTextureFilter.Automatic or SceneTextureFilter.Nearest or SceneTextureFilter.Linear &&
        sampler.MagFilter is SceneTextureFilter.Automatic or SceneTextureFilter.Nearest or SceneTextureFilter.Linear;

    /// <summary>Checks a semi-transparent group's image and sampler ordinals.</summary>
    /// <param name="material">A declared semi-transparent surface.</param>
    /// <param name="scene">The complete image and sampler index domains.</param>
    /// <returns>True for an untextured group or one bound to coordinate set zero of a nearest-sampled image.</returns>
    private static bool HasSemiTransparentBinding(SceneMaterial material, SharedModelDocument scene) =>
        material.Texture is not { } binding ||
        ((uint)binding.ImageIndex < (uint)scene.Images.Count && (uint)binding.SamplerIndex < (uint)scene.Samplers.Count &&
         binding.TextureCoordinateSet == 0 && binding.Transform is null);

    /// <summary>Checks the exact portable material defaults consumed by this static source-unlit route.</summary>
    /// <param name="material">The unchanged immutable surface, including any otherwise inactive effect declarations.</param>
    /// <param name="drawOrderDeclared">Whether the surface is a semi-transparent group, whose only render state is its draw order.</param>
    /// <returns>True only for a neutral-white unlit surface without additional material behavior.</returns>
    /// <remarks>Constant patterns enforce exact admission declarations; approximate defaults are outside this profile.</remarks>
    private static bool IsPlainMaterial(SceneMaterial material, bool drawOrderDeclared = false) =>
        material.BaseColor == Vector4.One && material.Unlit &&
        material.Source is null && (drawOrderDeclared || material.RenderState is null) && !material.HasLightingMaps &&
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
