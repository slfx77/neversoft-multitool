// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>Copies objects of the editor's scene into the scene of a park.</summary>
/// <remarks>
///     A mesh of the editor stays one mesh in the park, with the triangles of every copy, so that a park of two thousand
///     parts has no more meshes than the editor.
/// </remarks>
internal sealed class ThugParkScene
{
    private readonly Dictionary<uint, List<Mesh>> _objects = [];
    private readonly List<Mesh> _meshes = [];

    /// <summary>Starts an empty park.</summary>
    /// <param name="editor">The editor's scene.</param>
    internal ThugParkScene(Ps2GeomScene editor)
    {
        foreach (var leaf in editor.Leaves)
        {
            var mesh = new Mesh(leaf);
            _meshes.Add(mesh);
            if (!_objects.TryGetValue(leaf.SceneObject, out var meshes))
            {
                _objects.Add(leaf.SceneObject, meshes = []);
            }

            meshes.Add(mesh);
        }
    }

    /// <summary>The vertices of an object, mesh after mesh in the order of the file. Empty when there is no such object.</summary>
    internal Vector3[] Model(uint sceneObject) =>
        [.. _objects.GetValueOrDefault(sceneObject, []).SelectMany(mesh => mesh.Source.Vertices).Select(vertex => vertex.Position)];

    /// <summary>Sets an object into the park.</summary>
    internal void Add(ThugParkPart part)
    {
        foreach (var mesh in _objects.GetValueOrDefault(part.SceneObject, []))
        {
            mesh.Add((vertex, _) => part.ToPark(vertex.Position), normal => ThugParkPart.Turn(normal, part.Rotation));
        }
    }

    /// <summary>Sets an object into the park with other places for its vertices.</summary>
    /// <param name="sceneObject">The object.</param>
    /// <param name="vertices">A place in the park for each vertex of <see cref="Model" />.</param>
    internal void Add(uint sceneObject, IReadOnlyList<Vector3> vertices)
    {
        var first = 0;
        foreach (var mesh in _objects.GetValueOrDefault(sceneObject, []))
        {
            var start = first;
            mesh.Add((_, index) => vertices[start + index], static normal => normal);
            first += mesh.Source.Vertices.Length;
        }
    }

    /// <summary>The scene of the park.</summary>
    internal Ps2GeomScene Build() => new() { Leaves = [.. _meshes.Where(mesh => !mesh.IsEmpty).Select(mesh => mesh.Build())] };

    private sealed class Mesh(Ps2GeomLeaf source)
    {
        private readonly List<Ps2Vertex> _vertices = [];
        private readonly List<int> _starts = [];

        internal Ps2GeomLeaf Source => source;

        internal bool IsEmpty => _vertices.Count == 0;

        internal void Add(Func<Ps2Vertex, int, Vector3> place, Func<Vector3, Vector3> turn)
        {
            // Which way round a strip's triangles face depends on whether their place in it is odd.
            if ((_vertices.Count & 1) != 0)
            {
                _vertices.Add(Moved(_vertices[^1], _vertices[^1].Position, _vertices[^1].Normal, true));
            }

            var first = _vertices.Count;
            _starts.AddRange(source.SourceBatchStarts.Length == 0 ? [first] : source.SourceBatchStarts.Select(start => first + start));
            for (var index = 0; index < source.Vertices.Length; index++)
            {
                // The first two vertices of a copy must not make triangles with the copy before it.
                var vertex = source.Vertices[index];
                _vertices.Add(Moved(vertex, place(vertex, index), turn(vertex.Normal), vertex.IsStripRestart || index < 2));
            }
        }

        internal Ps2GeomLeaf Build() => source.WithGeometry([.. _vertices], [.. _starts]);

        private static Ps2Vertex Moved(Ps2Vertex vertex, Vector3 position, Vector3 normal, bool isRestart) =>
            new(position, normal, vertex.R, vertex.G, vertex.B, vertex.A, vertex.U, vertex.V, vertex.HasNormal, vertex.HasColor,
                vertex.HasUV, isRestart)
            {
                SourcePositionW = vertex.SourcePositionW
            };
    }
}
