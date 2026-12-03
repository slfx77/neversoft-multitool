// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Collision;

/// <summary>Outward triangle winding for rings between two poles.</summary>
internal static class HavokCollisionRingMesh
{
    internal const int Segments = 32;

    internal static int[] CreateIndices(int rings)
    {
        var indices = new int[rings * Segments * 6];
        var index = 0;
        var bottom = rings * Segments + 1;
        var last = (rings - 1) * Segments + 1;
        for (var segment = 0; segment < Segments; segment++)
        {
            var next = (segment + 1) % Segments;
            AddTriangle(0, next + 1, segment + 1);
            for (var ring = 0; ring < rings - 1; ring++)
            {
                var start = ring * Segments + 1;
                AddTriangle(start + segment, start + next, start + segment + Segments);
                AddTriangle(start + next, start + next + Segments, start + segment + Segments);
            }
            AddTriangle(bottom, last + segment, last + next);
        }
        return indices;

        void AddTriangle(int a, int b, int c)
        {
            indices[index++] = a;
            indices[index++] = b;
            indices[index++] = c;
        }
    }
}
