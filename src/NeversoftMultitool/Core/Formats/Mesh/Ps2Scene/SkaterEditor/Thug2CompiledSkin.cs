// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Cas;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>Finds the source triangles that an Underground 2 sidecar hides.</summary>
/// <remarks>
///     Underground 2 ships a part twice: the source model (<c>.iskin.ps2</c>) and the vertex unit's program for it
///     (<c>.skin.ps2</c>), which has the same triangles in other strips. A sidecar holds file positions in the compiled one. Each
///     position is the output slot that draws one triangle, so the triangle's three corners name it in the source model as well.
/// </remarks>
internal static class Thug2CompiledSkin
{
    /// <summary>Rewrites a sidecar so that its records count the vertices of the source model.</summary>
    /// <param name="sidecar">The sidecar as the game stores it.</param>
    /// <param name="compiled">The compiled model beside it.</param>
    /// <param name="source">The source model beside it.</param>
    /// <exception cref="InvalidDataException">The three files do not belong together.</exception>
    internal static CasPolyRemovalDocument Renumber(CasPolyRemovalDocument sidecar, ReadOnlySpan<byte> compiled, ParsedPs2Scene source)
    {
        ArgumentNullException.ThrowIfNull(sidecar);
        ArgumentNullException.ThrowIfNull(source);
        if (sidecar.Entries.Length == 0)
        {
            return sidecar;
        }

        var meshes = source.MeshGroups.SelectMany(static group => group.Meshes).ToArray();
        var programs = Thug2CompiledMesh.Find(compiled, meshes.Length);
        var corners = new Dictionary<int, int[]>();
        var first = 0;
        for (var i = 0; i < meshes.Length; i++)
        {
            var drawn = new Dictionary<Triangle, Queue<int>>();
            var vertices = meshes[i].Vertices;
            for (var corner = 2; corner < vertices.Length; corner++)
            {
                if (!vertices[corner].IsStripRestart)
                {
                    var triangle = Triangle.Of(Whole(vertices[corner - 2].Position), Whole(vertices[corner - 1].Position),
                        Whole(vertices[corner].Position));
                    (drawn.TryGetValue(triangle, out var same) ? same : drawn[triangle] = new Queue<int>()).Enqueue(first + corner);
                }
            }

            foreach (var slots in Thug2CompiledMesh.Read(compiled, programs[i]).GroupBy(static slot => slot.Triangle))
            {
                if (!drawn.TryGetValue(slots.Key, out var same))
                {
                    throw Foreign();
                }

                // The compiler drops a triangle that is there twice. Its last slot then stands for all that are left.
                var left = slots.Count();
                foreach (var slot in slots)
                {
                    left--;
                    if (left == 0)
                    {
                        corners[slot.Offset] = [.. same];
                    }
                    else
                    {
                        corners[slot.Offset] = same.TryDequeue(out var corner) ? [corner] : [];
                    }
                }
            }

            first += vertices.Length;
        }

        return new CasPolyRemovalDocument
        {
            Platform = sidecar.Platform,
            Version = sidecar.Version,
            RemovalMask = sidecar.RemovalMask,
            SerializedSize = sidecar.SerializedSize,
            SerializedSha256 = sidecar.SerializedSha256,
            Entries =
            [
                .. sidecar.Entries.OfType<CasPs2PolyRemovalEntry>().SelectMany(entry =>
                    corners.TryGetValue(entry.VertexReference, out var found)
                        ? found.Select(corner => new CasPs2PolyRemovalEntry(entry.Mask, corner))
                        : throw Foreign())
            ]
        };
    }

    private static InvalidDataException Foreign() => new("The list of hidden faces does not belong to this part.");

    private static Corner Whole(Vector3 position) => new(Whole(position.X), Whole(position.Y), Whole(position.Z));

    private static int Whole(float value) => (int)MathF.Round(value * 16f);

    /// <summary>A corner in the sixteenths both models store.</summary>
    internal readonly record struct Corner(int X, int Y, int Z) : IComparable<Corner>
    {
        public int CompareTo(Corner other) => (X, Y, Z).CompareTo((other.X, other.Y, other.Z));
    }

    /// <summary>Three corners from the lowest to the highest, so their first order does not matter.</summary>
    internal readonly record struct Triangle(Corner Low, Corner Middle, Corner High)
    {
        internal static Triangle Of(Corner a, Corner b, Corner c)
        {
            if (a.CompareTo(b) > 0)
            {
                (a, b) = (b, a);
            }

            if (b.CompareTo(c) > 0)
            {
                (b, c) = (c, b);
            }

            return a.CompareTo(b) > 0 ? new Triangle(b, a, c) : new Triangle(a, b, c);
        }
    }
}
