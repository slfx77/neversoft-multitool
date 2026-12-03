// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Qb;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Places the assembled Wii replay actor directly through Shared's pose evaluator.</summary>
internal sealed class DhjWiiGhostScene
{
    private readonly ScenePoseEvaluator _evaluator;
    private readonly ScenePoseWorkspace _workspace;
    private readonly IReadOnlyList<DhjWiiGhostPoseSample> _updates;

    internal DhjWiiGhostScene(DhjWiiGhostModel model, IReadOnlyList<DhjWiiGhostPoseSample> updates,
        CancellationToken token, (DhjWiiGhostRig Rig, IReadOnlyList<DhjWiiGhostFrameSample> Frames)? animation = null)
    {
        _updates = updates;
        var scene = Build(model.Document, updates, animation, token);
        _evaluator = new ScenePoseEvaluator(scene, token);
        _workspace = _evaluator.CreateWorkspace(scene.DefaultSceneIndex, token);
    }

    /// <summary>Returns the indexed body and board bounds in replay world coordinates.</summary>
    internal Bounds3 MeasureBounds(int updateIndex, CancellationToken token)
        => ScenePoseBounds.Measure(SamplePose(updateIndex, token), token)
           ?? throw new InvalidDataException("The selected ghost has no posed geometry.");

    /// <summary>Publishes the posed body and board until the next update replaces the workspace.</summary>
    internal ScenePoseWorkspace SamplePose(int updateIndex, CancellationToken token)
    {
        var update = _updates[updateIndex];
        _evaluator.EvaluateClip(_workspace, 0, updateIndex, update.TimeSeconds, token);
        return _workspace;
    }

    private static SharedDocument Build(ModelDocument document, IReadOnlyList<DhjWiiGhostPoseSample> updates,
        (DhjWiiGhostRig Rig, IReadOnlyList<DhjWiiGhostFrameSample> Frames)? animation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (document.Skeletons.Count != 1 || updates.Count == 0)
        {
            throw new InvalidDataException("A replay pose requires one actor rig and at least one original update.");
        }

        var meshNodes = document.Nodes.Select(static node => new SceneNode(node.Name, node.Transform,
            node.ChildNodeIndices, node.MeshIndex, skinIndex: node.MeshIndex.HasValue ? 0 : null)).ToArray();
        var (nodes, scenes, skins) = DffSkinnedSceneAdapter.CreateHierarchy(document, meshNodes,
            NeutralSceneCopy.Scenes(document), token);
        if (scenes is not [var actor])
        {
            throw new InvalidDataException("The replay requires one assembled actor scene.");
        }
        var placement = new SceneNode("replay_placement", Matrix4x4.Identity,
            children: actor.RootNodeIndices);
        var root = new SceneDefinition(document.Name, [nodes.Length]);
        // Each key is one requested simulation update. The separate presentation clock retains
        // the caller's elapsed seconds even when consecutive updates use exactly the same time.
        var ordinals = Enumerable.Range(0, updates.Count).Select(static i => (float)i).ToArray();
        var movement = new SceneMatrixTrack(nodes.Length, ordinals,
            updates.Select(static update => update.Transform), SceneMatrixInterpolation.PreviousKey);
        var tracks = new List<SceneMatrixTrack> { movement };
        if (animation is { } replay)
        {
            tracks.AddRange(DhjWiiGhostSkeletalPose.CreateTracks(replay.Rig, skins[0], nodes, ordinals, replay.Frames, token));
        }
        var playback = new SceneAnimation("Ghost replay", [], matrixTracks: tracks);

        var (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(document, true, token);
        var materials = document.Materials.Select(static material => new SceneMaterial(material.Name,
            material.BaseColor, material.TextureIndex is { } texture ? new SceneTextureBinding(texture, texture) : null,
            NeutralSceneCopy.Alpha(material.AlphaMode), material.AlphaCutoff, material.DoubleSided)).ToArray();
        return new SharedDocument("Downhill Jam Wii ghost", document.Name, [root], [.. nodes, placement],
            CopyMeshes(document, token), materials, images, samplers, animations: [playback], skins: skins);
    }

    private static IEnumerable<SceneMesh> CopyMeshes(ModelDocument document, CancellationToken token)
    {
        foreach (var mesh in document.Meshes)
        {
            var draws = new List<ScenePrimitive>(mesh.Primitives.Count);
            foreach (var primitive in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                if (primitive.Skin is not { SkeletonIndex: 0, InverseBindMatrices: null } skin
                    || primitive.Topology != ModelPrimitiveTopology.Triangles)
                {
                    throw new InvalidDataException("The ghost's draws must use their single original GX skin.");
                }
                draws.Add(new ScenePrimitive(primitive.Name, NeutralSceneCopy.Vertices(primitive, draws.Count, null, token),
                    primitive.Indices, primitive.MaterialIndex,
                    additionalTextureCoordinates: primitive.SecondaryTexCoords is { } uv1
                        ? [new SceneTextureCoordinates(uv1, token)] : null,
                    skinInfluences: DffSkinnedSceneAdapter.CopyInfluences(skin, token)));
            }
            yield return new SceneMesh(mesh.Name, draws);
        }
    }
}
