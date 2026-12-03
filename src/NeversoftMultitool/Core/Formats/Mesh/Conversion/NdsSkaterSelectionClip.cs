// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Slfx77.Multitool.Core.Models;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>One set of rigid GX vertices, the original matrix palette per frame, and the resulting RGB555 light samples.</summary>
internal sealed class NdsSkaterSelectionClip(int frameCount, string actionName)
{
    private readonly List<Part> _parts = [];
    private readonly List<short[]> _colors = [];
    private readonly HashSet<int> _fragmentToonMeshes = [];

    internal int Frames { get; } = frameCount;
    internal IReadOnlyList<short[]> Colors => _colors;
    internal bool UsesFragmentToon(int mesh) => _fragmentToonMeshes.Contains(mesh);
    internal float[] Times { get; } = Enumerable.Range(0, frameCount)
        .Select(index => index / NdsAnimatedModelWriter.FramesPerSecond).ToArray();

    internal int FrameAt(float time)
    {
        var index = Array.BinarySearch(Times, time);
        return index >= 0 ? index : Math.Max(0, ~index - 1);
    }

    internal int FrameAt(ScenePoseWorkspace pose)
    {
        // A PNG capture publishes its clip as one layer. The viewport can publish a direct clip.
        if (!pose.IsLayeredPose) return FrameAt(pose.SampleTimeSeconds);
        return pose.AnimationLayers switch
        {
            [] => 0,
            [{ ClipIndex: 0, Weight: 1f } layer] => FrameAt(layer.TimeSeconds),
            _ => throw new InvalidOperationException("DS skater lighting requires the original, full-weight selection clip.")
        };
    }

    internal void AddPart(string prefix, NdsAnimatedDrawing drawing, NdsAnimationFile clip,
        NdsGxLight[] lights, NdsGxDirectionMatrix basis, NdsGxInterpreter first, CancellationToken token)
    {
        var keys = first.UsedMatrices.Keys.Order().ToArray();
        var matrices = keys.Select(_ => new Matrix4x4[Frames]).ToArray();
        var groups = first.Groups.Where(group => group.Indices.Count > 0).ToArray();
        var colors = groups.Select(group => new short[checked(group.Vertices.Count * Frames)]).ToArray();
        var toonMeshes = groups.Select(group => (group.Material.PolygonAttr >> 4 & 3) == 2).ToArray();
        var crossesBand = new bool[groups.Length];
        for (var frame = 0; frame < Frames; frame++)
        {
            token.ThrowIfCancellationRequested();
            var pose = frame == 0 ? first : drawing.ReadPose(clip, frame,
                new NdsGxPlacedLighting(lights, basis));
            for (var joint = 0; joint < keys.Length; joint++)
                matrices[joint][frame] = NdsAnimatedModelWriter.Convert(pose.UsedMatrices[keys[joint]]);
            var visible = pose.Groups.Where(group => group.Indices.Count > 0).ToArray();
            if (visible.Length != groups.Length) throw new InvalidDataException("The DS selection changed its draw groups.");
            for (var mesh = 0; mesh < groups.Length; mesh++)
            {
                var draw = visible[mesh];
                var reference = groups[mesh];
                if (draw.UsesUnresolvedVertexState || draw.Material != reference.Material ||
                    draw.Vertices.Count != reference.Vertices.Count || !draw.Indices.SequenceEqual(reference.Indices))
                    throw new InvalidDataException("The DS selection changed its vertex or material domain.");
                var target = colors[mesh].AsSpan(frame * draw.Vertices.Count, draw.Vertices.Count);
                for (var i = 0; i < draw.Vertices.Count; i++)
                {
                    var vertex = draw.Vertices[i];
                    var original = reference.Vertices[i];
                    if (vertex.Matrix != original.Matrix || vertex.LocalPosition != original.LocalPosition ||
                        vertex.TexCoord != original.TexCoord)
                        throw new InvalidDataException("The DS selection changed its joint-local geometry.");
                    target[i] = Pack(vertex.Color);
                }
                if (toonMeshes[mesh] && !crossesBand[mesh])
                    crossesBand[mesh] = CrossesToonBand(target, draw.Indices);
            }
        }
        for (var mesh = 0; mesh < groups.Length; mesh++)
        {
            if (!toonMeshes[mesh]) continue;
            if (crossesBand[mesh])
                _fragmentToonMeshes.Add(_colors.Count + mesh);
            else
                ApplyDeckToon(colors[mesh]);
        }
        _parts.Add(new Part(prefix, keys, matrices, groups));
        _colors.AddRange(colors);
    }

