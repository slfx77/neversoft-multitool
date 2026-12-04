using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using SharpGLTF.Transforms;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Copies admitted DDM and static DFF geometry after the native parser has prepared coordinates, materials and PNGs.</summary>
internal static class DdmNeutralSceneAdapter
{
    /// <summary>Reuses the complete geometry-domain admission independently of a native material program.</summary>
    internal static string? SourceGeometryUnsupportedReason(ModelDocument document, CancellationToken token) =>
        UnsupportedReason(document, true, token, DffNativePreviewKind.None, false, allowDdmBackground: true);

    /// <summary>Reuses complete prepared DFF geometry admission without imposing the ordinary PBR material projection.</summary>
    internal static string? SourceSkinnedDffGeometryUnsupportedReason(ModelDocument document, CancellationToken token) =>
        UnsupportedReason(document, false, token, DffNativePreviewKind.SkinnedRest);

    /// <summary>Returns a complete neutral snapshot or the exact native capability requiring the existing writer.</summary>
    internal static bool TryAdapt(ModelDocument document, [NotNullWhen(true)] out SharedModelDocument? scene,
        out string? unsupportedReason, CancellationToken cancellationToken) =>
        TryAdapt(document, out scene, out unsupportedReason, false, null, cancellationToken);

    /// <summary>Copies complete ordinary DFF and single-palette rest skins for the existing Shared GLB writer.</summary>
    /// <param name="document">The retained prepared source, including every selected clip and original DFF declaration.</param>
    /// <param name="scene">The complete independent export snapshot, or null after explicit capability refusal.</param>
    /// <param name="unsupportedReason">The source capability requiring the unchanged compatibility exporter, or null.</param>
    /// <param name="cancellationToken">Cancels original-domain admission, copying and metadata preparation.</param>
    /// <returns>True only when the complete retained source fits the ordinary DFF export representation.</returns>
    /// <exception cref="ArgumentNullException">The document is null.</exception>
    /// <exception cref="InvalidDataException">Mapped geometry or hierarchy is malformed.</exception>
    /// <exception cref="OperationCanceledException">Preparation is canceled before the snapshot is returned.</exception>
    /// <remarks>
    /// Export retains prepared primitive/index order. Authored normals remain exact when requested; otherwise the
    /// existing welded full-vertex/material-group export votes are applied once before copying. The caller must not
    /// smooth the resulting indexed graph again. Preview-only BinMesh reordering is never applied here; complete
    /// original BinMesh declarations remain versioned source metadata. Selected animation, morphs, active GS state,
    /// unknown plugins and differing/repaired skin palettes decline rather than being removed to obtain eligibility.
    /// </remarks>
    internal static bool TryAdaptDffForExport(ModelDocument document,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        scene = null;
        foreach (var node in document.Nodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Matrix4x4Factory.IsValid(node.Transform, Matrix4x4Factory.MatrixCheck.LocalTransform))
            {
                unsupportedReason = "A DFF local matrix requires the existing compatibility graph rather than a viewer-only Shared extension.";
                return false;
            }
        }
        foreach (var skeleton in document.Skeletons)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Matrix4x4Factory.IsValid(skeleton.RootTransform, Matrix4x4Factory.MatrixCheck.LocalTransform))
            {
                unsupportedReason = "A DFF skin root requires the existing compatibility transform policy.";
                return false;
            }
            foreach (var bone in skeleton.Bones)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Matrix4x4Factory.IsValid(bone.LocalTransform, Matrix4x4Factory.MatrixCheck.LocalTransform))
                {
                    unsupportedReason = "A DFF bone matrix requires the existing compatibility transform policy.";
                    return false;
                }
            }
        }
        var kind = document.Skeletons.Count == 0 ? DffNativePreviewKind.Static : DffNativePreviewKind.SkinnedRest;
        return TryAdapt(document, out scene, out unsupportedReason, false, null, cancellationToken,
            dffPreview: kind, forDffExport: true);
    }

    /// <summary>Copies the prepared interchange surface and original animation of a complete THPS3 PS2 roster skin.</summary>
    internal static bool TryAdaptAnimatedThps3ForExport(ModelDocument document,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        scene = null;
        if (document.SourceKind != ModelSourceKind.RenderWareDff || document.Animations.Count == 0 ||
            document.NativeSource is not RenderWareDffNativeSource { GeometryTextures: not null })
        {
            unsupportedReason = "A composed original PS2 roster actor with its animation is required.";
            return false;
        }

        return TryAdapt(document, out scene, out unsupportedReason, false, null, cancellationToken,
            dffPreview: DffNativePreviewKind.SkinnedRest, forDffExport: true, forAnimatedThps3Export: true);
    }

    /// <summary>Prepares ordinary opaque DDM geometry for direct native rendering, including the existing normal treatment.</summary>
    /// <param name="document">The stable parsed source; its vertices and materials remain unchanged.</param>
    /// <param name="scene">An owned neutral snapshot when both geometry and preview capabilities are supported.</param>
    /// <param name="unsupportedReason">The capability requiring the compatibility viewer, or null on success.</param>
    /// <param name="cancellationToken">Cancels admission, normal aggregation and copying.</param>
    /// <returns>True when a complete direct-preview snapshot was produced.</returns>
    /// <exception cref="OperationCanceledException">Preparation was canceled.</exception>
    internal static bool TryAdaptForNativePreview(ModelDocument document,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken) =>
        TryAdapt(document, out scene, out unsupportedReason, true, null, cancellationToken);

    /// <summary>Retains the caller's exact input identity for native inspection without changing export preparation.</summary>
    /// <param name="document">The stable parsed source whose geometry is copied.</param>
    /// <param name="sourceIdentity">The caller-supplied input identity; this label does not authorize navigation.</param>
    /// <param name="scene">The admitted immutable scene with the supplied inspection source label.</param>
    /// <param name="unsupportedReason">The capability requiring compatibility rendering, or null on success.</param>
    /// <param name="cancellationToken">Cancels admission and geometry preparation.</param>
    /// <returns>True when the complete native preview is supported.</returns>
    /// <exception cref="ArgumentException">The supplied identity is empty or whitespace.</exception>
    /// <exception cref="OperationCanceledException">Preparation was canceled.</exception>
    internal static bool TryAdaptForNativePreview(ModelDocument document, string sourceIdentity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        return TryAdapt(document, out scene, out unsupportedReason, true, sourceIdentity, cancellationToken);
    }

    /// <summary>Reuses the ordinary scene copy for strictly admitted static RenderWare DFF preview without broadening exports.</summary>
    /// <param name="document">The parsed DFF retaining original static geometry, prepared PNGs and raw material metadata.</param>
    /// <param name="sourceIdentity">The exact caller-retained source occurrence; this label does not grant source ownership.</param>
    /// <param name="scene">An independent neutral scene only when the complete document fits the admitted profile.</param>
    /// <param name="unsupportedReason">The exact capability requiring the existing compatibility preview.</param>
    /// <param name="cancellationToken">Cancels admission, normal preparation and copying without mutating the source.</param>
    /// <returns>True for static DFF with source-complete level-zero sampling and no active GS blend or unrepresented extension.</returns>
    /// <exception cref="ArgumentException">The source identity is empty or whitespace.</exception>
    /// <exception cref="ArgumentNullException">The document is null.</exception>
    /// <exception cref="OperationCanceledException">Preparation was canceled.</exception>
    /// <remarks>
    /// Textured admission requires original material correspondence, complete UVs and an explicit non-mip sampler.
    /// Authored/generated mip preparation remains unsupported. Only GS byte zero with coherent inactive flags is
    /// admitted; raw register/FIX/name values remain metadata. Active GS alpha domains and depth policy are not inferred
    /// from the generic GLB approximation. Skin, animation, morph and unsupported native extensions retain fallback.
    /// </remarks>
    internal static bool TryAdaptStaticDffForNativePreview(ModelDocument document, string sourceIdentity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        return TryAdapt(document, out scene, out unsupportedReason, true, sourceIdentity, cancellationToken,
            dffPreview: DffNativePreviewKind.Static);
    }

    /// <summary>Copies a separately qualified DFF rest skin through the existing surface and geometry policies.</summary>
    /// <param name="document">The complete parsed source, checked again before any neutral copy.</param>
    /// <param name="sourceIdentity">The caller-retained exact occurrence label.</param>
    /// <param name="scene">The complete native skin scene, or null on capability refusal.</param>
    /// <param name="unsupportedReason">The original capability requiring compatibility.</param>
    /// <param name="cancellationToken">Cancels original-domain checks and scene copying.</param>
    /// <returns>Whether all skin, surface and geometry domains were admitted.</returns>
    internal static bool TryAdaptSkinnedDffForNativePreview(ModelDocument document, string sourceIdentity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        return TryAdapt(document, out scene, out unsupportedReason, true, sourceIdentity, cancellationToken,
            dffPreview: DffNativePreviewKind.SkinnedRest);
    }

    /// <summary>Copies explicitly supported placed DDM content for the shared world presenter without changing model/export admission.</summary>
    /// <param name="document">The fully parsed level, retaining original hierarchy and reused mesh indices.</param>
    /// <param name="sourceIdentity">The exact caller-retained source occurrence, never a display-name lookup.</param>
    /// <param name="scene">The complete immutable native scene when every required capability is supported.</param>
    /// <param name="unsupportedReason">The explicit reason to retain the compatibility viewer.</param>
    /// <param name="cancellationToken">Cancels capability checks and bounded source copying.</param>
    /// <returns>True only for a complete supported placed-DDM scene.</returns>
    internal static bool TryAdaptForNativeWorld(ModelDocument document, string sourceIdentity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        return TryAdapt(document, out scene, out unsupportedReason, true, sourceIdentity, cancellationToken,
            forPlacedWorld: true);
    }

    /// <summary>Copies an admitted scene while keeping native draw order and prepared export-normal policies explicit.</summary>
    /// <param name="document">The complete retained source and its original declarations.</param>
    /// <param name="scene">The independent validated scene, or null after a capability refusal.</param>
    /// <param name="unsupportedReason">The unrepresented capability requiring the existing compatibility path.</param>
    /// <param name="forNativePreview">Applies existing direct-preview smoothing and source BinMesh draw ordering.</param>
    /// <param name="sourceIdentity">The caller's exact optional source label; it grants no ownership.</param>
    /// <param name="cancellationToken">Cancels admission, copying and normal/metadata preparation.</param>
    /// <param name="forPlacedWorld">Selects the existing placed-DDM policy.</param>
    /// <param name="dffPreview">Selects the existing DFF static or complete rest-skin source profile.</param>
    /// <param name="forDffExport">Validates exact prepared source corners and applies export normal votes once, retaining prepared order.</param>
    /// <param name="forAnimatedThps3Export">Uses exact roster-skin admission with the existing portable material projection.</param>
    /// <returns>True only after the complete source snapshot passes its selected policy.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="InvalidDataException">Mapped source data is malformed.</exception>
    /// <exception cref="OperationCanceledException">Preparation is canceled without publishing a partial snapshot.</exception>
    private static bool TryAdapt(ModelDocument document, [NotNullWhen(true)] out SharedModelDocument? scene,
        out string? unsupportedReason, bool forNativePreview, string? sourceIdentity, CancellationToken cancellationToken,
        bool forPlacedWorld = false, DffNativePreviewKind dffPreview = DffNativePreviewKind.None, bool forDffExport = false,
        bool forAnimatedThps3Export = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        scene = null;
        var forStaticDff = dffPreview != DffNativePreviewKind.None;
        var skinned = dffPreview == DffNativePreviewKind.SkinnedRest;
        unsupportedReason = skinned ? DffSkinnedSceneAdapter.UnsupportedReason(document, cancellationToken,
            sourceCoordinateRoot: forAnimatedThps3Export) : null;
        unsupportedReason ??= UnsupportedReason(document, forPlacedWorld, cancellationToken, dffPreview, forDffExport,
            allowDffAnimation: forAnimatedThps3Export);
        cancellationToken.ThrowIfCancellationRequested();
        if (unsupportedReason is not null)
        {
            return false;
        }
        RwMaterial[]? dffTextureMaterials = null;
        (int PrimitiveIndex, int[] Indices)[][]? dffOrders = null;
        if (forAnimatedThps3Export)
        {
            if (document.Meshes.SelectMany(static mesh => mesh.Primitives)
                .Any(static primitive => primitive.Skin?.InverseBindMatrices is not null))
            {
                unsupportedReason = "An alternate costume bind palette requires a separate interchange admission.";
                return false;
            }

            var source = (RenderWareDffNativeSource)document.NativeSource!;
            unsupportedReason = DffPs2SkinMaterialAdmission.Check(document, source, out var originals, out _,
                cancellationToken);
            if (unsupportedReason is not null || !DffBinMeshPrimitiveOrder.TryCreate(document, true, out _,
                out unsupportedReason, cancellationToken, validateWithoutBinMesh: true, sourceOpaqueProgram: true))
            {
                return false;
            }

            dffTextureMaterials = originals.Select(static item => item.Material).ToArray();
        }
        else if (forNativePreview || forDffExport)
        {
            unsupportedReason = forStaticDff
                ? StaticDffUnsupportedReason(document, out dffTextureMaterials, skinned, cancellationToken)
                : NativePreviewUnsupportedReason(document, forPlacedWorld, cancellationToken);
            if (unsupportedReason is not null)
            {
                return false;
            }
            if (forStaticDff)
            {
                if (!DffBinMeshPrimitiveOrder.TryCreate(document, skinned, out var originalOrder,
                    out unsupportedReason, cancellationToken, validateWithoutBinMesh: forDffExport))
                {
                    return false;
                }
                // Export keeps its prepared geometry/material ordering; only native preview changes draw order.
                dffOrders = forNativePreview ? originalOrder : null;
            }
        }

        var (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(document, !forStaticDff || forAnimatedThps3Export, cancellationToken);
        var materials = new List<SceneMaterial>(document.Materials.Count);
        for (var materialIndex = 0; materialIndex < document.Materials.Count; materialIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var material = document.Materials[materialIndex];
            SceneTextureBinding? binding = null;
            if (material.TextureIndex is { } image && (uint)image < (uint)images.Count)
            {
                var samplerIndex = image;
                if (forStaticDff && !forAnimatedThps3Export)
                {
                    samplerIndex = samplers.Count;
                    samplers.Add(DffSampler(dffTextureMaterials![materialIndex].TextureSampler!));
                }
                binding = new SceneTextureBinding(image, samplerIndex);
            }
            var ddmState = forNativePreview && !forStaticDff
                ? material.NativeMetadata.OfType<DdmBlendRenderMetadata>().FirstOrDefault() : null;
            var cutout = ddmState?.SourceAlphaMode == DdmSourceAlphaMode.Cutout;
            var disableCulling = ddmState is not null && (ddmState.Flags & 2) != 0;
            materials.Add(new SceneMaterial(material.Name, material.BaseColor, binding, NeutralSceneCopy.Alpha(material.AlphaMode),
                material.AlphaCutoff, material.DoubleSided, material.Unlit,
                MaterialExtras(material, forStaticDff, dffTextureMaterials?[materialIndex]))
            {
                // The generic DFF GLB writer explicitly uses dielectric roughness-one PBR for lit surfaces.
                // Existing DDM preview lighting remains unchanged.
                LightingModel = forStaticDff && !material.Unlit
                    ? SceneLightingModel.MetallicRoughness : SceneLightingModel.Lambert,
                RenderState = cutout || disableCulling
                    ? new SceneRenderState(
                        alphaTest: cutout
                            ? new SceneAlphaTest(SceneCompareFunction.Greater, 149d / 255d, 149) : null,
                        cull: disableCulling ? SceneCullMode.None : null)
                    : null
            });
        }
        var fallbackIndex = materials.Count;
        if (document.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Any(primitive => (uint)primitive.MaterialIndex >= (uint)materials.Count))
        {
            materials.Add(new SceneMaterial("default", Vector4.One, doubleSided: true));
        }

        var meshes = new List<SceneMesh>(document.Meshes.Count);
        for (var meshIndex = 0; meshIndex < document.Meshes.Count; meshIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mesh = document.Meshes[meshIndex];
            var dffOrder = dffOrders?[meshIndex];
            var primitives = new List<ScenePrimitive>(mesh.Primitives.Count);
            var smoothing = (forNativePreview || forDffExport) && !document.PreserveVertexNormals
                ? DdmNormalSmoothing.Create(mesh, document.Materials.Count, cancellationToken) : null;
            for (var outputIndex = 0; outputIndex < mesh.Primitives.Count; outputIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var primitiveIndex = dffOrder?[outputIndex].PrimitiveIndex ?? outputIndex;
                var primitive = mesh.Primitives[primitiveIndex];
                var vertices = NeutralSceneCopy.Vertices(primitive, primitiveIndex, smoothing, cancellationToken);
                var material = (uint)primitive.MaterialIndex < (uint)document.Materials.Count
                    ? primitive.MaterialIndex : fallbackIndex;
                primitives.Add(new ScenePrimitive(primitive.Name, vertices, dffOrder?[outputIndex].Indices ?? primitive.Indices, material,
                    SceneColorEncoding.UnsignedShortNormalized, skinInfluences: skinned
                        ? DffSkinnedSceneAdapter.CopyInfluences(primitive.Skin!, cancellationToken) : null));
            }
            meshes.Add(new SceneMesh(mesh.Name, primitives));
        }
        var nodes = document.Nodes.Select(static node =>
            new SceneNode(node.Name, node.Transform, node.ChildNodeIndices, node.MeshIndex)).ToArray();
        var scenes = NeutralSceneCopy.Scenes(document);
        SceneSkin[] skins = [];
        if (skinned)
        {
            (nodes, scenes, skins) = DffSkinnedSceneAdapter.CreateHierarchy(document, nodes, scenes, cancellationToken);
        }
        scene = new SharedModelDocument(forStaticDff ? "DFF" : "DDM", document.Name, scenes, nodes, meshes, materials, images, samplers,
            skins: skins, animations: skinned ? DffSkaAnimationAdmission.Copy(document, nodes.Length - document.Skeletons[0].Bones.Count, cancellationToken) : [],
            sourceIdentity: sourceIdentity,
            extrasJson: forDffExport ? DffExportSourceMetadata.Create(document, cancellationToken) : null);
        if (forPlacedWorld)
        {
            _ = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, cancellationToken);
        }
        else
        {
            SceneValidation.Validate(scene, cancellationToken);
        }
        return true;
    }

    /// <summary>Matches native smoothing votes without welding or reindexing the neutral output.</summary>
    /// <param name="model">The newly built, exclusively owned neutral graph.</param>
    /// <param name="document">The stable native document that supplied the indexed geometry.</param>
    /// <param name="cancellationToken">Cancels source aggregation and output updates.</param>
    internal static void ApplyNativeNormalSmoothing(SharpGLTF.Schema2.ModelRoot model, ModelDocument document,
        CancellationToken cancellationToken)
    {
        for (var meshIndex = 0; meshIndex < document.Meshes.Count; meshIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mesh = document.Meshes[meshIndex];
            var smoothing = DdmNormalSmoothing.Create(mesh, document.Materials.Count, cancellationToken);
            for (var primitiveIndex = 0; primitiveIndex < mesh.Primitives.Count; primitiveIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var primitive = mesh.Primitives[primitiveIndex];
                var accessor = model.LogicalMeshes[meshIndex].Primitives[primitiveIndex].GetVertexAccessor("NORMAL");
                var normals = accessor.AsVector3Array();
                for (var index = 0; index < primitive.Vertices.Length; index++)
                {
                    if ((index & 1023) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                    if (smoothing.TryGetNormal(primitiveIndex, primitive.Vertices[index].Position, out var normal))
                    {
                        normals[index] = normal;
                    }
                }
                accessor.UpdateBounds();
            }
        }
    }

    /// <summary>Retains unresolved textures and active DDM blend effects on the compatibility viewer without restricting exports.</summary>
    private static string? NativePreviewUnsupportedReason(ModelDocument document, bool forPlacedWorld,
        CancellationToken cancellationToken)
    {
        if (forPlacedWorld && (document.Nodes.Any(static node => node.Name.StartsWith("sky__", StringComparison.OrdinalIgnoreCase)) ||
            document.Meshes.Any(static mesh => mesh.Name.StartsWith("sky__", StringComparison.OrdinalIgnoreCase))))
        {
            return "DDM sky behavior retains the compatibility viewer.";
        }
        foreach (var material in document.Materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourceStates = material.NativeMetadata.OfType<DdmBlendRenderMetadata>().ToArray();
            if (forPlacedWorld && material.AlphaMode != ModelAlphaMode.Opaque &&
                !sourceStates.Any(static state => state.SourceAlphaMode == DdmSourceAlphaMode.Cutout))
            {
                return "Nonopaque placed-DDM surfaces without an admitted source alpha test retain the compatibility viewer.";
            }
            foreach (var metadata in sourceStates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((metadata.Flags & ~3u) != 0)
                {
                    return "Unknown DDM material flag bits retain the compatibility viewer.";
                }
                if (metadata.TextureState is { HasDetail: true } || (metadata.PsxTextureFlags.GetValueOrDefault() & 0x200) != 0)
                {
                    return "DDM detail-texture modulation requires its native texture-stage implementation; it retains the compatibility viewer.";
                }
                if (metadata.TextureState is { HasPolygonOffset: true } || (metadata.PsxTextureFlags.GetValueOrDefault() & 0x10) != 0)
                {
                    return "DDM authored polygon offset requires a proven matching depth domain; it retains the compatibility viewer.";
                }
                if ((metadata.Flags & 1) != 0 || metadata.SourceAlphaMode is DdmSourceAlphaMode.Additive or DdmSourceAlphaMode.AlphaBlend)
                {
                    return "DDM display-domain blend effects require a native output-domain implementation; they retain the compatibility viewer.";
                }
                var namedTexture = !string.IsNullOrWhiteSpace(metadata.TextureName) &&
                    !metadata.TextureName.Equals("No_Texture_Map", StringComparison.OrdinalIgnoreCase);
                if (namedTexture && metadata.TextureDeclarationUnresolved)
                {
                    return "DDM companion texture-stage declarations are missing or ambiguous; they retain the compatibility viewer.";
                }
                if (namedTexture &&
                    (material.TextureIndex is not { } textureIndex || (uint)textureIndex >= (uint)document.Textures.Count))
                {
                    return "An unresolved named DDM texture retains the compatibility viewer.";
                }
                if (namedTexture && metadata.SourceAlphaMode == DdmSourceAlphaMode.Unknown)
                {
                    return "DDM texture alpha state requires its original DDS format and companion flags; it retains the compatibility viewer.";
                }
            }
        }
        return null;
    }

    /// <summary>Admits only already prepared ordinary DFF surfaces and retains every unsupported effect on fallback.</summary>
    /// <param name="document">The static source after common geometry and extension validation.</param>
    /// <param name="textureMaterials">Original material occurrences only when source-complete textured admission succeeds.</param>
    /// <param name="skinned">Whether the independent original skin gate has already admitted this rest domain.</param>
    /// <param name="cancellationToken">Cancels material admission before any neutral output is published.</param>
    /// <returns>A capability reason, or null when each original material can retain its prepared portable meaning.</returns>
    private static string? StaticDffUnsupportedReason(ModelDocument document, out RwMaterial[]? textureMaterials,
        bool skinned, CancellationToken cancellationToken)
    {
        textureMaterials = null;
        if (document.NativeSource is not RenderWareDffNativeSource source)
        {
            return "DFF static preview requires the original parsed source declarations.";
        }
        if (source.Clump.NativePreviewUnsupportedReason is { } sourceReason)
        {
            return sourceReason;
        }
        if (source.Clump.Frames.Length == 0 || source.Clump.Geometries.Length == 0 || source.Clump.Atomics.Length == 0)
        {
            return "Incomplete DFF source geometry retains the compatibility viewer.";
        }
        foreach (var geometry in source.Clump.Geometries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (geometry is null || geometry.SourceMorphTargetCount != 1 || geometry.Vertices.Length == 0)
            {
                return "DFF static preview requires one observed morph target with original position data per geometry.";
            }
            if (geometry.NeversoftGeometry is not null ||
                geometry.Materials.Any(static material => material.NeversoftMaterial is not null || material.NeversoftTexture is not null))
            {
                return "DFF Neversoft declarations require their selected native material route or compatibility conversion.";
            }
        }
        foreach (var atomic in source.Clump.Atomics)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (atomic is null || (!skinned && atomic.SkinData is not null) ||
                (uint)atomic.FrameIndex >= (uint)source.Clump.Frames.Length ||
                (uint)atomic.GeometryIndex >= (uint)source.Clump.Geometries.Length)
            {
                return "Original DFF skin or unresolved atomic declarations retain the compatibility viewer.";
            }
        }
        if (document.Textures.Count != 0 || document.Materials.Any(static material => material.TextureIndex.HasValue) ||
            source.Clump.Geometries.Any(static geometry => geometry.Materials.Any(static material =>
                material.TextureSampler is not null || !string.IsNullOrWhiteSpace(material.TextureName))))
        {
            var textureReason = DffTextureUnsupportedReason(document, source.Clump, out textureMaterials,
                cancellationToken);
            if (textureReason is not null)
            {
                return textureReason;
            }
        }
        foreach (var material in document.Materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (material.TextureIndex is { } bound && (uint)bound >= (uint)document.Textures.Count)
            {
                return "An invalid DFF texture binding retains the compatibility viewer.";
            }
            if (material.NativeMetadata.Count > 1)
            {
                return "Multiple DFF material declarations retain the compatibility viewer.";
            }
            foreach (var metadata in material.NativeMetadata.Cast<RwGsAlphaRenderMetadata>())
            {
                if (metadata.GsAlpha != 0 || metadata.IsAdditive || metadata.IsSubtractive || metadata.IsBlend)
                {
                    return "An active, unknown or contradictory DFF GS-alpha declaration retains the compatibility viewer.";
                }
                if (!string.IsNullOrWhiteSpace(metadata.TextureName) && material.TextureIndex is null)
                {
                    return "An unresolved named DFF texture retains the compatibility viewer.";
                }
            }
        }
        return null;
    }

    /// <summary>Matches normalized material occurrences to the original declarations without reopening their companion.</summary>
    /// <param name="document">The existing prepared document; image bytes and material values remain borrowed and unchanged.</param>
    /// <param name="clump">The parser-certified source whose geometry/material order the existing writer preserves.</param>
    /// <param name="sourceMaterials">An occurrence-ordered source array on success, or null on rejection.</param>
    /// <param name="cancellationToken">Cancels bounded material/image admission.</param>
    /// <returns>A fallback reason, or null for complete explicit level-zero sampling.</returns>
    private static string? DffTextureUnsupportedReason(ModelDocument document, RwDffClump clump,
        out RwMaterial[]? sourceMaterials, CancellationToken cancellationToken)
    {
        const string incomplete = "DFF texture sampling requires source-complete preparation before native preview.";
        sourceMaterials = null;
        var originals = new List<RwMaterial>(document.Materials.Count);
        foreach (var geometry in clump.Geometries)
        {
            var textured = false;
            foreach (var original in geometry.Materials)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (original is null)
                {
                    return incomplete;
                }
                originals.Add(original);
                textured |= !string.IsNullOrEmpty(original.TextureName);
            }
            if (textured && (geometry.UVs is null || geometry.UVs.Length != geometry.Vertices.Length))
            {
                return "Textured DFF requires complete original texture coordinates.";
            }
        }
        if (originals.Count != document.Materials.Count)
        {
            return incomplete;
        }
        var referencedImages = new bool[document.Textures.Count];
        for (var index = 0; index < originals.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var original = originals[index];
            var material = document.Materials[index];
            var expectedName = original.TextureName ?? $"mat_{original.R}_{original.G}_{original.B}_{original.A}";
            var expectedColor = new Vector4(original.R / 255f, original.G / 255f,
                original.B / 255f, original.A / 255f);
            if (!string.Equals(material.Name, expectedName, StringComparison.Ordinal) ||
                material.BaseColor != expectedColor || material.NativeMetadata.Count != 1 ||
                material.NativeMetadata[0] is not RwGsAlphaRenderMetadata gs ||
                gs.GsAlpha != original.GsAlpha || gs.GsAlphaFix != original.GsAlphaFix ||
                gs.IsAdditive != original.IsAdditive || gs.IsSubtractive != original.IsSubtractive ||
                gs.IsBlend != original.IsBlend ||
                !string.Equals(gs.TextureName, original.TextureName, StringComparison.Ordinal))
            {
                return incomplete;
            }
            if (string.IsNullOrEmpty(original.TextureName))
            {
                if (material.TextureIndex.HasValue || original.TextureSampler is not null)
                {
                    return incomplete;
                }
                continue;
            }
            if (!string.IsNullOrEmpty(original.MaskName) || original.TextureSampler is not { } sampler ||
                (sampler.RawWord & 0xFFFE0000u) != 0 || sampler.FilterMode is < 1 or > 6 ||
                sampler.AddressU is < 1 or > 3 || sampler.AddressV is < 1 or > 3 ||
                material.TextureIndex is not { } imageIndex ||
                (uint)imageIndex >= (uint)document.Textures.Count ||
                !string.Equals(document.Textures[imageIndex].Name, original.TextureName,
                    StringComparison.OrdinalIgnoreCase))
            {
                return incomplete;
            }
            if (sampler.FilterMode is >= 3 and <= 6)
            {
                return "DFF mip filtering requires source-complete authored or generated mip preparation.";
            }
            referencedImages[imageIndex] = true;
        }
        if (referencedImages.Any(static referenced => !referenced))
        {
            return incomplete;
        }
        sourceMaterials = originals.ToArray();
        return null;
    }

    /// <summary>Copies an already admitted explicit non-mip sampler independently from the deduplicated PNG image.</summary>
    /// <param name="sampler">The exact parser-observed material sampler, restricted to modes one and two.</param>
    /// <returns>The equivalent native level-zero sampler; no compatibility defaults are introduced.</returns>
    /// <exception cref="InvalidDataException">The caller supplied a sampler outside the admitted profile.</exception>
    private static SceneSampler DffSampler(RwTextureSampler sampler)
    {
        var filter = sampler.FilterMode switch
        {
            1 => SceneTextureFilter.Nearest,
            2 => SceneTextureFilter.Linear,
            _ => throw new InvalidDataException("Unsupported DFF non-mip texture filtering.")
        };
        return new SceneSampler(DffWrap(sampler.AddressU), DffWrap(sampler.AddressV), filter, filter);
    }

    /// <summary>Copies a source addressing declaration after the parser has applied vertical-axis inheritance.</summary>
    /// <param name="address">One for repeat, two for mirrored repeat or three for clamp.</param>
    /// <returns>The corresponding native addressing mode.</returns>
    /// <exception cref="InvalidDataException">The declaration has no supported native representation.</exception>
    private static SceneTextureWrap DffWrap(byte address) => address switch
    {
        1 => SceneTextureWrap.Repeat,
        2 => SceneTextureWrap.MirroredRepeat,
        3 => SceneTextureWrap.ClampToEdge,
        _ => throw new InvalidDataException("Unsupported DFF texture addressing.")
    };

    /// <summary>Preserves all unsupported native rendering and deformation families on their established path.</summary>
    /// <summary>Refuses unrepresented domains before copying geometry, including unresolved DFF export material groups.</summary>
    /// <param name="document">The original complete source document.</param><param name="forPlacedWorld">Selects existing placed-DDM admission.</param>
    /// <param name="cancellationToken">Cancels metadata, vertex and triangle traversal.</param>
    /// <param name="dffPreview">Selects existing static/rest-skin DFF admission.</param>
    /// <param name="forDffExport">Requires real material occurrences rather than merging compatibility fallback normal groups.</param>
    /// <param name="allowDffAnimation">The dedicated roster-skin gate validates the exact original animation.</param>
    /// <returns>The first capability requiring compatibility, or null for a complete supported domain.</returns>
    /// <exception cref="InvalidDataException">A primitive has incomplete or invalid triangle indices.</exception>
    /// <exception cref="OperationCanceledException">Source-domain inspection is canceled.</exception>
    private static string? UnsupportedReason(ModelDocument document, bool forPlacedWorld, CancellationToken cancellationToken,
        DffNativePreviewKind dffPreview = DffNativePreviewKind.None, bool forDffExport = false, bool allowDdmBackground = false,
        bool allowDffAnimation = false)
    {
        var forStaticDff = dffPreview != DffNativePreviewKind.None;
        var skinned = dffPreview == DffNativePreviewKind.SkinnedRest;
        var expectedKind = ModelSourceKind.Ddm;
        if (forPlacedWorld)
        {
            expectedKind = ModelSourceKind.DdmPlacedLevel;
        }
        else if (forStaticDff)
        {
            expectedKind = ModelSourceKind.RenderWareDff;
        }
        if (document.SourceKind != expectedKind)
        {
            if (forStaticDff)
            {
                return "Only static RenderWare DFF documents use this preview adapter.";
            }
            return forPlacedWorld ? "Only placed DDM documents use this world adapter." : "Only ordinary DDM documents use this pilot.";
        }
        if ((!skinned && (document.Skeletons.Count > 0 || document.Animations.Count > 0)) ||
            (forDffExport && !allowDffAnimation && document.Animations.Count > 0) || document.PerspectiveCameras.Count > 0)
        {
            return "Skin, animation and camera domains retain the native exporter.";
        }
        if (document.NativeMetadata.Any(metadata => !allowDdmBackground || metadata is not PsxSkyBackdropMetadata) || document.VisibilityGroups.Count > 0 ||
            document.Nodes.Any(static node => node.NativeMetadata.Count > 0))
        {
            return "Native scene, visibility and node behavior retain the native exporter.";
        }
        if (document.Materials.Any(material => material.NativeMetadata.Any(metadata =>
            forStaticDff ? metadata is not RwGsAlphaRenderMetadata : metadata is not DdmBlendRenderMetadata)))
        {
            if (forStaticDff)
            {
                return "A non-RenderWare material extension requires its native rendering policy.";
            }
            return "A non-DDM material extension requires its native rendering policy.";
        }
        if (document.Textures.Any(static texture => texture.NativePspMipLevels is not null || texture.PngBytes is not { Length: > 0 }))
        {
            return "Native mip data or an unresolved image requires the existing texture path.";
        }
        if (document.Meshes.Count == 0)
        {
            return "Empty documents retain the native empty-result behavior.";
        }
        foreach (var mesh in document.Meshes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mesh.NativeMetadata.Count > 0)
            {
                return "Native mesh behavior retains the existing exporter.";
            }
            if (mesh.Primitives.Count == 0)
            {
                return "Empty meshes retain the native empty-result behavior.";
            }
            foreach (var primitive in mesh.Primitives)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (forDffExport && (uint)primitive.MaterialIndex >= (uint)document.Materials.Count)
                {
                    return "Unresolved DFF material occurrences retain the compatibility writer's separate fallback and normal groups.";
                }
                if ((!skinned && primitive.Skin is not null) || primitive.MorphTargets is { Count: > 0 } ||
                    primitive.NativeMetadata.Any(metadata => !allowDdmBackground || metadata is not PsxSkyRenderMetadata))
                {
                    return forStaticDff
                        ? "Skin, morph and native primitive data retain the DFF compatibility viewer."
                        : "Skin, morph and native primitive data are outside the ordinary DDM pilot.";
                }
                if (primitive.Topology != ModelPrimitiveTopology.Triangles || primitive.Indices.Length == 0)
                {
                    return "Non-triangle or empty primitives retain the native writer.";
                }
                for (var index = 0; index < primitive.Vertices.Length; index++)
                {
                    if ((index & 1023) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                    var vertex = primitive.Vertices[index];
                    if (vertex.PsxPacketColor.HasValue || vertex.PsxPrimitiveFlags != Vector3.Zero ||
                        vertex.TextureWibble.HasValue || vertex.ColourPulseChannel != 0)
                    {
                        return "Native packet color, wibble and pulse attributes retain the existing vertex writer.";
                    }
                    if (vertex.Color.X is < 0 or > 1 || vertex.Color.Y is < 0 or > 1 ||
                        vertex.Color.Z is < 0 or > 1 || vertex.Color.W is < 0 or > 1)
                    {
                        return "Native overbright colors retain the existing floating-point vertex path.";
                    }
                }
                if (HasCoincidentTriangleCorners(primitive, forStaticDff ? "DFF" : "DDM", cancellationToken))
                {
                    return "Triangles with coincident corners retain native triangle rejection and smoothing.";
                }
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return null;
    }

    /// <summary>Declines triangles with coincident corners before the pinned native writer's vertex-rejection policy matters.</summary>
    /// <param name="primitive">A triangle primitive already accepted by the native-feature gate.</param>
    /// <param name="cancellationToken">Cancels inspection of long index arrays.</param>
    /// <param name="format">The already selected source profile used only for malformed-index diagnostics.</param>
    /// <returns>True when any triangle contains two exactly coincident positions.</returns>
    /// <exception cref="InvalidDataException">The primitive has incomplete or out-of-range indices.</exception>
    private static bool HasCoincidentTriangleCorners(ModelPrimitive primitive, string format, CancellationToken cancellationToken)
    {
        if (primitive.Indices.Length % 3 != 0)
        {
            throw new InvalidDataException($"{format} contains incomplete triangle indices.");
        }
        for (var corner = 0; corner < primitive.Indices.Length; corner += 3)
        {
            if ((corner & 1023) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            var first = primitive.Indices[corner];
            var second = primitive.Indices[corner + 1];
            var third = primitive.Indices[corner + 2];
            if ((uint)first >= (uint)primitive.Vertices.Length || (uint)second >= (uint)primitive.Vertices.Length ||
                (uint)third >= (uint)primitive.Vertices.Length)
            {
                throw new InvalidDataException($"{format} contains an out-of-range triangle index.");
            }
            var a = primitive.Vertices[first].Position;
            var b = primitive.Vertices[second].Position;
            var c = primitive.Vertices[third].Position;
            if (a == b || a == c || b == c)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Preserves admitted raw material records without replacing or inventing their prepared portable surface.</summary>
    /// <param name="material">A source material whose complete extension list passed the corresponding profile gate.</param>
    /// <param name="forStaticDff">Selects the explicitly inactive RenderWare GS declaration instead of DDM metadata.</param>
    /// <param name="sourceMaterial">The matching original textured-profile occurrence, or null for existing untextured/DDM paths.</param>
    /// <returns>Scoped immutable source JSON, or null when the source declared no extension.</returns>
    private static string? MaterialExtras(RenderMaterial material, bool forStaticDff, RwMaterial? sourceMaterial = null)
    {
        if (material.NativeMetadata.Count == 0)
        {
            return null;
        }
        var records = new JsonArray();
        if (forStaticDff)
        {
            foreach (var metadata in material.NativeMetadata.Cast<RwGsAlphaRenderMetadata>())
            {
                records.Add((JsonNode)new JsonObject
                {
                    ["kind"] = metadata.Kind,
                    ["gsAlpha"] = metadata.GsAlpha,
                    ["gsAlphaFix"] = metadata.GsAlphaFix,
                    ["isAdditive"] = metadata.IsAdditive,
                    ["isSubtractive"] = metadata.IsSubtractive,
                    ["isBlend"] = metadata.IsBlend,
                    ["textureName"] = metadata.TextureName
                });
            }
            var extras = new JsonObject
            {
                ["neversoftRwGsAlpha"] = new JsonObject { ["version"] = 1, ["records"] = records }
            };
            if (sourceMaterial?.TextureSampler is { } sampler)
            {
                extras["neversoftRwTextureSampler"] = new JsonObject
                {
                    ["version"] = 1,
                    ["policy"] = "dffDeclaration",
                    ["rawWord"] = sampler.RawWord,
                    ["filterMode"] = sampler.FilterMode,
                    ["addressU"] = sampler.AddressU,
                    ["addressV"] = sampler.AddressV,
                    ["requestsGeneratedMipmaps"] = sampler.RequestsGeneratedMipmaps,
                    ["textureName"] = sourceMaterial.TextureName,
                    ["maskName"] = sourceMaterial.MaskName
                };
            }
            return SceneJson.Serialize(extras);
        }
        foreach (var metadata in material.NativeMetadata.Cast<DdmBlendRenderMetadata>())
        {
            records.Add((JsonNode)new JsonObject
            {
                ["kind"] = metadata.Kind,
                ["blendMode"] = metadata.BlendMode,
                ["drawOrder"] = metadata.DrawOrder,
                ["flags"] = metadata.Flags,
                ["psxTextureIndex"] = metadata.PsxTextureIndex,
                ["legacyFieldMeaning"] = "blendMode is flags; drawOrder is the PSX texture-name index, never draw priority",
                ["psxTextureFlags"] = metadata.PsxTextureFlags,
                ["sourceAlphaBits"] = metadata.SourceAlphaBits,
                ["sourceAlphaMode"] = metadata.SourceAlphaMode.ToString(),
                ["portableApproximation"] = metadata.PortableApproximation,
                ["detailIndex"] = metadata.TextureState?.DetailIndex,
                ["textureDeclarationUnresolved"] = metadata.TextureDeclarationUnresolved,
                ["detailName"] = metadata.TextureState?.DetailName,
                ["detailUvScale"] = metadata.TextureState?.DetailUvScale,
                ["detailDdsResolved"] = metadata.TextureState?.DetailDds is { Length: > 0 },
                ["clampU"] = metadata.TextureState?.ClampU,
                ["clampV"] = metadata.TextureState?.ClampV,
                ["linearMipFilter"] = metadata.TextureState?.LinearMipFilter,
                ["sourcePolygonOffsetFactor"] = metadata.TextureState?.PolygonOffsetFactor,
                ["sourcePolygonOffsetUnits"] = metadata.TextureState?.PolygonOffsetUnits,
                ["sourceSphereCenter"] = new JsonArray(metadata.SourceSphereCenter.X, metadata.SourceSphereCenter.Y, metadata.SourceSphereCenter.Z),
                ["sourceSphereRadius"] = metadata.SourceSphereRadius,
                ["textureName"] = metadata.TextureName,
                ["diffuseR"] = metadata.DiffuseR,
                ["diffuseG"] = metadata.DiffuseG,
                ["diffuseB"] = metadata.DiffuseB,
                ["diffuseA"] = metadata.DiffuseA
            });
        }
        return SceneJson.Serialize(new JsonObject { ["neversoftDdmBlend"] = new JsonObject { ["version"] = 2, ["records"] = records } });
    }

}
