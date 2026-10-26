using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ddm;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Xbox DDM meshes and PSX-layout-placed DDM levels: source-ordered split strips
///     and original DDX texture materials.
/// </summary>
internal static class DdmGeometryWriter
{
    public static void PopulateDdm(
        ModelDocument document,
        DdmFile ddm,
        IReadOnlyDictionary<string, byte[]>? ddxTextures,
        List<string>? textureDirs = null,
        IReadOnlyDictionary<uint, uint?>? psxTextureFlags = null,
        IReadOnlyDictionary<uint, DdmTextureSourceState?>? textureStates = null)
    {
        textureDirs ??= [];
        var materialBase = 0;
        foreach (var obj in ddm.Objects)
        {
            var mesh = new ModelMesh { Name = obj.Name };
            for (var splitIndex = 0; splitIndex < obj.Splits.Count; splitIndex++)
            {
                var split = obj.Splits[splitIndex];
                if (split.IndexCount < 3 || split.MaterialIndex >= obj.Materials.Count)
                {
                    continue;
                }

                var material = obj.Materials[split.MaterialIndex];
                var materialIndex = materialBase + split.MaterialIndex;
                if (materialIndex >= 0 && materialIndex < document.Materials.Count)
                {
                    ApplyDdmMaterial(document, document.Materials[materialIndex], material, obj, ddxTextures, textureDirs, psxTextureFlags, textureStates);
                }

                var vertices = new List<ModelVertex>();
                var indices = new List<int>();
                var end = Math.Min(obj.Indices.Length, split.IndexOffset + split.IndexCount);
                for (var i = split.IndexOffset; i + 2 < end; i++)
                {
                    var ai = obj.Indices[i];
                    var bi = obj.Indices[i + 1];
                    var ci = obj.Indices[i + 2];
                    if (ai == bi || ai == ci || bi == ci ||
                        ai >= obj.Vertices.Count ||
                        bi >= obj.Vertices.Count ||
                        ci >= obj.Vertices.Count)
                    {
                        continue;
                    }

                    var va = MakeDdmVertex(obj.Vertices[ai]);
                    var vb = MakeDdmVertex(obj.Vertices[bi]);
                    var vc = MakeDdmVertex(obj.Vertices[ci]);
                    if ((i - split.IndexOffset) % 2 == 0)
                    {
                        ModelDocumentGeometryAdapter.AddTriangle(vertices, indices, va, vb, vc);
                    }
                    else
                    {
                        ModelDocumentGeometryAdapter.AddTriangle(vertices, indices, vb, va, vc);
                    }
                }

                ModelDocumentGeometryAdapter.AddPrimitive(mesh, $"split_{splitIndex:D3}", materialIndex, vertices,
                    indices);
            }

            ModelDocumentGeometryAdapter.AddMeshNode(document, obj.Name, mesh);
            materialBase += obj.Materials.Count;
        }

        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
    }

    public static void PopulateDdmPlacedLevel(
        ModelDocument document,
        DdmFile levelDdm,
        PsxLayoutFile? levelPsx,
        DdmFile? objectsDdm,
        PsxLayoutFile? objectsPsx,
        IReadOnlyDictionary<string, byte[]>? ddxTextures,
        List<string>? textureDirs = null,
        DdmSkyClassifier.Result? objectSky = null,
        IReadOnlyDictionary<uint, uint?>? levelTextureFlags = null,
        IReadOnlyDictionary<uint, uint?>? objectTextureFlags = null,
        IReadOnlyDictionary<uint, DdmTextureSourceState?>? levelTextureStates = null,
        IReadOnlyDictionary<uint, DdmTextureSourceState?>? objectTextureStates = null,
        IReadOnlyDictionary<string, byte[]>? objectDdxTextures = null)
    {
        textureDirs ??= [];
        PopulateDdmWithLayout(document, levelDdm, levelPsx, ddxTextures, textureDirs, "level", textureFlags: levelTextureFlags, textureStates: levelTextureStates);
        if (objectsDdm != null)
        {
            PopulateDdmWithLayout(
                document, objectsDdm, objectsPsx, objectDdxTextures ?? ddxTextures, textureDirs, "objects", objectSky, objectTextureFlags, objectTextureStates);
        }

        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
    }

