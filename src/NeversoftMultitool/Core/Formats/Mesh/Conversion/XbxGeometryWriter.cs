using System.Collections;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using ParsedXbxScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Xbox/PC scenes, including THPS4's early delimiter-free layout:
///     indexed triangles and degenerate-strip decoding with multi-pass
///     materials. Optional material offsets and name/metadata tags allow
///     authored sky/main/shell scenes to append into one document.
/// </summary>
internal static class XbxGeometryWriter
{
    private const string OpaqueAlphaMode = "OPAQUE";

    public static void PopulateXbxScene(
        ModelDocument document,
        ParsedXbxScene scene,
        MeshChecksumTextureResolver? textureProvider,
        float coordinateScale = 1f,
        Ps2Skeleton? explicitSkeleton = null,
        int materialStartIndex = 0,
        string? namePrefix = null,
        NativeRenderMetadata? primitiveMetadata = null,
        string? textureNamePrefix = null)
    {
        if (!float.IsFinite(coordinateScale) || coordinateScale <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(coordinateScale), coordinateScale,
                "Coordinate scale must be a finite positive number.");
        }

        if (materialStartIndex < 0 || materialStartIndex > document.Materials.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(materialStartIndex));
        }

        int? skeletonIndex = null;
        if (CanEmitExplicitSkin(scene, explicitSkeleton, coordinateScale))
        {
            skeletonIndex = document.Skeletons.Count;
            document.Skeletons.Add(Ps2SceneGeometryWriter.BuildPs2Skeleton(explicitSkeleton!));
        }

        AppendGeometry(document, scene, textureProvider, coordinateScale, skeletonIndex,
            materialStartIndex, namePrefix ?? string.Empty, primitiveMetadata, textureNamePrefix);
    }

    /// <summary>Appends a PC shop part onto the document's one shared, already-bound character rig.</summary>
    internal static void AppendThps4PcSkaterPart(ModelDocument document, ParsedXbxScene scene,
        MeshChecksumTextureResolver textureProvider, string prefix, Matrix4x4[]? inverseBindMatrices, CancellationToken token)
    {
        var rig = document.Skeletons.Single();
        Thps4PcSkinAnimation.ValidateVertices(scene, rig.Bones.Count, token);
        var materialStart = MeshModelParser.AppendXbxMaterials(document, scene, prefix);
        var previousTriangles = document.TriangleCount;
        AppendGeometry(document, scene, textureProvider, 1f, 0, materialStart, prefix, null, prefix, inverseBindMatrices);
        if (document.TriangleCount == previousTriangles)
            throw new InvalidDataException($"The THPS4 Windows skater part '{prefix}' contains no bound triangles.");
    }

    private static void AppendGeometry(ModelDocument document, ParsedXbxScene scene,
        MeshChecksumTextureResolver? textureProvider, float coordinateScale, int? skeletonIndex,
        int materialStartIndex, string prefix, NativeRenderMetadata? primitiveMetadata, string? textureNamePrefix,
        Matrix4x4[]? inverseBindMatrices = null)
    {
        var materialMap = new Dictionary<uint, int>();
        for (var i = 0;
             i < scene.Materials.Length && materialStartIndex + i < document.Materials.Count;
             i++)
        {
            var documentMaterialIndex = materialStartIndex + i;
            materialMap[scene.Materials[i].Checksum] = documentMaterialIndex;
            ApplyXbxMaterial(
                document,
                document.Materials[documentMaterialIndex],
                scene.Materials[i],
                textureProvider,
                textureNamePrefix);
        }

        var hierarchyTransforms = ResolveHierarchyTransforms(scene, coordinateScale);

        foreach (var sector in scene.Sectors)
        {
            var sectorName = prefix + (sector.Name ?? $"sector_{sector.Checksum:X8}");
            var rigidMesh = sector.RigidTransform.HasValue ? new ModelMesh { Name = sectorName } : null;
            Matrix4x4? hierarchyPlacement = hierarchyTransforms.TryGetValue(sector.BoneIndex, out var resolved)
                ? resolved : null;
            foreach (var xbxMesh in sector.Meshes)
            {
                if (xbxMesh.Vertices.Length < 3 || xbxMesh.FaceIndices.Length < 3)
                {
                    continue;
                }

                if (!materialMap.TryGetValue(xbxMesh.MaterialChecksum, out var materialIndex))
                {
                    materialIndex = ModelDocumentGeometryAdapter.AddMaterial(document, new RenderMaterial
                    {
                        Name = ModelDocumentGeometryAdapter.ResolveQbName(xbxMesh.MaterialChecksum,
                            $"mat_{xbxMesh.MaterialChecksum:X8}")
                    });
                }

                var mesh = rigidMesh ?? new ModelMesh { Name = sectorName };
                var vertices = new List<ModelVertex>();
                var indices = new List<int>();
                var influences = skeletonIndex.HasValue && sector.IsSkinned
                    ? new List<ModelBoneInfluences>()
                    : null;
                var reverseWinding = document.Materials[materialIndex].NativeMetadata
                    .OfType<PspGeMaterialRenderMetadata>()
                    .Any(static metadata => metadata.State is { CullEnable: 1, CullMode: 1 });
                AddXbxTriangles(vertices, indices, influences, xbxMesh, coordinateScale, reverseWinding);

                var skin = influences is { Count: > 0 }
                    ? new ModelSkinBinding
                    {
                        SkeletonIndex = skeletonIndex!.Value,
                        Influences = influences.ToArray(),
                        InverseBindMatrices = inverseBindMatrices
                    }
                    : null;
                var primitive = ModelDocumentGeometryAdapter.AddPrimitive(
                    mesh, "triangles", materialIndex, vertices, indices, skin);
                if (primitive != null && primitiveMetadata != null)
                {
                    primitive.NativeMetadata.Add(primitiveMetadata);
                }

                if (rigidMesh is null)
                    ModelDocumentGeometryAdapter.AddMeshNode(document, mesh.Name, mesh, hierarchyPlacement);
            }

            if (rigidMesh is { Primitives.Count: > 0 } && sector.RigidTransform is { } placement)
            {
                placement.Translation *= coordinateScale;
                ModelDocumentGeometryAdapter.AddMeshNode(document, sectorName, rigidMesh, placement);
            }
        }

        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
    }

    /// <summary>
    ///     THPS4's CHierarchyObject setup matrices are local-to-parent. Its
    ///     runtime initializes each bone from that matrix, then post-multiplies
    ///     by the already-resolved parent. Matrix4x4 uses the same row-vector
    ///     convention, so the authored world placement is local * parentWorld.
    /// </summary>
    internal static IReadOnlyDictionary<int, Matrix4x4> ResolveHierarchyTransforms(
        ParsedXbxScene scene,
        float coordinateScale = 1f)
    {
        if (!scene.ApplyHierarchyTransforms || scene.Links.Length == 0)
        {
            return EmptyHierarchyTransforms.Instance;
        }

        var worldByLink = new Matrix4x4[scene.Links.Length];
        var worldByBone = new Dictionary<int, Matrix4x4>(scene.Links.Length);
        for (var i = 0; i < scene.Links.Length; i++)
        {
            var link = scene.Links[i];
            var local = link.Transform;
            local.M41 *= coordinateScale;
            local.M42 *= coordinateScale;
            local.M43 *= coordinateScale;

            Matrix4x4 world;
            if (link.ParentIndex == -1)
            {
                world = local;
            }
            else
            {
                if (link.ParentIndex < 0 || link.ParentIndex >= i)
                {
                    throw new InvalidDataException(
                        $"Scene hierarchy link {i} has unresolved parent index {link.ParentIndex}");
                }

                world = local * worldByLink[link.ParentIndex];
            }

            worldByLink[i] = world;
            if (!worldByBone.TryAdd(link.BoneIndex, world))
            {
                throw new InvalidDataException(
                    $"Scene hierarchy has duplicate bone index {link.BoneIndex}");
            }
        }

        return worldByBone;
    }

    private static void ApplyXbxMaterial(
        ModelDocument document,
        RenderMaterial renderMaterial,
        XbxMaterial material,
        MeshChecksumTextureResolver? textureProvider,
        string? textureNamePrefix)
    {
        if (material.PspGe is { } psp)
        {
            ApplyPspGeMaterial(document, renderMaterial, material, psp, textureProvider, textureNamePrefix);
            return;
        }

        if (material.ThawXenV3 != null)
        {
            // +0x0D is the only v3 header render flag independently matched
            // against the Windows twin. Keep the legacy material defaults out
            // of this exact profile.
            renderMaterial.DoubleSided = !material.SingleSided;
            RegisterPass0Texture(
                document,
                renderMaterial,
                material,
                textureProvider,
                textureNamePrefix);
            return;
        }

        var (textureAlphaMode, bakeApplied) =
            RegisterPass0Texture(document, renderMaterial, material, textureProvider, textureNamePrefix);

        // Pass-0 blend mode — not the texture's alpha histogram — decides
        // framebuffer blending: the engine alpha-BLENDS hair/overlay cards
        // (vBLEND_MODE_ADD..BLEND_FIXED = 1..6, DrawOrder-sorted, with
        // AlphaCutoff usually 1 just to kill a==0 texels). Classifying those
        // bimodal textures as MASK@cutoff-1/255 rendered every fringe texel
        // fully opaque WITH depth-write → hair-card z-fighting (billyjoe,
        // boone). Sorted alone never forces BLEND. A baked ADD/SUBTRACT texture
        // (modes 1-4) always framebuffer-blends, even when the SOURCE image was
        // opaque — the bake moved the blend strength into its alpha channel.
        var firstBlendMode = material.Passes.Length > 0 ? material.Passes[0].BlendMode : 0;
        var framebufferBlends = firstBlendMode is >= 1 and <= 6;
        if (framebufferBlends && (textureAlphaMode != OpaqueAlphaMode || bakeApplied))
        {
            renderMaterial.AlphaMode = ModelAlphaMode.Blend;
        }
        else if (textureAlphaMode == "MASK" ||
                 (material.AlphaCutoff >= 1 && textureAlphaMode != OpaqueAlphaMode))
        {
            // Opaque framebuffer write + D3D alpha test (ALPHAREF 0-255, GEQUAL).
            renderMaterial.AlphaMode = ModelAlphaMode.Mask;
            renderMaterial.AlphaCutoff = material.AlphaCutoff >= 1
                ? material.AlphaCutoff / 255f
                : 0.5f;
        }
    }

    private static void ApplyPspGeMaterial(
        ModelDocument document,
        RenderMaterial renderMaterial,
        XbxMaterial material,
        PspGeMaterialInfo state,
        MeshChecksumTextureResolver? textureProvider,
        string? textureNamePrefix)
    {
        renderMaterial.DoubleSided = state.CullEnable != 1 || state.CullMode is not (0 or 1);
        // A GE alpha-test reference does nothing while command 0x22 disables
        // the test. Do not let an image histogram or Xbox pass defaults turn
        // these authored opaque draws into MASK/BLEND materials.
        if (state is { AlphaBlendEnable: 1, Blend: 0x32 })
        {
            renderMaterial.AlphaMode = ModelAlphaMode.Blend;
        }
        else if (state is { AlphaBlendEnable: 0, AlphaTestEnable: 1 }
                                             && PspGeMaterialRenderMetadata.IsPortableAlphaTest(state.AlphaTest))
        {
            renderMaterial.AlphaMode = ModelAlphaMode.Mask;
            renderMaterial.AlphaCutoff = ((state.AlphaTest!.Value >> 8) & 0xFF) / 255f;
        }

        var textureChecksum = material.Passes.Length > 0 ? material.Passes[0].TextureChecksum : (uint?)null;
        var metadata = new PspGeMaterialRenderMetadata(material.Checksum, textureChecksum, state);
        if (textureChecksum is > 0 && textureProvider?.Invoke(textureChecksum.Value) is { Length: > 0 } png)
        {
            // Raw embedded pixels: no Xbox overlay compositor, framebuffer
            // blend bake, alpha scaling, or RGB-double texture modification.
            var textureIndex = ModelDocumentGeometryAdapter.AddTexture(
                document,
                (textureNamePrefix ?? string.Empty) + $"psp_tex_{textureChecksum.Value:X8}",
                png,
                textureChecksum,
                (state.TextureWrap.GetValueOrDefault() & 1) != 0
                    ? ModelTextureWrap.ClampToEdge
                    : ModelTextureWrap.Repeat,
                (state.TextureWrap.GetValueOrDefault() & 0x100) != 0
                    ? ModelTextureWrap.ClampToEdge
                    : ModelTextureWrap.Repeat,
                true,
                distinguishChecksumVariantsByName: textureNamePrefix != null);
            metadata = metadata with { BaseTextureDecoded = true };
            if (state is { TextureEnable: 1, MapMode: { } mapMode } && (mapMode & 3) == 0
                && !metadata.TextureFunctionUnapplied)
            {
                renderMaterial.TextureIndex = textureIndex;
                metadata = metadata with { BaseTextureBound = true };
            }
        }

        // Standalone writer callers need the same metadata as MeshModelParser.
        var metadataIndex = renderMaterial.NativeMetadata.FindIndex(static item => item is PspGeMaterialRenderMetadata);
        if (metadataIndex < 0)
        {
            renderMaterial.NativeMetadata.Add(metadata);
        }
        else
        {
            renderMaterial.NativeMetadata[metadataIndex] = metadata;
        }
    }

    /// <summary>
    ///     Resolves, bakes, and registers the material's document texture.
    ///     Returns the RAW pass-0 image's alpha classification (so the caller's
    ///     Blend/MASK decisions stay byte-identical to the pre-bake behaviour)
    ///     and whether a pass-0 ADD/SUBTRACT framebuffer bake was applied.
    /// </summary>
    private static (string TextureAlphaMode, bool BakeApplied) RegisterPass0Texture(
        ModelDocument document,
        RenderMaterial renderMaterial,
        XbxMaterial material,
        MeshChecksumTextureResolver? textureProvider,
        string? textureNamePrefix)
    {
        if (textureProvider == null || material.Passes.Length == 0)
        {
            return (OpaqueAlphaMode, false);
        }

        var pass = material.Passes[0];
        if (pass.TextureChecksum == 0)
        {
            return (OpaqueAlphaMode, false);
        }

        var pngBytes = textureProvider(pass.TextureChecksum);
        if (pngBytes == null)
        {
            return (OpaqueAlphaMode, false);
        }

        var textureAlphaMode = Ps2GeomDestinationAlphaSynthesis.ClassifyTextureAlphaMode(pngBytes);

        // Bake what glTF cannot express: composite pass-k overlays (in-shader
        // ADD/SUB/LERP layers — tattoos, detail maps) onto the pass-0 image,
        // then convert a pass-0 ADD/SUBTRACT framebuffer blend into the
        // portable alpha approximation.
        var finalPng = pngBytes;
        var composited = 0;
        if (material.Passes.Length > 1 && material.ThawXenV3 == null)
        {
            (finalPng, composited) = XbxPassCompositor.CompositeOverlays(material, finalPng, textureProvider);
        }

        var bakeApplied = material.ThawXenV3 == null
                          && XbxPassCompositor.IsFramebufferBakeMode(pass.BlendMode);
        if (bakeApplied)
        {
            finalPng = XbxPassCompositor.ApplyFramebufferBlendBake(finalPng, pass.BlendMode, pass.FixedAlpha);
            MarkBakedRecipe(renderMaterial, pass.BlendMode is 1 or 2 ? "additive" : "subtractive");
        }

        // Baked variants register under a synthetic checksum + name suffix so a
        // plain material sharing the same source texture keeps the pristine
        // copy (the PSX per-ABR-rate precedent).
        var checksum = composited > 0 || bakeApplied
            ? XbxPassCompositor.CreateSyntheticTextureChecksum(material)
            : pass.TextureChecksum;
        var name = (textureNamePrefix ?? string.Empty) +
                   ModelDocumentGeometryAdapter.ResolveQbName(pass.TextureChecksum,
                       $"tex_{pass.TextureChecksum:X8}") +
                   XbxPassCompositor.TextureNameSuffix(pass.BlendMode, composited);
        renderMaterial.TextureIndex ??= ModelDocumentGeometryAdapter.AddTexture(
            document,
            name,
            finalPng,
            checksum,
            pass.UAddressing == 3 ? ModelTextureWrap.ClampToEdge : ModelTextureWrap.Repeat,
            pass.VAddressing == 3 ? ModelTextureWrap.ClampToEdge : ModelTextureWrap.Repeat,
            true,
            distinguishChecksumVariantsByName: textureNamePrefix != null);

        return (textureAlphaMode, bakeApplied);
    }

    /// <summary>
    ///     Records the baked shader recipe on the material's
    ///     <see cref="XbxMaterialRenderMetadata" /> so the Blender importer's
    ///     xbx_material branch can pick the matching Eevee recipe.
    /// </summary>
    private static void MarkBakedRecipe(RenderMaterial renderMaterial, string recipe)
    {
        for (var i = 0; i < renderMaterial.NativeMetadata.Count; i++)
        {
            if (renderMaterial.NativeMetadata[i] is XbxMaterialRenderMetadata xbxMeta)
            {
                renderMaterial.NativeMetadata[i] = xbxMeta with { BakedRecipe = recipe };
            }
        }
    }

    private static void AddXbxTriangles(
        List<ModelVertex> vertices,
        List<int> indices,
        List<ModelBoneInfluences>? influences,
        XbxMesh mesh,
        float coordinateScale,
        bool reverseWinding)
    {
        foreach (var (i0, i1, i2) in EnumerateTriangleIndices(mesh))
        {
            // PSPSDK sceGuFrontFace(GU_CW) writes GE 9B=1. glTF front faces
            // are CCW, and PSP decoding's (x,z,-y) basis has determinant +1.
            // Reverse after strip alternation, carrying every vertex channel
            // and skin influence with its corner. Never alter disabled draws.
            var source0 = mesh.Vertices[i0];
            var source1 = mesh.Vertices[reverseWinding ? i2 : i1];
            var source2 = mesh.Vertices[reverseWinding ? i1 : i2];
            if (influences != null
                && ModelDocumentGeometryAdapter.IsDegenerate(
                    source0.Position,
                    source1.Position,
                    source2.Position))
            {
                continue;
            }

            var v0 = MakeXbxVertex(source0, coordinateScale);
            var v1 = MakeXbxVertex(source1, coordinateScale);
            var v2 = MakeXbxVertex(source2, coordinateScale);
            if (influences == null)
            {
                ModelDocumentGeometryAdapter.AddTriangle(vertices, indices, v0, v1, v2);
            }
            else
            {
                ModelDocumentGeometryAdapter.AddSkinnedTriangle(
                    vertices, indices, influences,
                    v0, MakeXbxSkinInfluence(source0),
                    v1, MakeXbxSkinInfluence(source1),
                    v2, MakeXbxSkinInfluence(source2));
            }
        }
    }

    private static IEnumerable<(int I0, int I1, int I2)> EnumerateTriangleIndices(XbxMesh mesh)
    {
        if (mesh.IsPreTriangulated)
        {
            for (var i = 0; i + 2 < mesh.FaceIndices.Length; i += 3)
            {
                var i0 = mesh.FaceIndices[i];
                var i1 = mesh.FaceIndices[i + 1];
                var i2 = mesh.FaceIndices[i + 2];
                if (i0 < mesh.Vertices.Length && i1 < mesh.Vertices.Length && i2 < mesh.Vertices.Length)
                {
                    yield return (i0, i1, i2);
                }
            }

            yield break;
        }

        for (var i = 2; i < mesh.FaceIndices.Length; i++)
        {
            var i0 = mesh.FaceIndices[i - 2];
            var i1 = mesh.FaceIndices[i - 1];
            var i2 = mesh.FaceIndices[i];
            if (i0 == i1 || i1 == i2 || i0 == i2 ||
                i0 >= mesh.Vertices.Length ||
                i1 >= mesh.Vertices.Length ||
                i2 >= mesh.Vertices.Length)
            {
                continue;
            }

            yield return i % 2 == 0 ? (i0, i1, i2) : (i1, i0, i2);
        }
    }

    internal static bool CanEmitExplicitSkin(
        ParsedXbxScene scene,
        Ps2Skeleton? skeleton,
        float coordinateScale)
    {
        if (skeleton == null || skeleton.Bones.Length == 0 ||
            BitConverter.SingleToInt32Bits(coordinateScale) != BitConverter.SingleToInt32Bits(1f))
        {
            return false;
        }

        // Later Xen/PS3 and PSP palettes are raw rig indices. Validate the
        // complete decoded source before publishing a single skin binding:
        // one positive out-of-range influence makes the whole document fall
        // back to the established rigid output.
        if ((scene.NativeSkinProfile is XbxNativeSkinProfile.LaterXen
                or XbxNativeSkinProfile.LaterPs3
                or XbxNativeSkinProfile.Psp)
            && scene.Sectors.Where(static sector => sector.IsSkinned)
                .SelectMany(static sector => sector.Meshes)
                .SelectMany(static mesh => mesh.Vertices)
                .Any(vertex => !HasValidInfluences(vertex, skeleton.Bones.Length)))
        {
            return false;
        }

        var hasSkinnedTriangle = false;
        foreach (var sector in scene.Sectors)
        {
            if (!sector.IsSkinned)
            {
                continue;
            }

            foreach (var mesh in sector.Meshes)
            {
                foreach (var (i0, i1, i2) in EnumerateTriangleIndices(mesh))
                {
                    var v0 = mesh.Vertices[i0];
                    var v1 = mesh.Vertices[i1];
                    var v2 = mesh.Vertices[i2];
                    // Match AddSkinnedTriangle exactly: discarded geometry has
                    // no emitted corners, so its packed influence records are
                    // outside the output preflight.
                    if (ModelDocumentGeometryAdapter.IsDegenerate(v0.Position, v1.Position, v2.Position))
                    {
                        continue;
                    }

                    if (!HasValidInfluences(v0, skeleton.Bones.Length) ||
                        !HasValidInfluences(v1, skeleton.Bones.Length) ||
                        !HasValidInfluences(v2, skeleton.Bones.Length))
                    {
                        return false;
                    }

                    hasSkinnedTriangle = true;
                }
            }
        }

        return hasSkinnedTriangle;
    }

    internal static bool HasValidInfluences(XbxVertex vertex, int jointCount)
    {
        // The sector flag says this record is skinned. An all-zero packed Xbox
        // record intentionally leaves HasSkinData false and binds rigidly to root.
        if (!vertex.HasSkinData)
        {
            return true;
        }

        Span<int> joints =
        [
            vertex.BoneIndex0, vertex.BoneIndex1, vertex.BoneIndex2, vertex.BoneIndex3,
            vertex.BoneIndex4, vertex.BoneIndex5, vertex.BoneIndex6, vertex.BoneIndex7
        ];
        Span<float> weights =
        [
            vertex.BoneWeight0, vertex.BoneWeight1, vertex.BoneWeight2, vertex.BoneWeight3,
            vertex.BoneWeight4, vertex.BoneWeight5, vertex.BoneWeight6, vertex.BoneWeight7
        ];
        var totalWeight = 0d;
        var positiveCount = 0;
        for (var i = 0; i < weights.Length; i++)
        {
            var weight = weights[i];
            if (!float.IsFinite(weight) || weight < 0f)
            {
                return false;
            }

            totalWeight += weight;
            if (weight > 0f)
            {
                positiveCount++;
                if (positiveCount > 4 || joints[i] < 0 || joints[i] >= jointCount)
                {
                    return false;
                }
            }
        }

        return double.IsFinite(totalWeight) && totalWeight > 0d;
    }

    private static ModelBoneInfluences MakeXbxSkinInfluence(XbxVertex vertex)
    {
        if (!vertex.HasSkinData)
        {
            return ModelBoneInfluences.Single(0);
        }

        Span<float> sourceWeights =
        [
            vertex.BoneWeight0, vertex.BoneWeight1, vertex.BoneWeight2, vertex.BoneWeight3,
            vertex.BoneWeight4, vertex.BoneWeight5, vertex.BoneWeight6, vertex.BoneWeight7
        ];
        Span<int> sourceJoints =
        [
            vertex.BoneIndex0, vertex.BoneIndex1, vertex.BoneIndex2, vertex.BoneIndex3,
            vertex.BoneIndex4, vertex.BoneIndex5, vertex.BoneIndex6, vertex.BoneIndex7
        ];
        Span<double> weights = stackalloc double[4];
        Span<int> joints = stackalloc int[4];
        weights.Clear();
        joints.Clear();
        var totalWeight = 0d;
        var compactIndex = 0;
        for (var i = 0; i < sourceWeights.Length; i++)
        {
            if (sourceWeights[i] <= 0f)
            {
                continue;
            }

            // One bone may occupy several source lanes. Both act with the same matrix;
            // Blender vertex groups and the portable skin each need their combined weight.
            var slot = joints[..compactIndex].IndexOf(sourceJoints[i]);
            if (slot < 0)
            {
                if (compactIndex == weights.Length)
                    throw new InvalidDataException("A skinned vertex has more than four distinct bone influences.");
                slot = compactIndex++;
                joints[slot] = sourceJoints[i];
            }
            weights[slot] += sourceWeights[i];
            totalWeight += sourceWeights[i];
        }

        return new ModelBoneInfluences(
            joints[0], joints[1], joints[2], joints[3],
            (float)(weights[0] / totalWeight), (float)(weights[1] / totalWeight),
            (float)(weights[2] / totalWeight), (float)(weights[3] / totalWeight));
    }

    private static ModelVertex MakeXbxVertex(XbxVertex vertex, float coordinateScale)
    {
        // Legacy Xbox/THAW vertex colours use 128 as neutral 1.0 and can reach
        // roughly 2.0 overbright under the D3D MODULATE2X-family convention.
        // P8/PG's later AARRGGBB stream uses ordinary 8-bit UNORM. Pass either range
        // through UNCLAMPED: clamping here crushed every legacy overbright
        // highlight and darkened THAW/THUG2 scenes wherever authored shading sat
        // below 128.
        // The glTF exporter's out-of-range gate routes such meshes to the
        // overbright vertex layout (portable COLOR_0 clamped + raw values in
        // the _PSX_COLOR_0 float attribute), and the .blend path preserves the
        // floats in Blender's FLOAT_COLOR layer, so every consumer stays
        // spec-valid while the true modulation survives.
        var color = vertex.HasColor ? vertex.Color : Vector4.One;

        return new ModelVertex(
            vertex.Position * coordinateScale,
            vertex.HasNormal ? ModelDocumentGeometryAdapter.NormalizeOrDefault(vertex.Normal) : Vector3.UnitY,
            color,
            vertex.TexCoord);
    }

    private sealed class EmptyHierarchyTransforms : IReadOnlyDictionary<int, Matrix4x4>
    {
        public static readonly EmptyHierarchyTransforms Instance = new();
        public int Count => 0;
        public IEnumerable<int> Keys => [];
        public IEnumerable<Matrix4x4> Values => [];
        public Matrix4x4 this[int key] => throw new KeyNotFoundException();

        public bool ContainsKey(int key)
        {
            return false;
        }

        public bool TryGetValue(int key, out Matrix4x4 value)
        {
            value = default;
            return false;
        }

        public IEnumerator<KeyValuePair<int, Matrix4x4>> GetEnumerator()
        {
            return Enumerable.Empty<KeyValuePair<int, Matrix4x4>>().GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }
}
