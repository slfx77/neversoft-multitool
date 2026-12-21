using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     RenderWare DFF clumps: frame-hierarchy skeletons, HAnim skinning, and
///     RW material/texture emission (shared with the BSP writer).
/// </summary>
internal static class RwGeometryWriter
{
    // Row-vector convention: vertex' = vertex * R rotates Z-up RW data to Y-up glTF.
    private static readonly Matrix4x4 RwDffZupToYupRotation = new(
        1, 0, 0, 0,
        0, 0, -1, 0,
        0, 1, 0, 0,
        0, 0, 0, 1);

    public static void PopulateRwDff(
        ModelDocument document,
        RwDffClump clump,
        MeshNamedTextureResolver? textureProvider,
        IReadOnlyList<RwGeometryTextures>? geometryTextures = null,
        float modelScale = 1)
    {
        var materialMap = AddDffMaterials(document, clump, textureProvider, geometryTextures);
        var skinnedAtomic = clump.Atomics.FirstOrDefault(a => a.SkinData != null);
        if (skinnedAtomic?.SkinData != null)
        {
            PopulateRwDffSkinned(document, clump, clump.BaseHierarchySkin ?? skinnedAtomic.SkinData, materialMap, modelScale);
        }
        else
        {
            AppendRigidGeometry(document, clump, materialMap, RwDffZupToYupRotation);
        }
        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
    }

    internal static void AppendParkProp(ModelDocument document, Thps3Ps2ParkProp prop,
        MeshNamedTextureResolver? textureProvider)
    {
        // DFF materials sample original dictionary pixels. The BSP can apply its own colour key to the same texture.
        var materials = AddDffMaterials(document, prop.Clump, textureProvider, textureNamePrefix: "prop__");
        AppendRigidGeometry(document, prop.Clump, materials, prop.Placement, prop.Name);
    }

    /// <summary>Adds a clump that does not bend in its own frame, for a caller that places it. All that it adds begins with the prefix.</summary>
    /// <param name="document">The document.</param>
    /// <param name="clump">The clump.</param>
    /// <param name="textureProvider">The clump's textures.</param>
    /// <param name="prefix">How the names begin.</param>
    internal static void AppendRigidModel(ModelDocument document, RwDffClump clump, MeshNamedTextureResolver? textureProvider,
        string prefix)
    {
        var materials = AddDffMaterials(document, clump, textureProvider, textureNamePrefix: prefix);
        AppendRigidGeometry(document, clump, materials, Matrix4x4.Identity, namePrefix: prefix);
    }

    private static Dictionary<(int Geometry, int Material), int> AddDffMaterials(ModelDocument document,
        RwDffClump clump, MeshNamedTextureResolver? textureProvider,
        IReadOnlyList<RwGeometryTextures>? geometryTextures = null, string? textureNamePrefix = null)
    {
        var materialMap = new Dictionary<(int Geometry, int Material), int>();
        for (var geometryIndex = 0; geometryIndex < clump.Geometries.Length; geometryIndex++)
        {
            var geometry = clump.Geometries[geometryIndex];
            var owner = geometryTextures?[geometryIndex];
            for (var materialIndex = 0; materialIndex < geometry.Materials.Length; materialIndex++)
            {
                materialMap[(geometryIndex, materialIndex)] =
                    AddRwMaterial(document, geometry.Materials[materialIndex], owner?.Resolve ?? textureProvider,
                        false, owner?.NamePrefix ?? textureNamePrefix, owner?.ColorOverride(geometry.Materials[materialIndex]));
            }
        }
        return materialMap;
    }

