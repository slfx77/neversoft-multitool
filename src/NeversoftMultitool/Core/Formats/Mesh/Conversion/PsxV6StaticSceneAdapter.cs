// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using SixLabors.ImageSharp;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Media.Images;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Admits separate rigid source-unlit v6 and v3 packet profiles with opaque surfaces or textured cutouts.</summary>
/// <remarks>
/// The existing adapter owns structural copying and validation. This profile does not lower source effects,
/// infer lighting from portable materials, or discard unused resources to manufacture eligibility. Retained
/// images retain their prepared pixels, sampling and alpha coverage. Nonneutral materials and unsupported source
/// state keep the original compatibility path available. The separate v3 entry point retains complete packet data
/// and uses the existing compatibility renderer's nearest-sampled opaque PS1 arithmetic.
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
        TryAdaptCore(source, identity, false, out scene, out unsupportedReason, cancellationToken);

    /// <summary>Admits only rigid source-unlit v3 geometry with complete packet data and opaque or binary-cutout surfaces.</summary>
    /// <param name="source">The unchanged parser result and its original v3 declarations.</param>
    /// <param name="identity">The exact original source identity.</param>
    /// <param name="scene">The independently owned scene, or null after refusal.</param>
    /// <param name="unsupportedReason">An explicit unsupported-domain reason.</param>
    /// <param name="cancellationToken">Cancels admission and copying.</param>
    /// <returns>True only after v3 packet-domain and geometry validation.</returns>
    internal static bool TryAdaptV3ForNativePreview(ModelDocument source, string? identity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken = default) =>
        TryAdaptCore(source, identity, true, out scene, out unsupportedReason, cancellationToken);

    /// <summary>Combines source admission, the existing structural copy and independent immutable validation.</summary>
    /// <param name="source">The original parser result.</param>
    /// <param name="identity">The exact caller-supplied source identity.</param>
    /// <param name="packetProfile">Selects the separate v3 packet profile.</param>
    /// <param name="scene">The completed scene, or null after refusal.</param>
    /// <param name="unsupportedReason">An unmapped-domain reason.</param>
    /// <param name="cancellationToken">Cancels source admission and copying.</param>
    /// <returns>True only after the entire selected profile validates.</returns>
    private static bool TryAdaptCore(ModelDocument source, string? identity, bool packetProfile,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        scene = null;
        unsupportedReason = UnsupportedReason(source, packetProfile, cancellationToken);
        if (unsupportedReason is not null)
        {
            return false;
        }
        var copied = packetProfile
            ? PsxV6SceneAdapter.TryAdaptV3Static(source, identity, out var candidate, out unsupportedReason, cancellationToken)
            : PsxV6SceneAdapter.TryAdaptV6Native(source, identity, out candidate, out unsupportedReason, cancellationToken);
        if (!copied)
        {
            return false;
        }
        ValidateSceneCore(candidate!, packetProfile, cancellationToken);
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
        ValidateSceneCore(scene, false, cancellationToken);

    /// <summary>Validates the immutable v3 classification and full packet domain before native preparation.</summary>
    /// <param name="scene">The exact immutable scene retained by its source owner.</param>
    /// <param name="cancellationToken">Cancels image, packet and geometry validation.</param>
    internal static void ValidateV3Scene(SharedModelDocument scene, CancellationToken cancellationToken = default) =>
        ValidateSceneCore(scene, true, cancellationToken);

    /// <summary>Validates common static geometry and the explicitly selected per-corner source interpretation.</summary>
    /// <param name="scene">The immutable owned scene.</param>
    /// <param name="packetProfile">Selects packet attributes and nearest sampling instead of v6 lighting attribution.</param>
    /// <param name="cancellationToken">Cancels bounded image and geometry checks.</param>
    private static void ValidateSceneCore(SharedModelDocument scene, bool packetProfile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scene);
        cancellationToken.ThrowIfCancellationRequested();
        if (!HasClassification(scene, packetProfile))
        {
            throw new InvalidDataException(packetProfile
                ? "The static packet route requires the explicit PSX v3 adapter classification."
                : "The static PSX route requires the explicit PSX v6 adapter classification.");
        }
        var pulses = PsxNativeColourPulse.ReadScene(scene, cancellationToken);
        if (packetProfile && pulses is not null)
            throw new InvalidDataException("The v3 packet profile does not admit portable v6 color pulses.");
        if (pulses is not null) PsxNativeColourPulse.ValidatePresentationClock(scene);
        if (scene.Skins.Count != 0 ||
            (pulses is null && scene.Animations.Count != 0) || scene.NativeStates.Count != 0 || scene.LayerSets.Count != 0 ||
            scene.Palettes.Count != 0 || scene.Cameras.Count != 0 || scene.ReflectedFaces is not null ||
            scene.Units is not null || scene.SourceBasis is not null || scene.Meshes.Count == 0 || scene.Nodes.Count == 0)
        {
            throw new InvalidDataException("The static PSX route does not admit skins, animation or additional source presentation state.");
        }
        var imageAlpha = new ImageAlphaFacts[scene.Images.Count];
        for (var imageIndex = 0; imageIndex < scene.Images.Count; imageIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var image = scene.Images[imageIndex];
            if (image.Source is not null || image.MipLevels.Count != 0 ||
                image.ByteLength is <= 0 or > MaximumEncodedImageBytes)
            {
                throw new InvalidDataException("The static PSX route requires bounded prepared level-zero PNG images without authored mips.");
            }
            imageAlpha[imageIndex] = ReadImageAlpha(image.CopyContent(), cancellationToken);
            if (packetProfile && imageAlpha[imageIndex].HasSoftAlpha)
            {
                throw new InvalidDataException("The v3 packet route does not admit retained semi-transparent image texels.");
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
                    primitive.Indices.Count == 0 || primitive.Attributes.Count != (packetProfile || pulses is not null ? 2 : 1))
                {
                    throw new InvalidDataException(packetProfile
                        ? "The v3 packet route requires material-bound ordinary triangles with complete packet color and flag streams."
                        : "The static PSX route requires explicitly material-bound ordinary triangles with one source lighting stream.");
                }
                if (packetProfile)
                {
                    PsxV3PacketAttributes.Validate(primitive, scene.Materials[material].Texture is not null, cancellationToken);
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
    /// <param name="packetProfile">Selects the separately admitted rigid v3 profile.</param>
    /// <param name="token">Cancels between source meshes, faces, materials and emitted corners.</param>
    /// <returns>A capability reason, or null when the additional static profile checks pass.</returns>
    private static string? UnsupportedReason(ModelDocument source, bool packetProfile, CancellationToken token)
    {
        if (source.SourceKind != ModelSourceKind.Psx || source.NativeSource is not PsxNativeSource native ||
            native.File.Version != (packetProfile ? 3 : 6))
        {
            return packetProfile ? "Native packet preview requires an already emitted PSX v3 document."
                : "Native static PSX preview requires an already emitted PSX v6 document.";
        }
        if (source.Skeletons.Count != 0 || source.Animations.Count != 0 || (packetProfile && native.File.IsSuperModel))
        {
            return "Skeletons and selected animations retain their existing PSX compatibility presentation.";
        }
        PsxNativeColourPulse? pulses = null;
        if (!packetProfile && !PsxNativeColourPulse.TryReadSource(source, out pulses, out var pulseReason, token))
            return pulseReason;
        var textureAlpha = new ImageAlphaFacts[source.Textures.Count];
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
                textureAlpha[textureIndex] = ReadImageAlpha(png, token);
                if (packetProfile && textureAlpha[textureIndex].HasSoftAlpha)
                {
                    return "Native v3 packet preview requires opaque or binary-cutout prepared texels; semi-transparency retains compatibility.";
                }
            }
            catch (InvalidDataException)
            {
                return "A retained PSX image is malformed or outside the bounded native PNG profile.";
            }
        }
        var resolvedHashes = ResolvedTextureHashes(source, token);
        foreach (var hash in native.File.TextureHashes)
        {
            token.ThrowIfCancellationRequested();
            if (hash == 0 || !resolvedHashes.Contains(hash))
            {
                return "Every retained PSX texture hash must resolve to a prepared material-bound image.";
            }
        }
        if (native.File.HasStitchedReferences || (native.File.ColourPulses.Count != 0 && pulses is null))
        {
            return "Stitched source references and color pulses require their existing PSX presentation.";
        }
        foreach (var mesh in native.File.Meshes)
        {
            token.ThrowIfCancellationRequested();
            if (packetProfile && (mesh.UsesDynamicLighting || (mesh.Flags & 4) != 0))
            {
                return "Native v3 packet preview does not implement source dynamic lighting.";
            }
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
                if (packetProfile && (face.Flags & 4) != 0)
                {
                    return "Native v3 packet preview does not implement source face lighting.";
                }
                if (packetProfile && !PsxV3PacketAttributes.HasSupportedSourcePacket(face, native.File.GouraudPalette))
                {
                    return "Native v3 preview requires ordinary modulated polygon packets and complete Gouraud palettes; raw-texture, texture-disable and unknown command modes retain compatibility.";
                }
                if (face.IsSemiTransparent || (face.Flags & PsxFaceFlags.SemiTransparent) != 0 ||
                    face.TextureWibble is not null)
                {
                    return "Source face semi-transparency and surface wibbles require their existing PSX presentation.";
                }
                var hasTexturePayload = (face.Flags & PsxFaceFlags.TexturePayload) != 0;
                if (face.IsTextured != hasTexturePayload ||
                    ((face.IsTextured || hasTexturePayload) &&
                     (face.TextureHash == 0 || !resolvedHashes.Contains(face.TextureHash))))
                {
                    return "A source textured face must retain its resolved material-bound image; untextured fallbacks are not native substitutes.";
                }
            }
        }
        foreach (var material in source.Materials)
        {
            token.ThrowIfCancellationRequested();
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
                        if (vertex.PsxDynamicLighting == true || !PsxV3PacketAttributes.IsSupported(vertex.PsxPacketColor,
                            vertex.PsxPrimitiveFlags, source.Materials[primitive.MaterialIndex].TextureIndex is not null))
                        {
                            return "Every v3 corner requires its opaque packet color and consistent textured/Gouraud/valid flags.";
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

    /// <summary>Checks the structural adapter's explicit classification instead of inferring it from labels or materials.</summary>
    /// <param name="scene">The descriptor whose source declaration must accompany its typed lighting domain.</param>
    /// <param name="packetProfile">Selects the explicit v3 packet declaration instead of v6.</param>
    /// <returns>True only for the selected structural adapter metadata.</returns>
    private static bool HasClassification(SharedModelDocument scene, bool packetProfile)
    {
        if (scene.SourceFormat != "PSX" || scene.ExtrasJson is null)
        {
            return false;
        }
        using var extras = JsonDocument.Parse(scene.ExtrasJson);
        return extras.RootElement.TryGetProperty(packetProfile ? "neversoftPsxV3" : "neversoftPsxV6", out var marker) && marker.ValueKind == JsonValueKind.Object &&
            marker.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number &&
            version.TryGetInt32(out var schema) && schema == 1 &&
            marker.TryGetProperty("sourceVersion", out var sourceVersion) && sourceVersion.ValueKind == JsonValueKind.Number &&
            sourceVersion.TryGetInt32(out var revision) && revision == (packetProfile ? 3 : 6) &&
            marker.TryGetProperty("surfacePolicy", out var surface) && surface.ValueKind == JsonValueKind.String &&
            surface.GetString() == (packetProfile ? "source-unlit-packet-nearest-opaque-mask" : "prepared-portable-surface") &&
            marker.TryGetProperty("animationPolicy", out var animation) && animation.ValueKind == JsonValueKind.String &&
            animation.GetString() == (packetProfile ? "rigid-static" : "emitted-local-channels-in-seconds");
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
    private static ImageAlphaFacts ReadImageAlpha(byte[] png, CancellationToken token)
    {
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
            return ImageAlphaAnalyzer.Analyze(decoded.Pixels.Span, token);
        }
        catch (Exception error) when (error is ImageFormatException or NotSupportedException or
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

    /// <summary>Checks the exact portable material defaults consumed by this static source-unlit route.</summary>
    /// <param name="material">The unchanged immutable surface, including any otherwise inactive effect declarations.</param>
    /// <returns>True only for a neutral-white unlit surface without additional material behavior.</returns>
    /// <remarks>Constant patterns enforce exact admission declarations; approximate defaults are outside this profile.</remarks>
    private static bool IsPlainMaterial(SceneMaterial material) =>
        material.BaseColor == Vector4.One && material.Unlit &&
        material.Source is null && material.RenderState is null && !material.HasLightingMaps &&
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