    private static void ApplyDdmMaterial(
        ModelDocument document,
        RenderMaterial renderMaterial,
        DdmMaterial material,
        DdmObject sourceObject,
        IReadOnlyDictionary<string, byte[]>? ddxTextures,
        List<string> textureDirs,
        IReadOnlyDictionary<uint, uint?>? textureFlags,
        IReadOnlyDictionary<uint, DdmTextureSourceState?>? textureStates)
    {
        // geom.xvu passes vertex diffuse directly; the stored material RGBA is not a shader multiplier.
        renderMaterial.BaseColor = Vector4.One;

        var isAdditive = (material.Flags & 1) != 0;
        var textureState = textureStates?.GetValueOrDefault(material.PsxTextureIndex);
        var psxFlags = textureStates is not null ? textureState?.Flags : textureFlags?.GetValueOrDefault(material.PsxTextureIndex);
        byte? alphaBits = null;
        byte[]? originalPng = null;
        byte[]? originalDds = null;
        var textureName = material.TextureName;
        var ordinalResolved = false;
        if (textureState?.TextureOrdinal is { } ordinal && ddxTextures is DdxCompanionTextureCache cache)
        {
            var entry = cache.GetOriginalEntry(ordinal);
            textureName = entry.Key;
            originalDds = entry.Value;
            ordinalResolved = true;
        }
        if (ordinalResolved || !textureName.Equals("No_Texture_Map", StringComparison.OrdinalIgnoreCase))
        {
            if (originalDds is not null || ddxTextures != null && ddxTextures.TryGetValue(textureName, out originalDds))
            {
                alphaBits = DdmSourceMaterialState.ReadAlphaBits(originalDds);
            }
            // A duplicate display name may refer to different physical DDS slots. Keep portable
            // decoding on the same exact payload retained for the native program.
            var texturePayloads = ordinalResolved
                ? new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase) { [textureName] = originalDds! }
                : ddxTextures;
            var loaded = MeshTextureHelper.LoadTexture(textureDirs, textureName, texturePayloads);
            if (loaded != null)
            {
                originalPng = loaded.Value.Bytes;
                var pngBytes = isAdditive
                    ? MeshTextureHelper.ConvertLuminanceToAlpha(originalPng)
                    : originalPng;
                renderMaterial.TextureIndex ??= AddDdmTexture(document, textureName, pngBytes, textureState);
                // This fallback is only a portable summary. Pixel transparency cannot prove original GPU state.
                renderMaterial.AlphaMode = isAdditive || loaded.Value.HasAlpha
                    ? ModelAlphaMode.Blend : ModelAlphaMode.Opaque;
            }
        }

        var sourceAlpha = DdmSourceMaterialState.Resolve(material.Flags, alphaBits, psxFlags);
        if (sourceAlpha == DdmSourceAlphaMode.Cutout)
        {
            renderMaterial.AlphaMode = ModelAlphaMode.Mask;
            renderMaterial.AlphaCutoff = 149f / 255f;
        }
        else if (sourceAlpha == DdmSourceAlphaMode.Opaque)
        {
            renderMaterial.AlphaMode = ModelAlphaMode.Opaque;
        }
        else if (isAdditive || sourceAlpha == DdmSourceAlphaMode.AlphaBlend)
        {
            renderMaterial.AlphaMode = ModelAlphaMode.Blend;
        }
        if ((material.Flags & 2) != 0)
        {
            renderMaterial.DoubleSided = true;
        }

