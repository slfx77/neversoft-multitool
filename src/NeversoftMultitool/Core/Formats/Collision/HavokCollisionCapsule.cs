// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Collision;

/// <summary>The authored capsule end centers and radius in collision coordinates.</summary>
internal readonly record struct HavokCollisionCapsule(Vector3 Start, Vector3 End, float Radius)
{
    private const int HalfRings = 8;

    internal static HavokCollisionCapsule? TryReadWrapped(HavokCollisionPackfile pack,
        int wrapper, HavokCollisionFile.ShapeTransform owner)
    {
        var radius = HavokCollisionFile.ReadConvexRadius(pack, wrapper);
        if (radius == 0 || pack.DataPointerAt(wrapper + 0x14) is not { } child || pack.ClassAt(child) != "hkCapsuleShape")
        {
            return null;
        }

        var endpoints = pack.Data(child + 0x10, 32);
        var transform = HavokCollisionFile.ReadTransform(pack, wrapper + 0x20);
        // Retail repeats the radius in both endpoint W lanes and in the enclosing rigid shape.
        if (!owner.IsIdentity || !IsRigid(transform) || !float.IsFinite(radius) || radius <= 0 ||
            HavokCollisionFile.ReadConvexRadius(pack, child) != radius ||
            BinaryPrimitives.ReadSingleBigEndian(endpoints[12..]) != radius ||
            BinaryPrimitives.ReadSingleBigEndian(endpoints[28..]) != radius)
        {
            throw new NotSupportedException("This Havok capsule has an unsupported transform or convex radius.");
        }

        var start = transform.Apply(HavokCollisionFile.ReadVector(endpoints));
        var end = transform.Apply(HavokCollisionFile.ReadVector(endpoints[16..]));
        if (start == end)
        {
            throw new NotSupportedException("This Havok capsule has coincident end centers.");
        }
        return new HavokCollisionCapsule(start, end, radius);
    }

    private static bool IsRigid(HavokCollisionFile.ShapeTransform transform)
    {
        const float tolerance = 0.000001f;
        var (x, y, z, _) = transform;
        return MathF.Abs(x.LengthSquared() - 1f) <= tolerance &&
               MathF.Abs(y.LengthSquared() - 1f) <= tolerance &&
               MathF.Abs(z.LengthSquared() - 1f) <= tolerance &&
               MathF.Abs(Vector3.Dot(x, y)) <= tolerance && MathF.Abs(Vector3.Dot(x, z)) <= tolerance &&
               MathF.Abs(Vector3.Dot(y, z)) <= tolerance && Vector3.Dot(Vector3.Cross(x, y), z) > 0;
    }

    internal HavokCollisionFile.Surface CreatePreviewSurface()
    {
        const int segments = HavokCollisionRingMesh.Segments;
        const int rings = HalfRings * 2;
        var axis = Vector3.Normalize(End - Start);
        var reference = MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        var radialX = Vector3.Normalize(Vector3.Cross(reference, axis));
        var radialZ = Vector3.Cross(radialX, axis);
        var vertices = new Vector3[rings * segments + 2];
        vertices[0] = End + axis * Radius;
        vertices[^1] = Start - axis * Radius;

        for (var ring = 0; ring < rings; ring++)
        {
            var top = ring < HalfRings;
            var angleStep = top ? ring + 1 : ring;
            // Keep both equators so the middle band spans the original segment.
            var (sectionRadius, height) = angleStep == HalfRings
                ? (1f, 0f) : MathF.SinCos(MathF.PI * angleStep / rings);
            var ringCenter = (top ? End : Start) + axis * (height * Radius);
            for (var segment = 0; segment < segments; segment++)
            {
                var (sin, cos) = MathF.SinCos(MathF.Tau * segment / segments);
                var direction = radialX * cos + radialZ * sin;
                vertices[ring * segments + segment + 1] = ringCenter + direction * (sectionRadius * Radius);
            }
        }
        if (vertices.Any(static point => !float.IsFinite(point.X) || !float.IsFinite(point.Y) ||
                                        !float.IsFinite(point.Z)))
        {
            throw new InvalidDataException("The Havok capsule preview contains a nonfinite position.");
        }

        return new HavokCollisionFile.Surface(vertices, HavokCollisionRingMesh.CreateIndices(rings), Capsule: this);
    }
}
