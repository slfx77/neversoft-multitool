using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     PSX character assembly: object-parent skeleton, combined skinned mesh
///     binned by material, single-bone influences via the resolver.
/// </summary>
internal static class PsxSkinnedGeometryWriter
{
    /// <summary>
    ///     Character-hierarchy populator for PSX models. Emits a skeleton derived
    ///     from the object parent chain (one bone per object), a combined skinned
    ///     mesh that bins faces by material, and per-vertex single-bone influences
    ///     resolved via <see cref="PsxCharacterMeshResolver" /> (stitched + attachment
    ///     vertices follow their source body part).
    ///     PSX character rendering is piecewise-rigid: the engine builds one
    ///     world-space SMatrix per body part and renders each part against its
    ///     own matrix. The exported glTF keeps the authored parent hierarchy for
    ///     bind placement, while animation channels compensate for glTF's parent
    ///     rotation chaining.
    ///     Optional instance names, bone prefix, and root transform let a
    ///     dedicated level-object caller emit several isolated copies without
    ///     changing the source geometry or bind hierarchy. Their defaults are
    ///     the historical single-character output contract.
    ///     <paramref name="wibbleSineGate" /> is the import's
    ///     <see cref="PsxEngineProfile.WibbleSineGate" />, which decides each
    ///     corner's wibble amplitudes; null keeps the stored bytes.
    ///     With <paramref name="reconstructSplineAppendages" /> the parts a
    ///     spline boss's code builds every frame from its controller boxes are
    ///     added as the game builds them (<see cref="PsxSplineAppendageWriter" />):
    ///     joints after the file's own bones and their geometry in primitives of
    ///     its own. The caller then writes those joints' channels for every clip
    ///     (<see cref="PsxSplineAppendagePoses" />); the placed level instances,
    ///     which share one clip record, pass false.
    /// </summary>
    internal static void PopulatePsxSkinned(
        ModelDocument document,
        PsxMeshFile psxFile,
        PshFile? pshFile,
        MeshChecksumTextureResolver? textureProvider,
        bool flatSkeleton,
        IReadOnlySet<int>? flatBoneIndices,
        PsxSplineClawLocator.ResolvedClaw? splineClaw,
        IReadOnlyList<PsxSplineControllerChain>? splineChains,
        IReadOnlySet<int>? hiddenObjectIndices,
        bool reconstructSplineAppendages,
        PsxEngineLight? engineLight = null,
        int? wibbleSineGate = null,
        string skeletonName = "skeleton",
        Matrix4x4? rootTransform = null,
        string boneNamePrefix = "",
        string combinedMeshName = "combined_mesh")
    {
        var skeletonIndex = document.Skeletons.Count;
        var skeleton = BuildPsxSkeleton(
            psxFile, pshFile, flatSkeleton, flatBoneIndices,
            skeletonName, rootTransform, boneNamePrefix);
        document.Skeletons.Add(skeleton);

        var textureDims = new Dictionary<uint, (int Width, int Height)>();
        var textures = new PsxFaceTextureBinding(textureProvider);
        var materialCache = new Dictionary<PsxMaterialKey, int>();
        var untexturedMaterial = ModelDocumentGeometryAdapter.AddMaterial(document, new RenderMaterial
        {
            Name = "untextured",
            BaseColor = Vector4.One,
            DoubleSided = false
        });

        var lodVariants = PsxGeometryHelpers.BuildPsxLodVariantSet(psxFile);
        splineChains ??= PsxSplineAppendageGeometry.FindControllerChains(psxFile);
        // The same set tells the still-picture adapter which parts' textures it need not ask for.
        var undrawnObjects = PsxCharacterUndrawnObjects.Find(psxFile, splineChains, hiddenObjectIndices);
        // The game builds the tentacles or the tail every frame the boss is active, so they are built at rest, in a
        // still pose and in clips alike.
        var appendages = reconstructSplineAppendages
            ? PsxSplineAppendageWriter.AddJoints(skeleton, psxFile, splineChains, boneNamePrefix)
            : null;
        var buckets = new Dictionary<int, PsxSkinnedBucket>();

        for (var objectIndex = 0; objectIndex < psxFile.Objects.Count; objectIndex++)
        {
            if (undrawnObjects.Contains(objectIndex))
            {
                continue;
            }

            var meshIndex = PsxMeshSemantics.GetCharacterMeshIndex(psxFile, objectIndex);
            if (meshIndex < 0 || meshIndex >= psxFile.Meshes.Count || lodVariants.Contains(meshIndex))
            {
                continue;
            }

            var psxMesh = psxFile.Meshes[meshIndex];
            if (psxMesh.Faces.Count == 0)
            {
                continue;
            }

            // Keep the owning mesh's mode even when a corner's normal resolves to an attachment mesh.
            bool? sourceDynamicLighting = psxFile.Version == 6 ? psxMesh.UsesDynamicLighting : null;
            foreach (var face in psxMesh.Faces)
            {
                var (materialIndex, texDims, bindsTexture) = ResolvePsxFaceMaterial(
                    document, face, textures, textureDims, materialCache, untexturedMaterial);

                if (!buckets.TryGetValue(materialIndex, out var bucket))
                {
                    bucket = new PsxSkinnedBucket();
                    buckets[materialIndex] = bucket;
                }

                AddPsxSkinnedFace(
                    engineLight, wibbleSineGate,
                    bucket.Vertices, bucket.Indices, bucket.Influences,
                    psxFile, objectIndex, meshIndex, psxMesh, face, bindsTexture, texDims, sourceDynamicLighting, null);
            }
        }

        var combinedMesh = new ModelMesh { Name = combinedMeshName };
        foreach (var (materialIndex, bucket) in buckets)
        {
            ModelDocumentGeometryAdapter.AddPrimitive(combinedMesh, $"mat_{materialIndex:D3}",
                materialIndex, bucket.Vertices, bucket.Indices,
                new ModelSkinBinding
                {
                    SkeletonIndex = skeletonIndex,
                    Influences = bucket.Influences.ToArray()
                });
        }

        if (appendages is { Rig.IsTail: true } tail)
        {
            PsxSplineAppendageWriter.AppendTail(document, combinedMesh, skeletonIndex, tail, textureProvider,
                textureDims, materialCache);
        }
        else if (appendages is { } tentacles)
        {
            // The claw companion is a separate PSX asset scope whose small numeric texture checksums can overlap the
            // character's, so its textures and materials keep caches of their own.
            PsxSplineAppendageWriter.AppendTentacles(document, combinedMesh, skeletonIndex, tentacles, splineClaw,
                textureProvider, new PsxSplineAppendageWriter.FaceSink(
                    new Dictionary<uint, (int Width, int Height)>(),
                    new Dictionary<PsxMaterialKey, int>(),
                    untexturedMaterial, engineLight, wibbleSineGate));
        }

        ModelDocumentGeometryAdapter.AddMeshNode(document, combinedMeshName, combinedMesh);
    }

