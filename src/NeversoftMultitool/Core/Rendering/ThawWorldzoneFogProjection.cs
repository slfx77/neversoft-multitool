// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Fog and guard-band state for an ordinary perspective level-strip dispatch.</summary>
internal readonly record struct ThawWorldzoneFogProjection(Ps2WorldzoneFog Fog, bool Fast, float Near, float Far)
{
    // The retail full-screen GS viewport is 640 x 448. The outer axes are 620 x 524 from its centre.
    private const float GuardX = 620f / 320f;
    private const float GuardY = 524f / 224f;

    internal static ThawWorldzoneFogProjection? Create(Ps2WorldzoneFog? fog, Ps2WorldzonePreparedDraw draw,
        Vector3 eye, Vector3 right, Vector3 up, Vector3 forward, float tanX, float tanY, float near, float far)
    {
        // VU1 entry 72 offsets texture coordinates at PCs 502–516, then branches to
        // the same projection and fog dispatcher at PC 307 as entry 60.
        if (fog == null || !draw.IsStaticLevel || draw.Bounds is not { } bounds ||
            draw.DrawDispatch is not (60 or 72) || draw.DepthTag is not { } depthTag || draw.Billboard != null || near >= far ||
            Vector3.Dot(bounds.Leaf.Center - eye, forward) + bounds.Leaf.Radius <= fog.Distance)
        {
            return null;
        }
        foreach (var vertex in draw.Vertices.Span)
        {
            if (vertex.SourcePositionW == null)
            {
                return null;
            }
        }
        // EE 1E1B94 starts ordinary traversal with CLIP (2); the original sector and leaf each clear
        // CLIP when VU0 356–402 finds the sphere and the world-axis box wholly inside the outer volume.
        var fast = Inside(bounds.Sector) || Inside(bounds.Leaf);
        var depthShift = depthTag * 6144d / (0.999f * (1 << 22));
        var nearShift = depthShift * (far - near) / (2d * far);
        var farShift = depthShift * (far - near) / (2d * near);
        return new ThawWorldzoneFogProjection(fog, fast, (float)(near + nearShift), (float)(far + farShift));

        bool Inside(Ps2WorldzoneNodeBounds node)
        {
            var center = node.Center - eye;
            return Within(forward, -near) && Within(-forward, far) &&
                Within(Vector3.Normalize(forward * (GuardX * tanX) + right), 0) &&
                Within(Vector3.Normalize(forward * (GuardX * tanX) - right), 0) &&
                Within(Vector3.Normalize(forward * (GuardY * tanY) + up), 0) &&
                Within(Vector3.Normalize(forward * (GuardY * tanY) - up), 0);

            bool Within(Vector3 normal, float offset)
            {
                var distance = Vector3.Dot(normal, center) + offset;
                return distance > node.Radius && distance > Vector3.Dot(Vector3.Abs(normal), node.HalfExtents);
            }
        }
    }

    internal float Distance(Vector3 p, int plane) => plane switch
    {
        0 => p.Z - Near,
        1 => GuardX * p.Z + p.X,
        2 => GuardX * p.Z - p.X,
        3 => GuardY * p.Z + p.Y,
        4 => GuardY * p.Z - p.Y,
        _ => Far - p.Z
    };

    internal byte SourceFactor(Vector3 p, uint flags, ref int clipHistory)
    {
        var outside = p.Z < Near || p.Z > Far || MathF.Abs(p.X) > GuardX * p.Z ||
            MathF.Abs(p.Y) > GuardY * p.Z;
        clipHistory = ((clipHistory << 1) | (outside ? 1 : 0)) & 7;
        // VU1 454 ORs the uploaded W even for strip-priming vertices. At 462 an outer
        // outcode on any of the last three vertices replaces those flags with ADC alone.
        return Fog.VertexFactor(p.Z, !Fast && clipHistory == 0 ? flags : 0);
    }
}
