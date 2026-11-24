using System.Numerics;
using Slfx77.Multitool.Core.Models;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Groups consecutive draws using the same bind palette while all costume parts animate on one hierarchy.</summary>
internal sealed class DffPs2SkinMeshes
{
    private readonly List<Matrix4x4[]> _alternateBinds = [];
    private readonly List<(int Skin, List<ScenePrimitive> Primitives)> _runs = [];

    internal void Add(ScenePrimitive primitive, Matrix4x4[]? inverseBind)
    {
        var skin = 0;
        if (inverseBind != null)
        {
            var index = _alternateBinds.FindIndex(bind => bind.AsSpan().SequenceEqual(inverseBind));
            if (index < 0)
            {
                index = _alternateBinds.Count;
                _alternateBinds.Add(inverseBind);
            }
            skin = index + 1;
        }
        if (_runs.Count == 0 || _runs[^1].Skin != skin)
        {
            _runs.Add((skin, []));
        }
        _runs[^1].Primitives.Add(primitive);
    }

    internal (SceneMesh[] Meshes, SceneNode[] Nodes, SceneDefinition[] Scenes, SceneSkin[] Skins) Build(
        ModelDocument document, CancellationToken token)
    {
        var meshes = new SceneMesh[_runs.Count];
        var meshNodes = new SceneNode[_runs.Count];
        for (var index = 0; index < _runs.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var name = index == 0 ? document.Meshes[0].Name : $"{document.Meshes[0].Name}_{index}";
            meshes[index] = new SceneMesh(name, _runs[index].Primitives);
            meshNodes[index] = new SceneNode(name, document.Nodes[0].Transform, meshIndex: index, skinIndex: _runs[index].Skin);
        }
        // Admission has established that node zero is the only original node. Its draw runs replace it in order.
        var meshScenes = NeutralSceneCopy.Scenes(document)
            .Select(scene => new SceneDefinition(scene.Name, scene.RootNodeIndices.SelectMany(_ => Enumerable.Range(0, meshes.Length))))
            .ToArray();
        var (nodes, scenes, canonical) = DffSkinnedSceneAdapter.CreateHierarchy(document, meshNodes, meshScenes, token);
        var actor = canonical[0];
        var skins = new List<SceneSkin> { actor };
        foreach (var bind in _alternateBinds)
        {
            skins.Add(new SceneSkin($"{actor.Name}_{skins.Count}", actor.JointNodeIndices, bind, actor.SkeletonRootNodeIndex));
        }
        return (meshes, nodes, scenes, skins.ToArray());
    }

    internal static bool SharesActorJoints(SharedDocument scene)
    {
        if (scene.Skins.Count == 1) return true;
        if (scene.Skins.Count == 0 || !DffPs2SkinSceneAdapter.UsesNativeRoute(scene)) return false;
        var actor = scene.Skins[0];
        return scene.Skins.Skip(1).All(skin => skin.SkeletonRootNodeIndex == actor.SkeletonRootNodeIndex &&
            skin.JointNodeIndices.SequenceEqual(actor.JointNodeIndices));
    }
}