    /// <summary>
    ///     Builds the joint tree from the object table + HIER parents alone —
    ///     no mesh data involved, which is why the carved N64 model path can
    ///     reuse it against a shell whose geometry lives in a separate render
    ///     bank. Instance overrides affect only skeleton identity, bone names,
    ///     and the synthetic-root placement; local binds remain source-authored.
    /// </summary>
    internal static ModelSkeleton BuildPsxSkeleton(
        PsxMeshFile psxFile,
        PshFile? pshFile,
        bool flatSkeleton,
        IReadOnlySet<int>? flatBoneIndices,
        string skeletonName = "skeleton",
        Matrix4x4? rootTransform = null,
        string boneNamePrefix = "")
    {
        var skeleton = new ModelSkeleton
        {
            Name = skeletonName,
            RootTransform = rootTransform ?? Matrix4x4.Identity
        };
        var objects = psxFile.Objects;
        var bonePositionsGltf = new Vector3[objects.Count];
        for (var i = 0; i < objects.Count; i++)
        {
            bonePositionsGltf[i] = PsxMeshSemantics.ToGltfPosition(
                PsxMeshSemantics.GetObjectOffset(psxFile, objects[i]));
        }

        for (var i = 0; i < objects.Count; i++)
        {
            var worldBindGltf = bonePositionsGltf[i];
            var meshIndex = PsxMeshSemantics.GetCharacterMeshIndex(psxFile, i);
            var sourceName = pshFile?.GetBoneName(i)
                             ?? (meshIndex >= 0
                                 ? PsxGeometryHelpers.ResolvePsxMeshName(psxFile, meshIndex)
                                 : null)
                             ?? $"bone_{i}";
            var name = string.Concat(boneNamePrefix, sourceName);

            var parent = flatSkeleton || flatBoneIndices?.Contains(i) == true
                ? -1
                : objects[i].ParentIndex;
            if (parent < 0 || parent >= objects.Count || parent == i)
            {
                parent = -1;
            }

            var localBindGltf = parent >= 0
                ? worldBindGltf - bonePositionsGltf[parent]
                : worldBindGltf;

            skeleton.Bones.Add(new ModelBone
            {
                Name = name,
                ParentIndex = parent,
                LocalTransform = Matrix4x4.CreateTranslation(localBindGltf),
                InverseBindMatrix = Matrix4x4.CreateTranslation(-worldBindGltf)
            });
        }

        return skeleton;
    }

