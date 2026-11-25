// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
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
        if (metadata == null || document.Skeletons is not ([{ Bones.Count: JointCount }] or
                [{ Bones.Count: JointCount }, { Bones.Count: 2 }]) ||
            document.Meshes.Count == 0 || document.Nodes.Count == 0 ||
            document.Animations is not [var idle] || idle.Name != metadata.IdleName ||
            !float.IsFinite(metadata.IdleDurationSeconds) || metadata.IdleDurationSeconds <= 0 ||
            idle.MorphChannel != null || idle.NativePspPose != null || idle.Channels.Count == 0 ||
            idle.Channels.Any(channel => (uint)channel.SkeletonIndex >= (uint)document.Skeletons.Count ||
                (uint)channel.BoneIndex >= (uint)document.Skeletons[channel.SkeletonIndex].Bones.Count ||
                channel.Interpolation != ModelAnimationInterpolation.Linear) ||
            idle.Channels.Select(channel => channel.SkeletonIndex).Distinct().Count() != document.Skeletons.Count)
        {
            reason = "A THPS4 Windows roster skater with its 50-joint rig and selected shop idle is required.";
            return false;
        }

        var rigBinds = new Dictionary<int, Matrix4x4[]?>();
        var meshRigs = new int[document.Meshes.Count];
        var meshes = new List<SceneMesh>(document.Meshes.Count);
        foreach (var mesh in document.Meshes)
        {
            if (mesh.Primitives.FirstOrDefault()?.Skin is not { } firstSkin ||
                (uint)firstSkin.SkeletonIndex >= (uint)document.Skeletons.Count)
            {
                reason = "A THPS4 shop mesh requires a source rig.";
                return false;
            }

            var rig = firstSkin.SkeletonIndex;
            meshRigs[meshes.Count] = rig;
            var bind = firstSkin.InverseBindMatrices;
            if (bind != null && bind.Length != document.Skeletons[rig].Bones.Count ||
                rigBinds.TryGetValue(rig, out var previous) && !SameBind(previous, bind))
            {
                reason = "The THPS4 shop mesh has incompatible inverse binds for its source rig.";
                return false;
            }
            rigBinds.TryAdd(rig, bind);
            var draws = new List<ScenePrimitive>(mesh.Primitives.Count);
            foreach (var primitive in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                if (primitive.Topology != ModelPrimitiveTopology.Triangles || primitive.MorphTargets is { Count: > 0 } ||
                    (uint)primitive.MaterialIndex >= (uint)document.Materials.Count ||
                    primitive.Skin is not { } skin || skin.SkeletonIndex != rig || !SameBind(skin.InverseBindMatrices, bind) ||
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

        var meshNodes = new SceneNode[document.Nodes.Count];
        for (var i = 0; i < meshNodes.Length; i++)
        {
            var node = document.Nodes[i];
            if (node.MeshIndex is { } index && (uint)index >= (uint)meshRigs.Length)
            {
                reason = "A THPS4 shop node references a missing mesh.";
                return false;
            }

            meshNodes[i] = new SceneNode(node.Name, node.Transform, node.ChildNodeIndices, node.MeshIndex,
                skinIndex: node.MeshIndex is { } mesh ? meshRigs[mesh] : null);
        }
        var (nodes, scenes, skins) = DffSkinnedSceneAdapter.CreateHierarchy(document, meshNodes,
            NeutralSceneCopy.Scenes(document), token);
        foreach (var (index, overrides) in rigBinds)
        {
            if (overrides != null)
            {
                var rig = skins[index];
                skins[index] = new SceneSkin(rig.Name, rig.JointNodeIndices, overrides, rig.SkeletonRootNodeIndex);
            }
        }
        var firstJoints = skins.Select(rig => rig.JointNodeIndices[0]).ToArray();
        var action = NeutralSceneCopy.BoneAnimation(idle, firstJoints, metadata.IdleDurationSeconds, token);
        var result = new SharedDocument(SourceFormat, document.Name, scenes, nodes, meshes, materials, images, samplers,
            skins: skins, animations: [action], sourceIdentity: sourceIdentity);
        SceneValidation.Validate(result, token);
        scene = result;
        reason = null;
        return true;
    }

    private static bool SameBind(Matrix4x4[]? left, Matrix4x4[]? right) =>
        ReferenceEquals(left, right) || left != null && right != null && left.AsSpan().SequenceEqual(right);
}
