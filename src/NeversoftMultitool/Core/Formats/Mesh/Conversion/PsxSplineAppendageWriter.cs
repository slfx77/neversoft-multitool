// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Adds a spline boss's run-time appendages to the character the skinned writer emits: the joints, then Doctor
///     Octopus's ribbons and claws or Scorpion's tail, each in primitives of their own on the character's skin.
/// </summary>
internal static class PsxSplineAppendageWriter
{
    /// <summary>Plans the joints for the figure's chains, evaluates the rest pose and adds the joints to the skeleton.</summary>
    /// <param name="skeleton">The character skeleton, holding exactly the file's own bones.</param>
    /// <param name="file">The parsed character file.</param>
    /// <param name="chains">The discovered controller chains, in the game's order.</param>
    /// <param name="boneNamePrefix">The instance prefix of the skeleton's bone names.</param>
    /// <returns>The joints and their rest pose, or null when the figure has no appendage the game builds as read.</returns>
    internal static Built? AddJoints(ModelSkeleton skeleton, PsxMeshFile file,
        IReadOnlyList<PsxSplineControllerChain> chains, string boneNamePrefix)
    {
        if (PsxSplineAppendageRig.TryCreate(file, chains) is not { } rig || skeleton.Bones.Count != rig.FirstBone)
        {
            return null;
        }

        var restWorlds = new PsxSkeletonPoseSampler(skeleton, rig.FirstBone).Rest();
        var rest = PsxSplineAppendageFrames.Evaluate(rig, restWorlds);
        rig.AddJoints(skeleton, rest, boneNamePrefix);
        return new Built(rig, rest, restWorlds);
    }

    /// <summary>Emits Doctor Octopus's four ribbons and, when the claw companion was found, his four claws.</summary>
    /// <param name="document">The document receiving materials and textures.</param>
    /// <param name="mesh">The character's combined mesh.</param>
    /// <param name="skeletonIndex">The character skeleton.</param>
    /// <param name="built">The added joints.</param>
    /// <param name="claw">The claw companion, or null when none was found.</param>
    /// <param name="textureProvider">The character's own textures, used for the ribbon when no claw file is found.</param>
    /// <param name="faces">The skinned writer's face emitter and the claw file's isolated material caches.</param>
    internal static void AppendTentacles(ModelDocument document, ModelMesh mesh, int skeletonIndex, Built built,
        PsxSplineClawLocator.ResolvedClaw? claw, MeshChecksumTextureResolver? textureProvider, FaceSink faces)
    {
        // The ribbon's image is listed in claw.psx's texture table; the game finds it by checksum among the loaded ones.
        var ribbonMaterial = PsxGeometryHelpers.GetOrCreatePsxMaterial(document, PsxOckRibbonBuilder.TextureHash,
            false, true, 0, claw?.TextureProvider ?? textureProvider, faces.TextureDims, faces.MaterialCache);
        var ribbonTexture = faces.TextureDims.TryGetValue(PsxOckRibbonBuilder.TextureHash, out var dims)
            ? dims
            : (Width: 256, Height: 256);
        for (var tentacle = 0; tentacle < PsxSplineAppendageRig.Tentacles; tentacle++)
        {
            var (vertices, indices, influences) = (new List<ModelVertex>(), new List<int>(), new List<ModelBoneInfluences>());
            var ribbon = PsxOckRibbonBuilder.Append(built.Rig, built.Rest, tentacle, ribbonTexture, vertices, indices,
                influences);
            ModelDocumentGeometryAdapter.AddPrimitive(mesh, $"mat_{ribbonMaterial:D3}_tentacle_{tentacle}",
                ribbonMaterial, vertices, indices, Skin(skeletonIndex, influences))?.NativeMetadata.Add(ribbon);
        }

        if (claw is not { ObjectIndex: >= 0, MeshIndex: >= 0 } resolved ||
            resolved.ObjectIndex >= resolved.File.Objects.Count || resolved.MeshIndex >= resolved.File.Meshes.Count)
        {
            return;
        }

        // Four instances of the claw model (0x800590C8), each placed and aimed by the builder every tick.
        var clawMesh = resolved.File.Meshes[resolved.MeshIndex];
        bool? clawDynamicLighting = resolved.File.Version == 6 ? clawMesh.UsesDynamicLighting : null;
        var buckets = new Dictionary<int, (List<ModelVertex> Vertices, List<int> Indices, List<ModelBoneInfluences> Influences)>();
        for (var tentacle = 0; tentacle < PsxSplineAppendageRig.Tentacles; tentacle++)
        {
            var bone = built.Rig.ClawBone(tentacle);
            var placement = Placement(bone, built.Rest[bone - built.Rig.FirstBone]);
            foreach (var face in clawMesh.Faces)
            {
                var (materialIndex, texDims) = PsxSkinnedGeometryWriter.ResolvePsxFaceMaterial(document, face,
                    resolved.TextureProvider, faces.TextureDims, faces.MaterialCache, faces.UntexturedMaterial);
                if (!buckets.TryGetValue(materialIndex, out var bucket))
                {
                    bucket = (new List<ModelVertex>(), new List<int>(), new List<ModelBoneInfluences>());
                    buckets[materialIndex] = bucket;
                }

                PsxSkinnedGeometryWriter.AddPsxSkinnedFace(faces.EngineLight, faces.WibbleSineGate, bucket.Vertices,
                    bucket.Indices, bucket.Influences, resolved.File, resolved.ObjectIndex, resolved.MeshIndex,
                    clawMesh, face, texDims, clawDynamicLighting, placement);
            }
        }

        foreach (var (materialIndex, bucket) in buckets)
        {
            ModelDocumentGeometryAdapter.AddPrimitive(mesh, $"mat_{materialIndex:D3}_claw", materialIndex,
                bucket.Vertices, bucket.Indices, Skin(skeletonIndex, bucket.Influences));
        }
    }