    /// <summary>The material one face draws with, as the level writer binds it.</summary>
    /// <remarks>
    ///     The engine bakes every model's faces against one texture table at load, characters' included, so checksum 0
    ///     binds the record named 0 when one is loaded (<see cref="PsxFaceTextureBinding" />): THPS2's c_bus,
    ///     Spider-Man 2's xavier and Apocalypse's tank name such a record.
    /// </remarks>
    /// <param name="document">The document receiving materials and images.</param>
    /// <param name="face">The parsed face.</param>
    /// <param name="textures">The binding for the file the face belongs to.</param>
    /// <param name="textureDims">That file's image sizes.</param>
    /// <param name="materialCache">That file's materials.</param>
    /// <param name="untexturedMaterial">The document's untextured material.</param>
    /// <returns>
    ///     The material, the image size its UVs are measured against, and whether the material names a texture
    ///     (checksum 0 included).
    /// </returns>
    internal static (int MaterialIndex, (int Width, int Height) TexDims, bool BindsTexture) ResolvePsxFaceMaterial(
        ModelDocument document,
        PsxFace face,
        PsxFaceTextureBinding textures,
        Dictionary<uint, (int Width, int Height)> textureDims,
        Dictionary<PsxMaterialKey, int> materialCache,
        int untexturedMaterial)
    {
        var key = textures.MaterialKey(face);
        // A face that binds no texture still carries real primitive render state. THPS1 skware has untextured ABR1
        // planes; collapsing them into the opaque fallback material makes those planes solid in glTF.
        var materialIndex = key is { TextureId: null, SemiTransparent: false, DoubleSided: false }
            ? untexturedMaterial
            : PsxGeometryHelpers.GetOrCreatePsxMaterial(document, key, textures.Resolver, textureDims, materialCache);

        var texDims = key.TextureId is { } textureId && textureDims.TryGetValue(textureId, out var dims)
            ? dims
            : (Width: 256, Height: 256);
        return (materialIndex, texDims, key.TextureId is not null);
    }

