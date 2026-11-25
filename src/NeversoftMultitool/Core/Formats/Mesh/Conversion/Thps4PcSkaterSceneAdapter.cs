// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using Slfx77.Multitool.Core.Models;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Prepares the roster skater, selected board artwork and shop idle for native scene inspection.</summary>
internal static class Thps4PcSkaterSceneAdapter
{
    private const string SourceFormat = "THPS4 Windows skater";
    internal const int JointCount = 50;

    internal static bool UsesNativeRoute(SharedDocument scene) => scene.SourceFormat == SourceFormat;

    /// <summary>Snapshots the assembled model directly, retaining its draw order, textures and shared joint palette.</summary>
    internal static bool TryAdapt(ModelDocument document, string sourceIdentity, [NotNullWhen(true)] out SharedDocument? scene,
        out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        token.ThrowIfCancellationRequested();
        scene = null;
        var metadata = document.NativeMetadata.OfType<Thps4PcSkaterMetadata>().SingleOrDefault();
        if (metadata == null || document.Skeletons is not [{ Bones.Count: JointCount }] ||
            document.Meshes.Count == 0 || document.Nodes.Count == 0 ||
            document.Animations is not [var idle] || idle.Name != metadata.IdleName ||
            !float.IsFinite(metadata.IdleDurationSeconds) || metadata.IdleDurationSeconds <= 0 ||
            idle.MorphChannel != null || idle.NativePspPose != null || idle.Channels.Count == 0 ||
            idle.Channels.Any(channel => channel.SkeletonIndex != 0 || (uint)channel.BoneIndex >= JointCount ||
                channel.Interpolation != ModelAnimationInterpolation.Linear))
        {
            reason = "A THPS4 Windows roster skater with its 50-joint rig and selected shop idle is required.";
            return false;
        }

        var inverseBinds = document.Meshes.SelectMany(mesh => mesh.Primitives).FirstOrDefault()?.Skin?.InverseBindMatrices;
        if (inverseBinds is { Length: not JointCount })
        {
            reason = "The THPS4 Windows body shape requires an inverse bind for each source joint.";
            return false;
        }
        var meshes = new List<SceneMesh>(document.Meshes.Count);
        foreach (var mesh in document.Meshes)
        {
            var draws = new List<ScenePrimitive>(mesh.Primitives.Count);
            foreach (var primitive in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                if (primitive.Topology != ModelPrimitiveTopology.Triangles || primitive.MorphTargets is { Count: > 0 } ||
                    (uint)primitive.MaterialIndex >= (uint)document.Materials.Count ||
                    primitive.Skin is not { SkeletonIndex: 0 } skin ||
                    !(ReferenceEquals(skin.InverseBindMatrices, inverseBinds) ||
                      skin.InverseBindMatrices != null && inverseBinds != null && skin.InverseBindMatrices.AsSpan().SequenceEqual(inverseBinds)) ||
                    skin.Influences.Length != primitive.Vertices.Length)
                {
                    reason = "A THPS4 character draw does not reference its roster material and shared skin.";
                    return false;
                }
                draws.Add(new ScenePrimitive(primitive.Name, NeutralSceneCopy.Vertices(primitive, draws.Count, null, token),
                    primitive.Indices, primitive.MaterialIndex,
                    additionalTextureCoordinates: primitive.SecondaryTexCoords is { } uv1
                        ? [new SceneTextureCoordinates(uv1, token)] : null,
                    skinInfluences: DffSkinnedSceneAdapter.CopyInfluences(skin, token)));
            }
            meshes.Add(new SceneMesh(mesh.Name, draws));
        }

        var (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(document, true, token);
        var materials = new List<SceneMaterial>(document.Materials.Count);
        foreach (var material in document.Materials)
        {
            token.ThrowIfCancellationRequested();
            SceneTextureBinding? texture = material.TextureIndex is { } index ? new SceneTextureBinding(index, index) : null;
            // The gallery lights the original textures and vertex normals from the camera side.
            // Prepared texture layers and alpha are shared with the other model-document consumers.
            materials.Add(new SceneMaterial(material.Name, material.BaseColor, texture, NeutralSceneCopy.Alpha(material.AlphaMode),
                material.AlphaCutoff, material.DoubleSided, unlit: false));
        }

        var meshNodes = document.Nodes.Select(node => new SceneNode(node.Name, node.Transform, node.ChildNodeIndices,
            node.MeshIndex)).ToArray();
        var (nodes, scenes, skins) = DffSkinnedSceneAdapter.CreateHierarchy(document, meshNodes,
            NeutralSceneCopy.Scenes(document), token);
        if (inverseBinds != null)
        {
            var rig = skins[0];
            skins[0] = new SceneSkin(rig.Name, rig.JointNodeIndices, inverseBinds, rig.SkeletonRootNodeIndex);
        }
        var action = NeutralSceneCopy.BoneAnimation(idle, skins[0].JointNodeIndices[0], metadata.IdleDurationSeconds, token);
        var result = new SharedDocument(SourceFormat, document.Name, scenes, nodes, meshes, materials, images, samplers,
            skins: skins, animations: [action], sourceIdentity: sourceIdentity);
        SceneValidation.Validate(result, token);
        scene = result;
        reason = null;
        return true;
    }
}
