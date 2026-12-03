// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Collision;

internal readonly record struct HavokCollisionCylinder(
    Vector3 Start, Vector3 End, Vector3 RadialU, Vector3 RadialV, float Radius, float ConvexMargin)
{
    private const int PreviewSegments = 32;

    internal HavokCollisionFile.Surface CreatePreviewSurface()
    {
        var handedness = Vector3.Dot(Vector3.Cross(RadialU, RadialV), End - Start);
        if (!float.IsFinite(handedness) || handedness == 0)
        {
            throw new InvalidDataException("The Havok cylinder has a degenerate axial or radial frame.");
        }

        // Draw the base cylinder. The collision margin remains in the source metadata.
        var bottomCenter = PreviewSegments * 2;
        var topCenter = bottomCenter + 1;
        var vertices = new Vector3[topCenter + 1];
        var indices = new int[PreviewSegments * 12];
        vertices[bottomCenter] = Start;
        vertices[topCenter] = End;
        for (var i = 0; i < PreviewSegments; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / PreviewSegments);
            var offset = Radius * (cos * RadialU + sin * RadialV);
            vertices[i] = Start + offset;
            vertices[i + PreviewSegments] = End + offset;
            if (!IsFinite(vertices[i]) || !IsFinite(vertices[i + PreviewSegments]))
            {
                throw new InvalidDataException("The Havok cylinder preview contains a nonfinite position.");
            }

            var next = (i + 1) % PreviewSegments;
            var top = i + PreviewSegments;
            var nextTop = next + PreviewSegments;
            var index = i * 12;
            AddTriangle(index, i, next, top);
            AddTriangle(index + 3, next, nextTop, top);
            AddTriangle(index + 6, bottomCenter, next, i);
            AddTriangle(index + 9, topCenter, top, nextTop);
        }

        return new HavokCollisionFile.Surface(vertices, indices, this);

        void AddTriangle(int index, int a, int b, int c)
        {
            indices[index] = a;
            indices[index + 1] = handedness > 0 ? b : c;
            indices[index + 2] = handedness > 0 ? c : b;
        }
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