    internal SharedDocument CreateScene(SharedDocument opening, NdsSkaterNativeSource native, CancellationToken token)
    {
        var meshes = new List<SceneMesh>();
        var nodes = new List<SceneNode> { new(opening.Name, Matrix4x4.Identity) };
        var skins = new List<SceneSkin>();
        var tracks = new List<SceneMatrixTrack>();
        foreach (var part in _parts)
        {
            var firstJoint = nodes.Count;
            for (var joint = 0; joint < part.Keys.Length; joint++)
            {
                nodes.Add(new SceneNode(part.Prefix + "matrix_" + part.Keys[joint], part.Matrices[joint][0]));
                tracks.Add(new SceneMatrixTrack(firstJoint + joint, Times, part.Matrices[joint], SceneMatrixInterpolation.PreviousKey));
            }
            // Joint-local input is the exact GX coordinate before its current position matrix.
            var skin = skins.Count;
            skins.Add(new SceneSkin(part.Prefix + "skeleton", Enumerable.Range(firstJoint, part.Keys.Length),
                Enumerable.Repeat(Matrix4x4.Identity, part.Keys.Length), skeletonRootNodeIndex: 0));
            for (var group = 0; group < part.Groups.Length; group++)
            {
                token.ThrowIfCancellationRequested();
                var draw = part.Groups[group];
                var mesh = meshes.Count;
                var openingMesh = opening.Meshes[mesh];
                var material = openingMesh.Primitives.Single().MaterialIndex!.Value;
                var state = native.Surfaces[material].Material;
                var scale = NdsGeometryWriter.TexCoordScale(state);
                var vertices = draw.Vertices.Select(vertex =>
                    {
                        var local = NdsGeometryWriter.Convert(vertex with { Position = vertex.LocalPosition }, scale);
                        return new SceneVertex(local.Position, local.Normal, local.Color, local.TexCoord);
                    }).ToArray();
                var influences = new SceneSkinInfluences(1, draw.Vertices.Select(vertex => Array.BinarySearch(part.Keys, vertex.Matrix)),
                    Enumerable.Repeat(1f, vertices.Length));
                var indices = draw.Indices.ToArray();
                if ((state.PolygonAttr >> 6 & 3) == 1)
                    for (var i = 0; i < indices.Length; i += 3)
                        (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
                if ((state.PolygonAttr >> 4 & 3) == 2 && !UsesFragmentToon(mesh))
                    for (var i = 0; i < vertices.Length; i++)
                        vertices[i] = vertices[i] with { Color = new Vector4(new Vector3((_colors[mesh][i] & 31) / 31f), 1f) };
                var primitive = new ScenePrimitive(openingMesh.Name, vertices, indices, material, skinInfluences: influences);
                meshes.Add(new SceneMesh(openingMesh.Name, [primitive]));
                nodes.Add(new SceneNode(openingMesh.Name, Matrix4x4.Identity, meshIndex: mesh, skinIndex: skin));
            }
        }
        var animation = new SceneAnimation(actionName, [], durationSeconds: Times[^1], matrixTracks: tracks);
        nodes[0] = new SceneNode(opening.Name, Matrix4x4.Identity, Enumerable.Range(1, nodes.Count - 1));
        var scene = new SharedDocument(opening.SourceFormat, opening.Name, [new SceneDefinition(opening.Name, [0])],
            nodes, meshes, opening.Materials, opening.Images, opening.Samplers,
            [animation], skins: skins, sourceIdentity: opening.SourceIdentity);
        SceneValidation.ValidateStructure(scene, token);
        return scene;
    }

    private static short Pack(Vector4 rgb) => (short)((int)MathF.Round(rgb.X * 31) |
        (int)MathF.Round(rgb.Y * 31) << 5 | (int)MathF.Round(rgb.Z * 31) << 10);

    private static bool CrossesToonBand(ReadOnlySpan<short> colors, IReadOnlyList<int> indices)
    {
        for (var i = 0; i < indices.Count; i += 3)
        {
            var shade = Toon(colors[indices[i]]);
            if (Toon(colors[indices[i + 1]]) != shade || Toon(colors[indices[i + 2]]) != shade)
                return true;
        }
        return false;
    }

    private static void ApplyDeckToon(Span<short> colors)
    {
        // A per-vertex lookup is equivalent only when every triangle stays inside a single band.
        for (var i = 0; i < colors.Length; i++) colors[i] = (short)(Toon(colors[i]) * 1057);
    }

    private static int Toon(short color) => NdsStaticSceneAdapter.SelectionToonShade(color & 31);
    private sealed record Part(string Prefix, int[] Keys, Matrix4x4[][] Matrices, NdsGeometryGroup[] Groups);
}