        renderMaterial.NativeMetadata.RemoveAll(static metadata => metadata is DdmBlendRenderMetadata);
        renderMaterial.NativeMetadata.Add(new DdmBlendRenderMetadata(material.Flags, material.PsxTextureIndex,
            textureName, material.DiffuseR, material.DiffuseG, material.DiffuseB, material.DiffuseA)
        {
            PsxTextureFlags = psxFlags,
            SourceAlphaBits = alphaBits,
            SourceAlphaMode = sourceAlpha,
            OriginalTexturePng = originalPng,
            OriginalTextureDds = originalDds,
            TextureState = textureState,
            TextureDeclarationUnresolved = textureStates is not null && textureState is null ||
                textureState?.TextureOrdinal is not null && !ordinalResolved,
            SourceSphereCenter = new Vector3(sourceObject.BBoxCenterX, sourceObject.BBoxCenterY, sourceObject.BBoxCenterZ),
            SourceSphereRadius = sourceObject.SphereRadius,
            PortableApproximation = DescribePortableLoss(textureState, originalDds, sourceAlpha switch
            {
                DdmSourceAlphaMode.Additive => "Additive display-domain blending is approximated by white RGB and luminance-derived alpha.",
                DdmSourceAlphaMode.AlphaBlend => "Display-domain source-alpha blending is represented by portable alpha blending.",
                DdmSourceAlphaMode.Cutout => "Portable alpha cutoff cannot declare the original strict GREATER comparison.",
                DdmSourceAlphaMode.Unknown => "Original alpha state is unresolved; portable alpha is inferred from decoded pixels.",
                _ => null
            })
        });
    }

    private static string? DescribePortableLoss(DdmTextureSourceState? state, byte[]? originalDds, string? alphaLoss)
    {
        var losses = new List<string>();
        if (alphaLoss is not null)
        {
            losses.Add(alphaLoss);
        }
        if (originalDds is not null)
        {
            losses.Add("Portable PNG uses the base surface; the original DDS mip chain is not embedded in portable outputs.");
        }
        if (state?.HasDetail == true)
        {
            losses.Add("The source MODULATE2X detail stage and UV scale are retained but not applied to portable materials.");
        }
        if (state?.HasPolygonOffset == true)
        {
            losses.Add("Authored polygon-offset units are retained but not mapped to a different depth format.");
        }
        return losses.Count > 0 ? string.Join(" ", losses) : null;
    }

    private static int AddDdmTexture(ModelDocument document, string name, byte[] pngBytes, DdmTextureSourceState? state)
    {
        var wrapU = state?.ClampU == true ? ModelTextureWrap.ClampToEdge : ModelTextureWrap.Repeat;
        var wrapV = state?.ClampV == true ? ModelTextureWrap.ClampToEdge : ModelTextureWrap.Repeat;
        for (var i = 0; i < document.Textures.Count; i++)
        {
            var texture = document.Textures[i];
            if (string.Equals(texture.Name, name, StringComparison.OrdinalIgnoreCase) &&
                texture.WrapU == wrapU && texture.WrapV == wrapV && texture.PngBytes is { } existingBytes &&
                existingBytes.AsSpan().SequenceEqual(pngBytes))
            {
                return i;
            }
        }

        document.Textures.Add(new ModelTexture
        {
            Name = name,
            PngBytes = pngBytes,
            WrapU = wrapU,
            WrapV = wrapV
        });
        return document.Textures.Count - 1;
    }

    private static void PopulateDdmWithLayout(
        ModelDocument document,
        DdmFile ddm,
        PsxLayoutFile? psx,
        IReadOnlyDictionary<string, byte[]>? ddxTextures,
        List<string> textureDirs,
        string nodePrefix,
        DdmSkyClassifier.Result? sky = null,
        IReadOnlyDictionary<uint, uint?>? textureFlags = null,
        IReadOnlyDictionary<uint, DdmTextureSourceState?>? textureStates = null)
    {
        if (psx == null)
        {
            for (var objectIndex = 0; objectIndex < ddm.Objects.Count; objectIndex++)
            {
                var obj = ddm.Objects[objectIndex];
                AddDdmObjectMeshNodes(
                    document,
                    BuildDdmObjectMeshes(document, obj, objectIndex, ddxTextures, textureDirs, sky, textureFlags, textureStates),
                    BuildNodeName(nodePrefix, obj.Name, null, sky?.ObjectIndices.Contains(objectIndex) == true),
                    sky?.ObjectIndices.Contains(objectIndex) == true
                        ? sky.AnchorTransform
                        : Matrix4x4.Identity);
            }

            return;
        }

        var ddmByHash = DdmHashLookup.Build(ddm);
        var meshSlotToDdm = DdmHashLookup.ResolveMeshIndices(psx, ddmByHash);
        var placedIndices = new HashSet<int>();
        var emittedSkyIndices = new HashSet<int>();
        var meshCache = new Dictionary<int, List<int>>();

        foreach (var psxObj in psx.Objects)
        {
            if (!meshSlotToDdm.TryGetValue(psxObj.MeshIndex, out var ddmIndex) ||
                (uint)ddmIndex >= (uint)ddm.Objects.Count)
            {
                continue;
            }

            placedIndices.Add(ddmIndex);
            var isSky = sky?.ObjectIndices.Contains(ddmIndex) == true;
            if (isSky && !emittedSkyIndices.Add(ddmIndex))
            {
                continue;
            }

            if (!meshCache.TryGetValue(ddmIndex, out var meshIndices))
            {
                meshIndices = [];
                foreach (var mesh in BuildDdmObjectMeshes(
                             document, ddm.Objects[ddmIndex], ddmIndex, ddxTextures, textureDirs, sky, textureFlags, textureStates))
                {
                    var addedIndex = ModelDocumentGeometryAdapter.AddMesh(document, mesh);
                    if (addedIndex.HasValue)
                    {
                        meshIndices.Add(addedIndex.Value);
                    }
                }

                meshCache[ddmIndex] = meshIndices;
            }

            var transform = isSky
                ? sky!.AnchorTransform
                : Matrix4x4.CreateTranslation(new Vector3(-psxObj.X, -psxObj.Y, psxObj.Z));
            foreach (var meshIndex in meshIndices)
            {
                var meshName = document.Meshes[meshIndex].Name;
                ModelDocumentGeometryAdapter.AddMeshNode(
                    document,
                    BuildNodeName(nodePrefix, meshName, psxObj.MeshIndex, isSky),
                    meshIndex,
                    transform);
            }
        }

        for (var objectIndex = 0; objectIndex < ddm.Objects.Count; objectIndex++)
        {
            if (placedIndices.Contains(objectIndex))
            {
                continue;
            }

            var obj = ddm.Objects[objectIndex];
            var isSky = sky?.ObjectIndices.Contains(objectIndex) == true;
            AddDdmObjectMeshNodes(
                document,
                BuildDdmObjectMeshes(document, obj, objectIndex, ddxTextures, textureDirs, sky, textureFlags, textureStates),
                BuildNodeName(nodePrefix, obj.Name, null, isSky),
                isSky ? sky!.AnchorTransform : Matrix4x4.Identity);
        }
    }

    private static string BuildNodeName(
        string nodePrefix,
        string meshName,
        ushort? meshIndex,
        bool isSky)
    {
        var normalizedMeshName = meshName.StartsWith("sky__", StringComparison.Ordinal)
            ? meshName[5..]
            : meshName;
        var name = meshIndex.HasValue
            ? $"{nodePrefix}_{normalizedMeshName}_{meshIndex.Value:D4}"
            : $"{nodePrefix}_{normalizedMeshName}";
        return isSky ? "sky__" + name : name;
    }

    private static void AddDdmObjectMeshNodes(
        ModelDocument document,
        List<ModelMesh> meshes,
        string baseNodeName,
        Matrix4x4 transform)
    {
        foreach (var mesh in meshes)
        {
            ModelDocumentGeometryAdapter.AddMeshNode(document, baseNodeName, mesh, transform);
        }
    }

    /// <summary>Builds one mesh with source-ordered splits; companion indices and flat bounds do not imply decal ranks.</summary>
    private static List<ModelMesh> BuildDdmObjectMeshes(
        ModelDocument document,
        DdmObject obj,
        int objectIndex,
        IReadOnlyDictionary<string, byte[]>? ddxTextures,
        List<string> textureDirs,
        DdmSkyClassifier.Result? sky = null,
        IReadOnlyDictionary<uint, uint?>? textureFlags = null,
        IReadOnlyDictionary<uint, DdmTextureSourceState?>? textureStates = null)
    {
        var isSky = sky?.ObjectIndices.Contains(objectIndex) == true;
        var skyLayer = isSky ? sky!.LayerOrder.GetValueOrDefault(objectIndex) : 0;
        var meshName = isSky ? "sky__" + obj.Name : obj.Name;
        var baseMesh = new ModelMesh { Name = meshName };
        if (obj.Vertices.Count == 0 || obj.Indices.Length == 0)
        {
            return [baseMesh];
        }

        var materialIndices = AddDdmObjectMaterials(document, obj, ddxTextures, textureDirs, textureFlags, textureStates);
        for (var splitIndex = 0; splitIndex < obj.Splits.Count; splitIndex++)
        {
            var split = obj.Splits[splitIndex];
            if (split.IndexCount < 3 || split.MaterialIndex >= obj.Materials.Count)
            {
                continue;
            }

            var primitive = AddDdmStripPrimitive(
                baseMesh,
                $"split_{splitIndex:D3}",
                materialIndices[split.MaterialIndex],
                obj,
                split);
            if (primitive != null && isSky)
            {
                primitive.NativeMetadata.Add(new PsxSkyRenderMetadata(sky!.SkyColor, skyLayer));
            }
        }

        return [baseMesh];
    }

    private static int[] AddDdmObjectMaterials(
        ModelDocument document,
        DdmObject obj,
        IReadOnlyDictionary<string, byte[]>? ddxTextures,
        List<string> textureDirs,
        IReadOnlyDictionary<uint, uint?>? textureFlags,
        IReadOnlyDictionary<uint, DdmTextureSourceState?>? textureStates)
    {
        var materialIndices = new int[obj.Materials.Count];
        for (var i = 0; i < obj.Materials.Count; i++)
        {
            var material = obj.Materials[i];
            var renderMaterial = new RenderMaterial { Name = material.Name };
            ApplyDdmMaterial(document, renderMaterial, material, obj, ddxTextures, textureDirs, textureFlags, textureStates);
            materialIndices[i] = ModelDocumentGeometryAdapter.AddMaterial(document, renderMaterial);
        }

        return materialIndices;
    }

    private static ModelPrimitive? AddDdmStripPrimitive(
        ModelMesh mesh,
        string name,
        int materialIndex,
        DdmObject obj,
        DdmSplit split)
    {
        var vertices = new List<ModelVertex>();
        var indices = new List<int>();
        var end = Math.Min(obj.Indices.Length, split.IndexOffset + split.IndexCount);

        for (var i = split.IndexOffset; i + 2 < end; i++)
        {
            var ai = obj.Indices[i];
            var bi = obj.Indices[i + 1];
            var ci = obj.Indices[i + 2];
            if (ai == bi || ai == ci || bi == ci ||
                ai >= obj.Vertices.Count ||
                bi >= obj.Vertices.Count ||
                ci >= obj.Vertices.Count)
            {
                continue;
            }

            var va = MakeDdmVertex(obj.Vertices[ai]);
            var vb = MakeDdmVertex(obj.Vertices[bi]);
            var vc = MakeDdmVertex(obj.Vertices[ci]);
            if ((i - split.IndexOffset) % 2 == 0)
            {
                ModelDocumentGeometryAdapter.AddTriangle(vertices, indices, va, vb, vc);
            }
            else
            {
                ModelDocumentGeometryAdapter.AddTriangle(vertices, indices, vb, va, vc);
            }
        }

        return ModelDocumentGeometryAdapter.AddPrimitive(mesh, name, materialIndex, vertices, indices);
    }

    private static ModelVertex MakeDdmVertex(DdmVertex vertex)
    {
        var normal = ModelDocumentGeometryAdapter.NormalizeOrDefault(new Vector3(-vertex.NX, -vertex.NY, vertex.NZ));
        var position = new Vector3(-vertex.X, -vertex.Y, vertex.Z);

        return new ModelVertex(
            position,
            normal,
            new Vector4(vertex.R / 255f, vertex.G / 255f, vertex.B / 255f, vertex.A / 255f),
            new Vector2(vertex.U, vertex.V));
    }
}
