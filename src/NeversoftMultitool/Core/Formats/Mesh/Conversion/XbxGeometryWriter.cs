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
        Matrix4x4[]? inverseBindMatrices, CancellationToken token)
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
            inverseBindMatrices);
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
        Matrix4x4[]? inverseBindMatrices = null, Thps4PcOutfitDraws? shop = null)
    {
        var materialMap = new Dictionary<uint, int>();
        for (var i = 0;
             i < scene.Materials.Length && materialStartIndex + i < document.Materials.Count;
             i++)
        {
            var documentMaterialIndex = materialStartIndex + i;
            materialMap[scene.Materials[i].Checksum] = documentMaterialIndex;
            if (shop is null)
            {
                XbxSceneMaterials.Apply(document, document.Materials[documentMaterialIndex], scene.Materials[i],
                    textureProvider, textureNamePrefix, skinProfile: scene.NativeSkinProfile);
            }
            else
            {
                shop.ApplyMaterial(document, scene.Materials[i], documentMaterialIndex, prefix);
            }
        }

        var hierarchyTransforms = ResolveHierarchyTransforms(scene, coordinateScale);

        foreach (var sector in scene.Sectors)
        {
            var sectorName = SectorMeshName(sector, prefix);
            var rigidMesh = sector.RigidTransform.HasValue ? new ModelMesh { Name = sectorName } : null;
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
                    .Exists(static metadata => metadata is NextGenSkinAlphaMetadata);
                Vector2[]? diffuseUvs = null;
                var sourceSecondary = shop is not null && xbxMesh.ExtraTexCoords.Length > 0 ? xbxMesh.ExtraTexCoords[0] : null;
                var ps3Park = xbxMesh.P8Ps3UvDeclarations.HasValue || xbxMesh.ProvingGroundPs3UvDeclarations.HasValue;
                if (ps3Park)
                {
                    (diffuseUvs, sourceSecondary) = P8Ps3ParkUvs.Select(xbxMesh, scene.Materials[materialIndex - materialStartIndex]);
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
                var localMaterial = materialIndex - materialStartIndex;
                var xenDiffuse = scene.NativeSkinProfile == XbxNativeSkinProfile.LaterXen &&
                    (uint)localMaterial < (uint)scene.Materials.Length && scene.Materials[localMaterial].NextGenXen?.DiffuseTextureIndex is not null;
                var sourceBottomUp = ps3Park || xbxMesh.P8XenUvDeclarations.HasValue ||
                    scene.NativeSkinProfile is XbxNativeSkinProfile.LaterPs3 or XbxNativeSkinProfile.ProvingGroundPs3 || xenDiffuse;
                var secondaryUvs = sourceSecondary is null ? null : new List<Vector2>();
                AddXbxTriangles(vertices, indices, influences, xbxMesh, coordinateScale, reverseWinding,
                    sourceBottomUp, textureAlphaOnly, diffuseUvs, sourceSecondary, secondaryUvs);

                var skin = influences is { Count: > 0 }
                    ? new ModelSkinBinding
                    {
                        SkeletonIndex = skeletonIndex!.Value,
                        Influences = influences.ToArray(),
                        InverseBindMatrices = inverseBindMatrices
                    }
                    : null;
                var primitive = ModelDocumentGeometryAdapter.AddPrimitive(
                    mesh, "triangles", materialIndex, vertices, indices, skin, secondaryTexCoords: secondaryUvs?.ToArray());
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

    private static void AddXbxTriangles(
        List<ModelVertex> vertices,
        List<int> indices,
        List<ModelBoneInfluences>? influences,
        XbxMesh mesh,
        float coordinateScale,
        bool reverseWinding, bool sourceBottomUpUv, bool textureAlphaOnly, Vector2[]? diffuseUvs, Vector2[]? sourceSecondary, List<Vector2>? secondaryUvs)
    {
        foreach (var (i0, i1, i2) in EnumerateTriangleIndices(mesh))
        {
            // PSPSDK sceGuFrontFace(GU_CW) writes GE 9B=1. glTF front faces
            // are CCW, and PSP decoding's (x,z,-y) basis has determinant +1.
            // Reverse after strip alternation, carrying every vertex channel
            // and skin influence with its corner. Never alter disabled draws.
            var source0 = mesh.Vertices[i0];
            var second = reverseWinding ? i2 : i1;
            var third = reverseWinding ? i1 : i2;
            var source1 = mesh.Vertices[second];
            var source2 = mesh.Vertices[third];
            if (ModelDocumentGeometryAdapter.IsDegenerate(
                    source0.Position,
                    source1.Position,
                    source2.Position))
            {
                continue;
            }

            if (secondaryUvs is not null && sourceSecondary is not null)
            {
                secondaryUvs.Add(ToModelUv(sourceSecondary[i0], sourceBottomUpUv));
                secondaryUvs.Add(ToModelUv(sourceSecondary[second], sourceBottomUpUv));
                secondaryUvs.Add(ToModelUv(sourceSecondary[third], sourceBottomUpUv));
            }
            var v0 = MakeXbxVertex(source0, coordinateScale, ToModelUv(diffuseUvs?[i0] ?? source0.TexCoord, sourceBottomUpUv), textureAlphaOnly);
            var v1 = MakeXbxVertex(source1, coordinateScale, ToModelUv(diffuseUvs?[second] ?? source1.TexCoord, sourceBottomUpUv), textureAlphaOnly);
            var v2 = MakeXbxVertex(source2, coordinateScale, ToModelUv(diffuseUvs?[third] ?? source2.TexCoord, sourceBottomUpUv), textureAlphaOnly);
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

    // The prepared diffuse image is top-down. Project 8 stores these authored UVs bottom-up on both consoles.
    private static Vector2 ToModelUv(Vector2 uv, bool sourceBottomUp) => sourceBottomUp ? new Vector2(uv.X, 1f - uv.Y) : uv;

    private static ModelVertex MakeXbxVertex(XbxVertex vertex, float coordinateScale, Vector2 uv, bool textureAlphaOnly)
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
        if (textureAlphaOnly)
        {
            // Both verified skin shaders exclude vertex alpha from coverage.
            color.W = 1f;
        }

        return new ModelVertex(
            vertex.Position * coordinateScale,
            vertex.HasNormal ? ModelDocumentGeometryAdapter.NormalizeOrDefault(vertex.Normal) : Vector3.UnitY,
            color,
            uv);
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