    private static void AppendRigidGeometry(ModelDocument document, RwDffClump clump,
        Dictionary<(int Geometry, int Material), int> materialMap, Matrix4x4 placement, string? propName = null,
        string? namePrefix = null)
    {
        var frameWorld = BuildRwFrameWorldTransforms(clump.Frames);
        foreach (var atomic in clump.Atomics)
        {
            if (atomic.GeometryIndex < 0 || atomic.GeometryIndex >= clump.Geometries.Length)
            {
                continue;
            }

            var geometry = clump.Geometries[atomic.GeometryIndex];
            if (geometry.Vertices.Length == 0 || geometry.Triangles.Length == 0)
            {
                continue;
            }

            var mesh = new ModelMesh { Name = propName ?? $"{namePrefix}geom_{atomic.GeometryIndex}" };
            foreach (var group in geometry.Triangles.GroupBy(static tri => tri.MaterialIndex))
            {
                var materialIndex = materialMap.TryGetValue((atomic.GeometryIndex, group.Key), out var mapped)
                    ? mapped
                    : ModelDocumentGeometryAdapter.AddMaterial(document, new RenderMaterial { Name = "__default__" });
                var vertices = new List<ModelVertex>();
                var indices = new List<int>();
                foreach (var tri in group)
                {
                    ModelDocumentGeometryAdapter.AddTriangle(
                        vertices,
                        indices,
                        MakeRwVertex(geometry, tri.V0),
                        MakeRwVertex(geometry, tri.V1),
                        MakeRwVertex(geometry, tri.V2));
                }

                ModelDocumentGeometryAdapter.AddPrimitive(mesh, $"mat_{group.Key:D3}", materialIndex, vertices,
                    indices);
            }

            var authoredWorld = atomic.FrameIndex >= 0 && atomic.FrameIndex < frameWorld.Length
                ? frameWorld[atomic.FrameIndex]
                : Matrix4x4.Identity;
            ModelDocumentGeometryAdapter.AddMeshNode(document, propName ?? $"{namePrefix}atomic_{atomic.GeometryIndex}", mesh,
                authoredWorld * placement);
        }
    }

    private static Matrix4x4[] BuildRwFrameWorldTransforms(RwFrame[] frames)
    {
        var world = new Matrix4x4[frames.Length];
        for (var i = 0; i < frames.Length; i++)
        {
            var local = frames[i].LocalTransform;
            world[i] = frames[i].ParentIndex >= 0 && frames[i].ParentIndex < i
                ? local * world[frames[i].ParentIndex]
                : local;
        }

        return world;
    }

