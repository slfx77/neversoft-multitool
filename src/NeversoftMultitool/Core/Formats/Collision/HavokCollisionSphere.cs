// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Collision;

/// <summary>The authored sphere and its display-only triangle approximation.</summary>
internal readonly record struct HavokCollisionSphere(Vector3 Center, float Radius)
{
    private const int Rings = 15;

    internal HavokCollisionFile.Surface CreatePreviewSurface()
    {
        const int segments = HavokCollisionRingMesh.Segments;
        var bottom = Rings * segments + 1;
        var vertices = new Vector3[bottom + 1];
        vertices[0] = Center + Vector3.UnitY * Radius;
        vertices[bottom] = Center - Vector3.UnitY * Radius;

        for (var ring = 0; ring < Rings; ring++)
        {
            var (sectionRadius, height) = MathF.SinCos(MathF.PI * (ring + 1) / (Rings + 1));
            for (var segment = 0; segment < segments; segment++)
            {
                var (sin, cos) = MathF.SinCos(MathF.Tau * segment / segments);
                var direction = new Vector3(sectionRadius * cos, height, sectionRadius * sin);
                vertices[ring * segments + segment + 1] = Center + direction * Radius;
            }
        }
        if (vertices.Any(static point => !float.IsFinite(point.X) || !float.IsFinite(point.Y) ||
                                        !float.IsFinite(point.Z)))
        {
            throw new InvalidDataException("The Havok sphere preview contains a nonfinite position.");
        }

        return new HavokCollisionFile.Surface(vertices, HavokCollisionRingMesh.CreateIndices(Rings), Sphere: this);
    }
}