    internal static void AddPsxSkinnedFace(
        PsxEngineLight? engineLight,
        int? wibbleSineGate,
        List<ModelVertex> vertices,
        List<int> indices,
        List<ModelBoneInfluences> influences,
        PsxMeshFile psxFile,
        int objectIndex,
        int meshIndex,
        PsxMesh mesh,
        PsxFace face,
        bool bindsTexture,
        (int Width, int Height) texDims,
        bool? sourceDynamicLighting,
        PsxSplineTipPlacement? tipPlacement)
    {
        var isPs1 = psxFile.Version != 0x06;
        // MIXED-lit FILES (animated characters: venom 394/414, docock
        // 371/539) keep the neutral rule — per-level light rigs vary and the
        // viewer's own lighting approximates them well (the verified
        // venom/spidey look). FULLY-lit files are FE props (control.psx's
        // pad, 892/892): the engine draws those with the FE preview light
        // MULTIPLIED into the authored albedo, so bake exactly that and carry
        // it in the packet colours.
        var bakeEngineLight = isPs1 && engineLight != null
                                    && PsxGeometryHelpers.IsEngineLitFace(psxFile.Version, mesh, face);
        var authored = PsxGeometryHelpers.ComputePsxFaceColors(
            psxFile.Version, mesh, face, psxFile.GouraudPalette,
            !bakeEngineLight);
        var (c0, c1, c2, c3) = authored;
        c0 = PsxGeometryHelpers.ApplyPsxUntexturedBlend(face, bindsTexture, c0);
        c1 = PsxGeometryHelpers.ApplyPsxUntexturedBlend(face, bindsTexture, c1);
        c2 = PsxGeometryHelpers.ApplyPsxUntexturedBlend(face, bindsTexture, c2);
        c3 = PsxGeometryHelpers.ApplyPsxUntexturedBlend(face, bindsTexture, c3);
        if (bakeEngineLight)
        {
            // The attachment-resolving overload: a stitched corner's baked
            // light must come from the SAME normal the writer exports below.
            c0 = PsxGeometryHelpers.BakeEngineLight(psxFile, meshIndex, mesh, face, 0, engineLight!);
            c1 = PsxGeometryHelpers.BakeEngineLight(psxFile, meshIndex, mesh, face, 1, engineLight!);
            c2 = PsxGeometryHelpers.BakeEngineLight(psxFile, meshIndex, mesh, face, 2, engineLight!);
            if (face.IsQuad)
            {
                c3 = PsxGeometryHelpers.BakeEngineLight(psxFile, meshIndex, mesh, face, 3, engineLight!);
            }
        }

        var isPs1TexturedModulation = isPs1 && face.IsTextured;
        // Engine-lit SUPER faces skip the packet colour so the viewer's
        // standard lit path shades them from normals; baked FE-prop faces
        // carry their baked colours in the packets.
        // Always emit the PS1 packet. Gating it on the lit state (added
        // 2026-07-29) made an all-lit file emit NO packet at all, which
        // downgrades the vertex type and strips both _PSX_COLOR_0 and
        // COLOR_1 from the GLB — silently switching off the viewer's
        // PS1-fidelity path for exactly the files it matters most on.
        var emitPacket = isPs1;
        var packetUsesTexturedScale = face.IsTextured && (bindsTexture || !face.IsSemiTransparent);
        Vector4? p0 = emitPacket
            ? PsxGeometryHelpers.ToPsxPacketColor(c0, packetUsesTexturedScale)
            : null;
        Vector4? p1 = emitPacket
            ? PsxGeometryHelpers.ToPsxPacketColor(c1, packetUsesTexturedScale)
            : null;
        Vector4? p2 = emitPacket
            ? PsxGeometryHelpers.ToPsxPacketColor(c2, packetUsesTexturedScale)
            : null;
        Vector4? p3 = emitPacket
            ? PsxGeometryHelpers.ToPsxPacketColor(c3, packetUsesTexturedScale)
            : null;
        c0 = PsxGeometryHelpers.DisplayRgbToLinear(c0, isPs1TexturedModulation);
        c1 = PsxGeometryHelpers.DisplayRgbToLinear(c1, isPs1TexturedModulation);
        c2 = PsxGeometryHelpers.DisplayRgbToLinear(c2, isPs1TexturedModulation);
        c3 = PsxGeometryHelpers.DisplayRgbToLinear(c3, isPs1TexturedModulation);
        var blendRate = PsxGeometryHelpers.AuthoredUntexturedBlendRate(isPs1, bakeEngineLight, face, psxFile.GouraudPalette);
        if (blendRate.HasValue)
            (p0, p1, p2, p3) = authored;

        var v0 = MakePsxSkinnedVertex(psxFile, objectIndex, meshIndex, mesh, face, 0, c0, p0, texDims, tipPlacement,
            packetUsesTexturedScale, sourceDynamicLighting, blendRate, wibbleSineGate, out var i0);
        var v1 = MakePsxSkinnedVertex(psxFile, objectIndex, meshIndex, mesh, face, 1, c1, p1, texDims, tipPlacement,
            packetUsesTexturedScale, sourceDynamicLighting, blendRate, wibbleSineGate, out var i1);
        var v2 = MakePsxSkinnedVertex(psxFile, objectIndex, meshIndex, mesh, face, 2, c2, p2, texDims, tipPlacement,
            packetUsesTexturedScale, sourceDynamicLighting, blendRate, wibbleSineGate, out var i2);
        // glTF front faces are CCW; PSX slot order is CW under the (X,-Y,-Z)
        // handedness map, so emit reversed to make winding agree with the
        // stored (outward) normals, as established by the historical corpus
        // analysis and pinned by the PSX geometry regression tests.
        ModelDocumentGeometryAdapter.AddSkinnedTriangle(vertices, indices, influences, v0, i0, v2, i2, v1, i1);

        if (face.IsQuad)
        {
            var v3 = MakePsxSkinnedVertex(psxFile, objectIndex, meshIndex, mesh, face, 3, c3, p3, texDims, tipPlacement,
                packetUsesTexturedScale, sourceDynamicLighting, blendRate, wibbleSineGate, out var i3);
            ModelDocumentGeometryAdapter.AddSkinnedTriangle(vertices, indices, influences, v1, i1, v2, i2, v3, i3);
        }
    }

