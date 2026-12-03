using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>RenderWare's perspective transform with top-left screen coordinates after the W divide.</summary>
internal readonly record struct RwBspRasterCamera(Matrix4x4 WorldToPerspective, Vector3 Forward,
    int Width, int Height, Vector2 GsOrigin)
{
    internal const int MaximumPolygonVertices = 9;

    /// <summary>Maps an inspection pose to top-left normalized WORLD coordinates, retaining original world units.</summary>
    internal static RwBspRasterCamera FromViewPose(ViewPose pose, float? aspect = null)
    {
        if (!float.IsFinite(pose.Eye.X) || !float.IsFinite(pose.Eye.Y) || !float.IsFinite(pose.Eye.Z) ||
            !float.IsFinite(pose.YawDegrees) || !float.IsFinite(pose.PitchDegrees))
        {
            throw new ArgumentException("Camera position and orientation must be finite.", nameof(pose));
        }
        if (!float.IsFinite(pose.FovDegrees) ||
            pose.FovDegrees is < ViewPose.MinFovDegrees or > ViewPose.MaxFovDegrees)
        {
            throw new ArgumentOutOfRangeException(nameof(pose), "Camera field of view is outside the supported range.");
        }
        if (pose.Width is < 1 or > 4096 || pose.Height is < 1 or > 4096)
        {
            throw new ArgumentOutOfRangeException(nameof(pose), "Camera dimensions must each be between 1 and 4096 pixels.");
        }

        var (right, up, forward) = pose.GetBasis();
        var tanY = MathF.Tan(float.DegreesToRadians(pose.FovDegrees) / 2);
        var tanX = aspect is { } value ? tanY * value : tanY * pose.Width / pose.Height;
        if (!float.IsFinite(tanX) || tanX <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(aspect), "Camera projection aspect must be finite and positive.");
        }
        return FromBasis(pose.Eye, right, up, forward, tanX, tanY, pose.Width, pose.Height);
    }

    /// <summary>Creates an explicit inspection camera without changing the WORLD's source clipping distances.</summary>
    internal static RwBspRasterCamera FromLookAt(Vector3 eye, Vector3 target, Vector3? up,
        float verticalFov, float? aspect, int width, int height)
    {
        if (!float.IsFinite(verticalFov) || verticalFov is < ViewPose.MinFovDegrees or > ViewPose.MaxFovDegrees)
        {
            throw new ArgumentOutOfRangeException(nameof(verticalFov));
        }
        if (width is < 16 or > 4096 || height is < 16 or > 4096)
        {
            throw new ArgumentException("Camera dimensions must each be between 16 and 4096 pixels.");
        }
        var projectionAspect = aspect ?? (float)width / height;
        if (!float.IsFinite(projectionAspect) || projectionAspect <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(aspect), "Camera projection aspect must be finite and positive.");
        }
        var upHint = up ?? (target.X == eye.X && target.Z == eye.Z
            ? (target.Y < eye.Y ? -Vector3.UnitZ : Vector3.UnitZ) : Vector3.UnitY);
        var pose = CameraPose.LookAt(eye, target, upHint);
        var tanY = MathF.Tan(float.DegreesToRadians(verticalFov) / 2);
        var tanX = tanY * projectionAspect;
        if (!float.IsFinite(tanX) || tanX <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(aspect), "Camera projection aspect exceeds the finite range.");
        }
        return FromBasis(eye, pose.Right, pose.Up, pose.Forward, tanX, tanY, width, height);
    }

    private static RwBspRasterCamera FromBasis(Vector3 eye, Vector3 right, Vector3 up, Vector3 forward,
        float tanX, float tanY, int width, int height)
    {
        var x = right / (2 * tanX) + forward / 2;
        var y = -up / (2 * tanY) + forward / 2;
        // Vector3.Transform uses row vectors: the columns produce X, Y and positive-forward W.
        // Depth and clipping remain the prepared WORLD's original 12/20000-unit profile.
        var matrix = new Matrix4x4(
            x.X, y.X, forward.X, 0,
            x.Y, y.Y, forward.Y, 0,
            x.Z, y.Z, forward.Z, 0,
            -Vector3.Dot(eye, x), -Vector3.Dot(eye, y), -Vector3.Dot(eye, forward), 1);
        var origin = new Vector2(2048 - width / 2f, 2048 - height / 2f);
        return new RwBspRasterCamera(matrix, forward, width, height, origin);
    }

    internal Matrix4x4 CullingMatrix(RwBspGsDepth depth)
    {
        var (near, far) = depth.Clips;
        var rangeScale = far / (far - near);
        // X and Y are normalized to [0,w] before division. Re-express them as homogeneous
        // Direct3D clip coordinates for the existing BSP bounding-box traversal.
        return WorldToPerspective * new Matrix4x4(
            2, 0, 0, 0,
            0, -2, 0, 0,
            -1, 1, rangeScale, 1,
            0, 0, -near * rangeScale, 0);
    }

    internal ThawRasterVertex Project(Vector3 position, Vector2 uv, Vector4 color, RwBspGsDepth depth)
    {
        var q = 1f / position.Z;
        // FTOI4 sees positive GS viewport coordinates. Remove XYOFFSET after truncation.
        var x = (int)((position.X * Width * q + GsOrigin.X) * 16) - (int)(GsOrigin.X * 16);
        var y = (int)((position.Y * Height * q + GsOrigin.Y) * 16) - (int)(GsOrigin.Y * 16);
        var rgba = new Vector4(MathF.Truncate(color.X), MathF.Truncate(color.Y),
            MathF.Truncate(color.Z), MathF.Truncate(color.W));
        return new ThawRasterVertex(x, y, depth.ProjectVertex(position.Z), uv, rgba, position.Z, q);
    }

    /// <summary>Clips a triangle against the camera volume and projects the resulting polygon in source order.</summary>
    internal int ProjectTriangle(RwBspClipVertex a, RwBspClipVertex b, RwBspClipVertex c, RwBspGsDepth depth,
        Span<ThawRasterVertex> output)
    {
        var flagsA = ClipFlags(a.Position, depth);
        var flagsB = ClipFlags(b.Position, depth);
        var flagsC = ClipFlags(c.Position, depth);
        if ((flagsA & flagsB & flagsC) != 0)
        {
            return 0;
        }

        var crossed = flagsA | flagsB | flagsC;
        if (crossed == 0)
        {
            output[0] = Project(a.Position, a.Uv, a.Color, depth);
            output[1] = Project(b.Position, b.Uv, b.Color, depth);
            output[2] = Project(c.Position, c.Uv, c.Color, depth);
            return 3;
        }

        Span<RwBspClipVertex> vertices = stackalloc RwBspClipVertex[2 * MaximumPolygonVertices];
        vertices[0] = a;
        vertices[1] = b;
        vertices[2] = c;
        var count = 3;
        var start = 0;
        for (var plane = 0; plane < 6; plane++)
        {
            if ((crossed & (1 << plane)) == 0)
                continue;

            var next = MaximumPolygonVertices - start;
            count = Clip(vertices.Slice(start, count), vertices.Slice(next, MaximumPolygonVertices), plane, depth);
            if (count < 3)
                return 0;

            start = next;
        }

        // Generated vertices can miss the plane by a rounding unit.
        for (var i = 0; i < count; i++)
        {
            var vertex = vertices[start + i];
            var position = vertex.Position with { Z = Math.Clamp(vertex.Position.Z, depth.Clips.Near, depth.Clips.Far) };
            output[i] = Project(position, vertex.Uv, vertex.Color, depth);
        }

        return count;
    }

    private static int ClipFlags(Vector3 position, RwBspGsDepth depth)
    {
        var flags = 0;
        for (var plane = 0; plane < 6; plane++)
        {
            if (Distance(position, plane, depth) < 0)
                flags |= 1 << plane;
        }

        return flags;
    }

    private static int Clip(ReadOnlySpan<RwBspClipVertex> source, Span<RwBspClipVertex> output, int plane,
        RwBspGsDepth depth)
    {
        var count = 0;
        var previous = source[^1];
        var startDistance = Distance(previous.Position, plane, depth);
        foreach (var vertex in source)
        {
            var endDistance = Distance(vertex.Position, plane, depth);
            if ((startDistance < 0 && endDistance > 0) || (startDistance > 0 && endDistance < 0))
            {
                var fraction = startDistance / (startDistance - endDistance);
                var position = Vector3.Lerp(previous.Position, vertex.Position, fraction);
                output[count++] = new RwBspClipVertex(position, Vector2.Lerp(previous.Uv, vertex.Uv, fraction),
                    Vector4.Lerp(previous.Color, vertex.Color, fraction));
            }

            if (endDistance >= 0)
                output[count++] = vertex;

            previous = vertex;
            startDistance = endDistance;
        }

        return count;
    }

    private static float Distance(Vector3 p, int plane, RwBspGsDepth depth) => plane switch
    {
        0 => p.Z - depth.Clips.Near,
        1 => depth.Clips.Far - p.Z,
        2 => p.Y,
        3 => p.Z - p.Y,
        4 => p.X,
        _ => p.Z - p.X
    };
}

internal readonly record struct RwBspClipVertex(Vector3 Position, Vector2 Uv, Vector4 Color);