    /// <summary>Emits Scorpion's tail with the figure's own material treatment.</summary>
    /// <param name="document">The document receiving materials and textures.</param>
    /// <param name="mesh">The character's combined mesh.</param>
    /// <param name="skeletonIndex">The character skeleton.</param>
    /// <param name="built">The added joints.</param>
    /// <param name="textureProvider">The character's own textures, which hold the tail's image.</param>
    /// <param name="textureDims">The character's texture sizes.</param>
    /// <param name="materialCache">The character's materials.</param>
    internal static void AppendTail(ModelDocument document, ModelMesh mesh, int skeletonIndex, Built built,
        MeshChecksumTextureResolver? textureProvider, Dictionary<uint, (int Width, int Height)> textureDims,
        Dictionary<(uint Hash, bool SemiTransparent, bool DoubleSided, int BlendRate), int> materialCache)
    {
        var material = PsxGeometryHelpers.GetOrCreatePsxMaterial(document, PsxScorpionTailBuilder.TextureHash,
            false, false, 0, textureProvider, textureDims, materialCache);
        var texture = textureDims.TryGetValue(PsxScorpionTailBuilder.TextureHash, out var dims)
            ? dims
            : (Width: 256, Height: 256);
        var (vertices, indices, influences) = (new List<ModelVertex>(), new List<int>(), new List<ModelBoneInfluences>());
        PsxScorpionTailBuilder.Append(built.Rig, built.Rest, built.RestWorlds, texture, vertices, indices, influences);
        ModelDocumentGeometryAdapter.AddPrimitive(mesh, $"mat_{material:D3}_tail", material, vertices, indices,
            Skin(skeletonIndex, influences))?.NativeMetadata.Add(new PsxScorpionTailMetadata());
    }

    /// <summary>
    ///     The claw's placement in the game's axes for the skinned writer's face emitter: model point v goes to the
    ///     frame's origin plus M v, M being the frame's rotation seen in the game's axes, on the claw's joint.
    /// </summary>
    private static PsxSplineTipPlacement Placement(int bone, PsxSplineAppendageFrames.Frame frame)
    {
        return new PsxSplineTipPlacement(
            bone,
            PsxMeshSemantics.ToGltfPosition(frame.Position),
            -PsxMeshSemantics.ToGltfPosition(frame.Turn(Vector3.UnitZ)),
            PsxMeshSemantics.ToGltfPosition(frame.Turn(Vector3.UnitX)),
            -PsxMeshSemantics.ToGltfPosition(frame.Turn(Vector3.UnitY)),
            1);
    }

    private static ModelSkinBinding Skin(int skeletonIndex, List<ModelBoneInfluences> influences)
    {
        return new ModelSkinBinding { SkeletonIndex = skeletonIndex, Influences = influences.ToArray() };
    }

    /// <summary>The added joints, their rest frames and the rest worlds of the file's own bones.</summary>
    /// <param name="Rig">The planned joints.</param>
    /// <param name="Rest">The rest frame of every added joint.</param>
    /// <param name="RestWorlds">The rest world transform of each of the file's own bones.</param>
    internal sealed record Built(
        PsxSplineAppendageRig Rig,
        PsxSplineAppendageFrames.Frame[] Rest,
        Matrix4x4[] RestWorlds);

    /// <summary>What the claw faces need from the skinned writer.</summary>
    /// <param name="TextureDims">The claw file's texture sizes, kept apart from the character's.</param>
    /// <param name="MaterialCache">The claw file's materials, kept apart from the character's.</param>
    /// <param name="UntexturedMaterial">The document's untextured material.</param>
    /// <param name="EngineLight">The named light preset, or null.</param>
    /// <param name="WibbleSineGate">The build's wibble gate, or null.</param>
    internal sealed record FaceSink(
        Dictionary<uint, (int Width, int Height)> TextureDims,
        Dictionary<(uint Hash, bool SemiTransparent, bool DoubleSided, int BlendRate), int> MaterialCache,
        int UntexturedMaterial,
        PsxEngineLight? EngineLight,
        int? WibbleSineGate);
}