    internal static Vector4 ToColor(RwVertexColor color)
    {
        return new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, color.A / 255f);
    }

    /// <summary>
    ///     True when a WORLD material adds to or subtracts from the picture behind it
    ///     (GS ALPHA 0x48, 0x68, 0x42 or 0x62).
    /// </summary>
    internal static bool AddsOrSubtracts(RwMaterial material) => material.IsAdditive || material.IsSubtractive;

    /// <summary>
    ///     Restates one factor of an additive or subtractive source as an alpha-blend layer.
    ///     The GS adds or subtracts Cs*As, where Cs is texture x vertex colour x material colour:
    ///     a dark factor weakens the effect but never darkens what is behind it. Alpha blending
    ///     mixes with (1 - alpha) instead, so a dark factor kept in the colour paints a dark film
    ///     (THPS3 Airport's waves came out black). The factor's strength therefore goes into
    ///     alpha and only its hue stays in the colour.
    /// </summary>
    internal static Vector4 AsBlendCoverage(Vector4 color, float strength = 1f)
    {
        var peak = MathF.Max(color.X, MathF.Max(color.Y, color.Z));
        if (!(peak > 0f))
        {
            return new Vector4(1f, 1f, 1f, 0f);
        }

        return new Vector4(color.X / peak, color.Y / peak, color.Z / peak,
            Math.Clamp(color.W * peak * strength, 0f, 1f));
    }

    /// <summary>
    ///     0x68 and 0x62 take FIX/128 as the factor in place of the source alpha
    ///     (THPS3 authors FIX values from 8 to 255 per material); 0x48 and 0x42 use As.
    /// </summary>
    internal static float BlendStrength(RwMaterial material) => material.GsAlpha is 0x68 or 0x62
        ? material.GsAlphaFix / 128f
        : 1f;

    internal static bool IsRwDevTexture(string name)
    {
        return string.Equals(name, "wire", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "transparent", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("_CR_Collision_", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("_CR_TriggerPlane_", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("_CR_VertPoly", StringComparison.OrdinalIgnoreCase);
    }

    internal static int AddRwMaterial(
        ModelDocument document,
        RwMaterial material,
        MeshNamedTextureResolver? textureProvider,
        bool forBsp,
        string? textureNamePrefix = null, Vector4? colorOverride = null)
    {
        var renderMaterial = new RenderMaterial
        {
            Name = material.TextureName ?? $"mat_{material.R}_{material.G}_{material.B}_{material.A}"
        };
        renderMaterial.NativeMetadata.Add(new RwGsAlphaRenderMetadata(
            material.GsAlpha,
            material.GsAlphaFix,
            material.IsAdditive,
            material.IsSubtractive,
            material.IsBlend,
            material.TextureName) { HasSkaterColorOverride = colorOverride.HasValue });
        ApplyRwMaterial(document, renderMaterial, material, textureProvider, forBsp, textureNamePrefix, colorOverride);
        return ModelDocumentGeometryAdapter.AddMaterial(document, renderMaterial);
    }

    internal static void ApplyRwMaterial(
        ModelDocument document,
        RenderMaterial renderMaterial,
        RwMaterial material,
        MeshNamedTextureResolver? textureProvider,
        bool forBsp,
        string? textureNamePrefix = null, Vector4? colorOverride = null)
    {
        renderMaterial.BaseColor = colorOverride ?? new Vector4(
            material.R / 255f,
            material.G / 255f,
            material.B / 255f,
            material.A / 255f);

        var textureHasAlpha = false;
        var textureAlphaMode = "OPAQUE";
        if (textureProvider != null && !string.IsNullOrEmpty(material.TextureName))
        {
            var pngBytes = textureProvider(material.TextureName);
            if (pngBytes != null)
            {
                if (forBsp && material.IsAdditive)
                {
                    pngBytes = MeshTextureHelper.ConvertAdditiveBlendTexture(pngBytes);
                    textureHasAlpha = true;
                }
                else if (forBsp && material.IsSubtractive)
                {
                    pngBytes = MeshTextureHelper.ConvertBlendTexture(pngBytes, 0, 0, 0);
                    textureHasAlpha = true;
                }
                else if (forBsp)
                {
                    (pngBytes, textureHasAlpha) = MeshTextureHelper.ApplyColorKey(pngBytes);
                }
                else
                {
                    // DFF path: TXD textures carry real alpha (e.g. THPS3 Bird_B wings).
                    // Classify it so cutouts get MASK (BLEND disables depth-write in the viewer).
                    textureAlphaMode = Ps2GeomDestinationAlphaSynthesis.ClassifyTextureAlphaMode(pngBytes);
                }

                renderMaterial.TextureIndex ??=
                    ModelDocumentGeometryAdapter.AddTexture(
                        document,
                        (textureNamePrefix ?? string.Empty) + material.TextureName,
                        pngBytes);
            }
        }

        if (forBsp && (material.IsAdditive || material.IsSubtractive))
        {
            renderMaterial.BaseColor = AsBlendCoverage(renderMaterial.BaseColor, BlendStrength(material));
        }

        // DFF retains the GS fields as metadata, but its complete blend/depth state
        // is not represented here. Preserve texture-alpha classification until it is.
        if (renderMaterial.BaseColor.W < 1f || forBsp && material.IsBlend)
        {
            renderMaterial.AlphaMode = ModelAlphaMode.Blend;
        }
        else if (textureHasAlpha || textureAlphaMode == "MASK")
        {
            renderMaterial.AlphaMode = ModelAlphaMode.Mask;
        }
        else if (textureAlphaMode == "BLEND")
        {
            renderMaterial.AlphaMode = ModelAlphaMode.Blend;
        }
    }

    private static void PopulateRwDffSkinned(
        ModelDocument document,
        RwDffClump clump,
        RwSkinData skinRef,
        Dictionary<(int Geometry, int Material), int> materialMap,
        float modelScale)
    {
        var skeletonIndex = document.Skeletons.Count;
        document.Skeletons.Add(BuildRwDffSkeleton(skinRef, modelScale));

        var mesh = new ModelMesh { Name = "skinned_mesh" };
        foreach (var atomic in clump.Atomics)
        {
            if (atomic.GeometryIndex < 0 || atomic.GeometryIndex >= clump.Geometries.Length)
            {
                continue;
            }

            var geometry = clump.Geometries[atomic.GeometryIndex];
            if (geometry.Vertices.Length == 0 || geometry.Triangles.Length == 0)
            {
                continue;
            }

            var skin = atomic.SkinData ?? skinRef;
            var partBind = clump.BaseHierarchySkin != null &&
                !skin.Bones.Select(static bone => bone.InverseBindMatrix).SequenceEqual(
                    skinRef.Bones.Select(static bone => bone.InverseBindMatrix))
                ? skin.Bones.Select(static bone => bone.InverseBindMatrix).ToArray() : null;
            foreach (var group in geometry.Triangles.GroupBy(static tri => tri.MaterialIndex))
            {
                AddRwDffSkinnedPrimitive(document, mesh, geometry, skin, atomic.GeometryIndex,
                    group.Key, group, materialMap, skeletonIndex, partBind);
            }
        }

        ModelDocumentGeometryAdapter.AddMeshNode(document, "skinned_mesh", mesh);
    }

    private static void AddRwDffSkinnedPrimitive(
        ModelDocument document,
        ModelMesh mesh,
        RwGeometry geometry,
        RwSkinData skin,
        int geometryIndex,
        int materialKey,
        IEnumerable<RwTriangle> triangles,
        Dictionary<(int Geometry, int Material), int> materialMap,
        int skeletonIndex,
        Matrix4x4[]? partBind)
    {
        var materialIndex = materialMap.TryGetValue((geometryIndex, materialKey), out var mapped)
            ? mapped
            : ModelDocumentGeometryAdapter.AddMaterial(document, new RenderMaterial { Name = "__default__" });

        var vertices = new List<ModelVertex>();
        var indices = new List<int>();
        var influences = new List<ModelBoneInfluences>();
        foreach (var tri in triangles)
        {
            ModelDocumentGeometryAdapter.AddSkinnedTriangle(
                vertices, indices, influences,
                MakeRwVertex(geometry, tri.V0), MakeRwSkinInfluence(skin, tri.V0),
                MakeRwVertex(geometry, tri.V1), MakeRwSkinInfluence(skin, tri.V1),
                MakeRwVertex(geometry, tri.V2), MakeRwSkinInfluence(skin, tri.V2));
        }

        if (indices.Count == 0)
        {
            return;
        }

        ModelDocumentGeometryAdapter.AddPrimitive(mesh, $"mat_{materialKey:D3}", materialIndex, vertices, indices,
            new ModelSkinBinding
            {
                SkeletonIndex = skeletonIndex,
                InverseBindMatrices = partBind,
                Influences = influences.ToArray()
            });
    }

    private static ModelSkeleton BuildRwDffSkeleton(RwSkinData skin, float modelScale)
    {
        var parentIndex = ReconstructRwDffParentChain(skin);

        var globalBind = new Matrix4x4[skin.NumBones];
        for (var i = 0; i < skin.NumBones; i++)
        {
            if (!Matrix4x4.Invert(skin.Bones[i].InverseBindMatrix, out var bind))
            {
                bind = Matrix4x4.Identity;
            }

            globalBind[i] = bind;
        }

        // Keep the export-only Z-up -> Y-up conversion above the animated bone
        // tree. THPS3 animation channels replace a bone's authored local TRS,
        // baking this rotation into bone 0 would therefore either lose the
        // conversion or force the animation itself to absorb a non-runtime
        // transform. A synthetic skeleton root preserves the same bind-world
        // matrices while leaving the THPS3 local channels source-faithful.
        var skeleton = new ModelSkeleton
        {
            Name = "skeleton",
            RootTransform = RwDffZupToYupRotation * Matrix4x4.CreateScale(modelScale)
        };
        for (var i = 0; i < skin.NumBones; i++)
        {
            var parent = parentIndex[i];
            Matrix4x4 local;
            if (parent >= 0 && parent < i)
            {
                local = Matrix4x4.Invert(globalBind[parent], out var invParent)
                    ? globalBind[i] * invParent
                    : globalBind[i];
            }
            else
            {
                local = globalBind[i];
            }

            skeleton.Bones.Add(new ModelBone
            {
                Name = $"bone_{i}",
                ParentIndex = parent,
                LocalTransform = SanitizeAffine(local),
                InverseBindMatrix = skin.Bones[i].InverseBindMatrix,
                NativeChecksum = (uint)skin.Bones[i].Id
            });
        }

        return skeleton;
    }

    private static int[] ReconstructRwDffParentChain(RwSkinData skin)
    {
        // HAnim DFS encoding (matches legacy RwDffGltfWriter.BuildBoneHierarchy):
        //   bit 1 (PUSH) = save parent before descending,
        //   bit 0 (POP)  = restore parent after this bone.
        var parentIndex = new int[skin.NumBones];
        var parentStack = new Stack<int>();
        var currentParent = -1;
        for (var i = 0; i < skin.NumBones; i++)
        {
            parentIndex[i] = currentParent;
            var flags = skin.Bones[i].Flags & 0x03;
            if ((flags & 0x02) != 0)
            {
                parentStack.Push(currentParent);
            }

            currentParent = i;
            if ((flags & 0x01) != 0)
            {
                currentParent = parentStack.Count > 0 ? parentStack.Pop() : -1;
            }
        }

        return parentIndex;
    }

    private static ModelBoneInfluences MakeRwSkinInfluence(RwSkinData skin, int vertexIndex)
    {
        var baseIdx = vertexIndex * 4;
        if (baseIdx + 3 >= skin.BoneIndices.Length)
        {
            return ModelBoneInfluences.Single(0);
        }

        return new ModelBoneInfluences(
            skin.BoneIndices[baseIdx],
            skin.BoneIndices[baseIdx + 1],
            skin.BoneIndices[baseIdx + 2],
            skin.BoneIndices[baseIdx + 3],
            skin.BoneWeights[baseIdx],
            skin.BoneWeights[baseIdx + 1],
            skin.BoneWeights[baseIdx + 2],
            skin.BoneWeights[baseIdx + 3]);
    }

    private static Matrix4x4 SanitizeAffine(Matrix4x4 m)
    {
        m.M14 = 0;
        m.M24 = 0;
        m.M34 = 0;
        m.M44 = 1;
        return m;
    }

    private static ModelVertex MakeRwVertex(RwGeometry geometry, int index)
    {
        var position = index < geometry.Vertices.Length ? geometry.Vertices[index] : Vector3.Zero;
        var normal = geometry.Normals != null && index < geometry.Normals.Length
            ? ModelDocumentGeometryAdapter.NormalizeOrDefault(geometry.Normals[index])
            : Vector3.UnitY;
        var color = geometry.Colors != null && index < geometry.Colors.Length
            ? ToColor(geometry.Colors[index])
            : Vector4.One;
        var uv = geometry.UVs != null && index < geometry.UVs.Length ? geometry.UVs[index] : Vector2.Zero;
        return new ModelVertex(position, normal, color, uv);
    }
}