    private static ModelVertex MakePsxSkinnedVertex(
        PsxMeshFile psxFile,
        int objectIndex,
        int meshIndex,
        PsxMesh mesh,
        PsxFace face,
        int slot,
        Vector4 color,
        Vector4? psxPacketColor,
        (int Width, int Height) texDims,
        PsxSplineTipPlacement? tipPlacement,
        bool packetUsesTexturedScale,
        bool? sourceDynamicLighting,
        byte? untexturedBlendRate,
        int? wibbleSineGate,
        out ModelBoneInfluences influence)
    {
        var vertexIndex = PsxGeometryHelpers.GetPsxFaceVertexIndex(face, slot);
        var resolved = PsxCharacterMeshResolver.ResolveVertex(psxFile, meshIndex, vertexIndex);

        var normalMesh = mesh;
        var normalVertexIndex = vertexIndex;
        if (resolved is
            {
                UsedAttachment: true, AttachmentResolved: true, SourceMeshIndex: >= 0, SourceVertexIndex: >= 0
            }
            && resolved.SourceMeshIndex < psxFile.Meshes.Count)
        {
            var candidate = psxFile.Meshes[resolved.SourceMeshIndex];
            if (candidate.HasPerVertexNormals && resolved.SourceVertexIndex < candidate.VertexCount)
            {
                normalMesh = candidate;
                normalVertexIndex = (uint)resolved.SourceVertexIndex;
            }
        }

        var worldPosition = resolved.WorldPosition;
        var normal = PsxGeometryHelpers.ComputePsxVertexNormal(normalMesh, face, normalVertexIndex);
        var jointIndex = resolved.SourceObjectIndex >= 0 ? resolved.SourceObjectIndex : objectIndex;
        if (tipPlacement is { } placement)
        {
            var source = mesh.Vertices[(int)vertexIndex];
            worldPosition = placement.TransformPosition(new Vector3(source.X, source.Y, source.Z));
            var nativeNormal = PsxMeshSemantics.ToGltfPosition(normal);
            normal = Vector3.Normalize(PsxMeshSemantics.ToGltfPosition(
                placement.TransformDirection(nativeNormal)));
            jointIndex = placement.JointIndex;
        }

        var texCoord = face.GetTextureCoordinate(slot);
        var psxPrimitiveFlags = Vector3.Zero;
        if (psxPacketColor.HasValue)
        {
            var texturedFlag = packetUsesTexturedScale ? 1f : 0f;
            var gouraudFlag = face.IsGouraud ? 1f : 0f;
            psxPrimitiveFlags = new Vector3(texturedFlag, gouraudFlag, 1f);
        }

        var vertex = new ModelVertex(
            PsxMeshSemantics.ToGltfPosition(worldPosition),
            normal,
            color,
            PsxGeometryHelpers.ComputePsxTextureUv(psxFile.Version, face, texCoord.U, texCoord.V, texDims.Width,
                texDims.Height))
        {
            PsxDynamicLighting = sourceDynamicLighting,
            PsxPacketColor = psxPacketColor,
            PsxUntexturedBlendRate = untexturedBlendRate,
            PsxPrimitiveFlags = psxPrimitiveFlags,
            TextureWibble = ModelTextureWibble.FromFace(psxFile.Version, face, slot, texDims, wibbleSineGate)
        };

        influence = ModelBoneInfluences.Single(jointIndex);
        return vertex;
    }

    private sealed class PsxSkinnedBucket
    {
        public List<ModelVertex> Vertices { get; } = [];
        public List<int> Indices { get; } = [];
        public List<ModelBoneInfluences> Influences { get; } = [];
    }
}
