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
    /// <summary>Returns the exact source-derived mesh identity used for every draw in a sector.</summary>
    /// <param name="sector">The authored sector, including any explicit object name.</param>
    /// <param name="prefix">The composition's bank prefix.</param>
    /// <returns>The generated identity; callers must reject ambiguous source identities before joining.</returns>
    internal static string SectorMeshName(XbxSector sector, string prefix) =>
        prefix + (sector.Name ?? $"sector_{sector.Checksum:X8}");

    public static void PopulateXbxScene(
        ModelDocument document,
        ParsedXbxScene scene,
        MeshChecksumTextureResolver? textureProvider,
        float coordinateScale = 1f,
        Ps2Skeleton? explicitSkeleton = null,
        int materialStartIndex = 0,
        string? namePrefix = null,
        NativeRenderMetadata? primitiveMetadata = null,
        string? textureNamePrefix = null,
        NgcSceneTextureBank? ngcTextures = null,
        IReadOnlyDictionary<XbxSector, Matrix4x4?>? sectorOverrides = null)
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
            materialStartIndex, namePrefix ?? string.Empty, primitiveMetadata, textureNamePrefix,
            ngcTextures: ngcTextures, sectorOverrides: sectorOverrides);
    }

    /// <summary>Appends a PC shop part to its selected rig, preserving the part's own draw materials.</summary>
    internal static void AppendThps4PcSkaterPart(ModelDocument document, ParsedXbxScene scene,
        MeshChecksumTextureResolver textureProvider, string prefix, int skeletonIndex, Matrix4x4[]? inverseBindMatrices,
        CancellationToken token)
    {
        var rig = document.Skeletons[skeletonIndex];
        Thps4PcSkinAnimation.ValidateVertices(scene, rig.Bones.Count, token);
        var materialStart = MeshModelParser.AppendXbxMaterials(document, scene, prefix);
        var previousTriangles = document.TriangleCount;
        var outfit = new Thps4PcOutfitDraws(scene, textureProvider, token);
        AppendGeometry(document, scene, textureProvider, 1f, skeletonIndex, materialStart, prefix, null, prefix, inverseBindMatrices, outfit);
        if (document.TriangleCount == previousTriangles)
        {
            throw new InvalidDataException($"The THPS4 Windows skater part '{prefix}' contains no bound triangles.");
        }
    }

    /// <summary>Appends an explicitly validated skin part to an existing rig with its own materials and texture bank.</summary>
    /// <remarks>The caller owns publication; a rejected part can leave this unpublished document partially populated.</remarks>
    internal static void AppendExplicitSkinPart(ModelDocument document, ParsedXbxScene scene,
        MeshChecksumTextureResolver textureProvider, string prefix, int skeletonIndex, Ps2Skeleton sourceSkeleton,
        Matrix4x4[]? inverseBindMatrices, CancellationToken token, NgcSceneTextureBank? ngcTextures = null)
    {
        token.ThrowIfCancellationRequested();
        if ((uint)skeletonIndex >= (uint)document.Skeletons.Count ||
            !CanEmitExplicitSkin(scene, sourceSkeleton, 1f))
        {
            throw new InvalidDataException($"The skin part '{prefix}' does not bind to the selected skeleton.");
        }
        var rig = document.Skeletons[skeletonIndex];
        if (rig.Bones.Count < sourceSkeleton.Bones.Length ||
            rig.Bones.Take(sourceSkeleton.Bones.Length).Where((bone, index) => bone.NativeChecksum != sourceSkeleton.Bones[index].NameChecksum).Any() ||
            inverseBindMatrices is not null && inverseBindMatrices.Length != rig.Bones.Count)
        {
            throw new InvalidDataException($"The skin part '{prefix}' does not address the document's selected rig.");
        }

        var firstMesh = document.Meshes.Count;
        var previousTriangles = document.TriangleCount;
        var materialStart = MeshModelParser.AppendXbxMaterials(document, scene, prefix);
        AppendGeometry(document, scene, textureProvider, 1f, skeletonIndex, materialStart, prefix, null, prefix,
            inverseBindMatrices, ngcTextures: ngcTextures);
        token.ThrowIfCancellationRequested();
        if (document.TriangleCount == previousTriangles ||
            document.Meshes.Skip(firstMesh).SelectMany(mesh => mesh.Primitives).Any(primitive => primitive.Skin is null))
        {
            throw new InvalidDataException($"The skin part '{prefix}' did not bind every emitted triangle to the selected rig.");
        }
    }

    private static void AppendGeometry(ModelDocument document, ParsedXbxScene scene,
        MeshChecksumTextureResolver? textureProvider, float coordinateScale, int? skeletonIndex,
        int materialStartIndex, string prefix, NativeRenderMetadata? primitiveMetadata, string? textureNamePrefix,
        Matrix4x4[]? inverseBindMatrices = null, Thps4PcOutfitDraws? shop = null, NgcSceneTextureBank? ngcTextures = null,
        IReadOnlyDictionary<XbxSector, Matrix4x4?>? sectorOverrides = null)
    {
        var materialMap = new Dictionary<uint, int>();
        var layers = shop is null ? new XbxPassLayers(scene, textureProvider, textureNamePrefix) : null;
        for (var i = 0;
             i < scene.Materials.Length && materialStartIndex + i < document.Materials.Count;
             i++)
        {
            var documentMaterialIndex = materialStartIndex + i;
            materialMap[scene.Materials[i].Checksum] = documentMaterialIndex;
            if (shop is null)
            {
                var material = document.Materials[documentMaterialIndex];
                if (ngcTextures?.TryApplyMaterial(document, material, scene, i, textureNamePrefix) != true)
                {
                    XbxSceneMaterials.Apply(document, material, scene.Materials[i], textureProvider, textureNamePrefix,
                        skinProfile: scene.NativeSkinProfile, layers: layers);
                }
            }
            else
            {
                shop.ApplyMaterial(document, scene.Materials[i], documentMaterialIndex, prefix);
            }
        }

        var hierarchyTransforms = ResolveHierarchyTransforms(scene, coordinateScale);

        foreach (var sector in document.Counted(scene.Sectors))
        {
            var rigidPlacement = sector.RigidTransform;
            // An explicit null removes an inactive source sector from this document.
            if (sectorOverrides?.TryGetValue(sector, out var selected) == true)
            {
                if (!selected.HasValue)
                {
                    continue;
                }
                rigidPlacement = selected;
            }
            var sectorName = SectorMeshName(sector, prefix);
            var rigidMesh = rigidPlacement.HasValue ? new ModelMesh { Name = sectorName } : null;
            Matrix4x4? hierarchyPlacement = hierarchyTransforms.TryGetValue(sector.BoneIndex, out var resolved)
                ? resolved : null;
            foreach (var (xbxMesh, overrideIndex) in Thps4PcOutfitDraws.Enumerate(sector.Meshes, shop))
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

                materialIndex = overrideIndex ?? materialIndex;
                var mesh = rigidMesh ?? new ModelMesh { Name = sectorName };
                var vertices = new List<ModelVertex>();
                var indices = new List<int>();
                var influences = skeletonIndex.HasValue && sector.IsSkinned
                    ? new List<ModelBoneInfluences>()
                    : null;
                var reverseWinding = document.Materials[materialIndex].NativeMetadata
                    .OfType<PspGeMaterialRenderMetadata>()
                    .Any(static metadata => metadata.State is { CullEnable: 1, CullMode: 1 });
                var textureAlphaOnly = document.Materials[materialIndex].NativeMetadata
                    .Exists(static metadata => metadata is NextGenSkinAlphaMetadata) || layers?.IgnoresCorners(xbxMesh.MaterialChecksum) == true;
                var wiiCoverage = document.Materials[materialIndex].NativeMetadata.OfType<NgcWiiCoverageRenderMetadata>()
                    .FirstOrDefault();
                var wiiRasterAlpha = wiiCoverage?.Source.MultiplyVertexAlpha;
                var wiiFourLayer = document.Materials[materialIndex].NativeMetadata
                    .Exists(static metadata => metadata is NgcWiiFourLayerRenderMetadata);
                var wiiBasis = document.Materials[materialIndex].NativeMetadata.OfType<NgcWiiIndirectInputsMetadata>().Any();
                if (wiiBasis && (influences is not null || wiiFourLayer || !WiiGxBasisGeometry.HasCompleteBasis(xbxMesh)))
                {
                    throw new InvalidDataException("A qualified indirect Wii draw lacks its rigid GX normal basis.");
                }
                if (wiiFourLayer && !WiiFourLayerUvs.HasCompleteCoordinates(xbxMesh))
                {
                    throw new InvalidDataException("A qualified four-layer Wii draw has incomplete texture coordinates.");
                }
                if (wiiFourLayer || wiiBasis || document.Materials[materialIndex].NativeMetadata.Exists(static metadata => metadata is NgcWiiOverlayRenderMetadata))
                {
                    wiiRasterAlpha = true;
                }
                Vector2[]? diffuseUvs = null;
                P8Ps3TerrainLighting? terrainLighting = null;
                P8Ps3Wibbler? wibbler = null;
                var sourceSecondary = shop is not null && xbxMesh.ExtraTexCoords.Length > 0 ? xbxMesh.ExtraTexCoords[0] : null;
                var ps3Park = xbxMesh.P8Ps3UvDeclarations.HasValue || xbxMesh.ProvingGroundPs3UvDeclarations.HasValue;
                if (wiiFourLayer)
                {
                    sourceSecondary = xbxMesh.ExtraTexCoords[0];
                }
                else if (ps3Park)
                {
                    var material = scene.Materials[materialIndex - materialStartIndex];
                    (diffuseUvs, sourceSecondary) = P8Ps3ParkUvs.Select(xbxMesh, material);
                    terrainLighting = P8Ps3TerrainLighting.Select(xbxMesh, material);
                    wibbler = P8Ps3Wibbler.Select(xbxMesh, material);
                }
                else if (document.NativeSource is XbxSceneNativeSource { IsProvingGroundXenPark: true } or
                         XbxSceneNativeSource { IsProvingGroundXenProp: true })
                {
                    (diffuseUvs, sourceSecondary) = ProvingGroundXenParkUvs.Select(xbxMesh,
                        scene.Materials[materialIndex - materialStartIndex]);
                }
                else if (xbxMesh.P8XenUvDeclarations.HasValue)
                {
                    sourceSecondary = Array.Find(xbxMesh.ExtraTexCoords, lane => lane.Length == xbxMesh.Vertices.Length &&
                        Array.TrueForAll(lane, static uv => float.IsFinite(uv.X) && float.IsFinite(uv.Y)));
                }
                else if (scene.NgcPositionPools is not null && xbxMesh.ExtraTexCoords is [var tex1, ..] &&
                    tex1.Length == xbxMesh.Vertices.Length &&
                    Array.TrueForAll(tex1, static uv => float.IsFinite(uv.X) && float.IsFinite(uv.Y)))
                {
                    sourceSecondary = tex1;
                }
                var localMaterial = materialIndex - materialStartIndex;
                var xenDiffuse = scene.NativeSkinProfile == XbxNativeSkinProfile.LaterXen &&
                    (uint)localMaterial < (uint)scene.Materials.Length && scene.Materials[localMaterial].NextGenXen?.DiffuseTextureIndex is not null;
                var sourceBottomUp = ps3Park || xbxMesh.P8XenUvDeclarations.HasValue ||
                    scene.NativeSkinProfile is XbxNativeSkinProfile.LaterPs3 or XbxNativeSkinProfile.ProvingGroundPs3 || xenDiffuse;
                var secondaryUvs = sourceSecondary is null ? null : new List<Vector2>();
                List<int>? attributeCorners = xbxMesh.ProvingGroundPs3SkinAttributes is null && terrainLighting is null &&
                    wibbler is null && !wiiFourLayer && !wiiBasis
                    ? null : [];
                XbxTriangleWriter.Append(vertices, indices, influences, xbxMesh, coordinateScale, reverseWinding,
                    sourceBottomUp, textureAlphaOnly, diffuseUvs, sourceSecondary, secondaryUvs, attributeCorners,
                    wiiRasterAlpha, layers?.Tint(xbxMesh.MaterialChecksum));

                Func<List<ModelBoneInfluences>, ModelSkinBinding>? bind = influences is null ? null : corners => new ModelSkinBinding
                {
                    SkeletonIndex = skeletonIndex!.Value,
                    Influences = corners.ToArray(),
                    InverseBindMatrices = inverseBindMatrices
                };
                var skin = influences is { Count: > 0 } ? bind!(influences) : null;
                var primitive = ModelDocumentGeometryAdapter.AddPrimitive(
                    mesh, "triangles", materialIndex, vertices, indices, skin, secondaryTexCoords: secondaryUvs?.ToArray());
                if (primitive is not null && xbxMesh.ProvingGroundXenTerrainDraw is { } terrainDraw)
                {
                    primitive.ProvingGroundXenTerrainDraw = terrainDraw;
                }
                if (primitive is not null && wiiFourLayer)
                {
                    primitive.WiiFourLayerUvs = WiiFourLayerUvs.FromCorners(xbxMesh, attributeCorners!);
                }
                if (primitive is not null && wiiBasis)
                {
                    primitive.WiiGxBasis = WiiGxBasisGeometry.FromCorners(xbxMesh, attributeCorners!);
                }
                if (primitive is not null && xbxMesh.ProvingGroundPs3SkinAttributes is { } attributes)
                {
                    primitive.NativeVertexAttributes = ProvingGroundPs3SkinAttributeStreams.Copy(attributes, attributeCorners!);
                }
                if (primitive is not null && terrainLighting is not null)
                {
                    primitive.P8Ps3TerrainLighting = terrainLighting.CopyForModel(attributeCorners!);
                }
                if (primitive is not null && wibbler is not null)
                {
                    primitive.P8Ps3Wibbler = wibbler.CopyForModel(attributeCorners!);
                }
                if (primitive is not null && xbxMesh.ProvingGroundBillboardPivot is { } pivot
                    && xbxMesh.MaterialChecksum == ProvingGroundBellBillboardDraw.Material
                    && document.NativeSource is XbxSceneNativeSource { IsProvingGroundPs3Park: true } or
                        XbxSceneNativeSource { IsProvingGroundXenBell: true })
                {
                    primitive.NativeMetadata.Add(new ProvingGroundBellBillboardMetadata(pivot * coordinateScale));
                }
                if (primitive != null && primitiveMetadata != null)
                {
                    primitive.NativeMetadata.Add(primitiveMetadata);
                }

                layers?.Append(document, mesh, xbxMesh, coordinateScale, bind, primitiveMetadata);
                if (rigidMesh is null)
                    ModelDocumentGeometryAdapter.AddMeshNode(document, mesh.Name, mesh, hierarchyPlacement);
            }

            if (rigidMesh is { Primitives.Count: > 0 } && rigidPlacement is { } placement)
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

    internal static IEnumerable<(int I0, int I1, int I2)> EnumerateTriangleIndices(XbxMesh mesh)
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
                or XbxNativeSkinProfile.ProvingGroundPs3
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
