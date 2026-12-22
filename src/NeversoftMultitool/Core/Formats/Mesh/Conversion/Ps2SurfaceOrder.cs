// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Lists the triangles of surfaces that have the same shape in one order, so that a corner has the same number in each.</summary>
internal static class Ps2SurfaceOrder
{
    private const float SamePlace = 0.01f;

    /// <summary>Whether two surfaces list the same corners in the same order.</summary>
    /// <param name="first">One surface.</param>
    /// <param name="second">The other.</param>
    internal static bool IsSame(Ps2GeomLeaf first, Ps2GeomLeaf second) =>
        first.Vertices.Length == second.Vertices.Length &&
        first.Vertices.Zip(second.Vertices).All(static pair => IsSame(pair.First, pair.Second));

    /// <summary>Lists the triangles of some surfaces as the first one does. Its corners are repeated, as two triangles may need others below them.</summary>
    /// <param name="top">The first surface.</param>
    /// <param name="below">The others.</param>
    /// <returns>All surfaces in the new order, without those that lack one of the triangles.</returns>
    internal static (Ps2GeomLeaf Top, List<Ps2GeomLeaf> Below) Align(Ps2GeomLeaf top, IEnumerable<Ps2GeomLeaf> below)
    {
        var triangles = Triangles(top);
        return (List(top, triangles, triangles), [.. below.Select(other => Match(top, triangles, other) is { } found ? List(other, triangles, found) : null)
            .OfType<Ps2GeomLeaf>()]);
    }

    private static List<(int A, int B, int C)> Triangles(Ps2GeomLeaf surface)
    {
        var corners = surface.Vertices;
        return
        [
            .. Enumerable.Range(0, corners.Length).Skip(2)
                .Where(i => !corners[i].IsStripRestart &&
                            !ModelDocumentGeometryAdapter.IsDegenerate(corners[i - 2].Position, corners[i - 1].Position, corners[i].Position))
                .Select(static i => (i - 2, i - 1, i))
        ];
    }

    private static List<(int A, int B, int C)>? Match(Ps2GeomLeaf top, List<(int A, int B, int C)> triangles, Ps2GeomLeaf other)
    {
        var left = Triangles(other);
        var found = new List<(int A, int B, int C)>(triangles.Count);
        foreach (var (a, b, c) in triangles)
        {
            Ps2Vertex pa = top.Vertices[a], pb = top.Vertices[b], pc = top.Vertices[c];
            (int, int, int)? match = null;
            for (var i = 0; i < left.Count && match is null; i++)
            {
                var (x, y, z) = left[i];
                foreach (var (p, q, r) in new[] { (x, y, z), (y, z, x), (z, x, y), (x, z, y), (z, y, x), (y, x, z) })
                {
                    if (IsSame(pa, other.Vertices[p]) && IsSame(pb, other.Vertices[q]) && IsSame(pc, other.Vertices[r]))
                    {
                        match = (p, q, r);
                        left.RemoveAt(i);
                        break;
                    }
                }
            }

            if (match is not { } corners)
            {
                return null;
            }

            found.Add(corners);
        }

        return found;
    }

    /// <summary>Lists triangles one by one. Which way one faces depends on whether its last corner has an even number, so that stays.</summary>
    private static Ps2GeomLeaf List(Ps2GeomLeaf surface, List<(int A, int B, int C)> order, List<(int A, int B, int C)> triangles)
    {
        var corners = new List<Ps2Vertex>(triangles.Count * 4);
        for (var i = 0; i < triangles.Count; i++)
        {
            var (a, b, c) = triangles[i];
            if ((corners.Count + 2 - order[i].C) % 2 != 0)
            {
                corners.Add(surface.Vertices[a] with { IsStripRestart = true });
            }

            corners.Add(surface.Vertices[a] with { IsStripRestart = true });
            corners.Add(surface.Vertices[b] with { IsStripRestart = true });
            corners.Add(surface.Vertices[c]);
        }

        return surface.WithGeometry([.. corners], [0]);
    }

    private static bool IsSame(Ps2Vertex first, Ps2Vertex second) => Vector3.DistanceSquared(first.Position, second.Position) < SamePlace;
}
