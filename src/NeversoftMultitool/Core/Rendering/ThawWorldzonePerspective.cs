// SPDX-License-Identifier: 0BSD
using System.Buffers;
using System.Numerics;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>A Y-up inspection camera in the original WorldZone coordinates.</summary>
internal sealed class ThawWorldzonePerspective
{
    private const int PlaneCount = 5;
    private readonly Vector3 _eye;
    private readonly Vector3 _right;
    private readonly Vector3 _up;
    private readonly Vector3 _forward;
    private readonly float _tanX;
    private readonly float _tanY;
    private readonly float _near;

    internal ThawWorldzonePerspective(Vector3 eye, Vector3 target, float verticalFov, int width, int height,
        float near = 1)
    {
        var direction = target - eye;
        if (!float.IsFinite(direction.LengthSquared()) || direction.LengthSquared() <= 0)
        {
            throw new ArgumentException("Camera eye and target must be finite and distinct.");
        }
        if (!float.IsFinite(verticalFov) || verticalFov is < ViewPose.MinFovDegrees or > ViewPose.MaxFovDegrees)
        {
            throw new ArgumentOutOfRangeException(nameof(verticalFov));
        }
        if (width is < 16 or > 4096 || height is < 16 or > 4096)
        {
            throw new ArgumentException("Camera dimensions must each be between 16 and 4096 pixels.");
        }
        if (!float.IsFinite(near) || near <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(near));
        }
        _eye = eye;
        _forward = Vector3.Normalize(direction);
        var right = Vector3.Cross(_forward, Vector3.UnitY);
        _right = right.LengthSquared() > 0 ? Vector3.Normalize(right) : Vector3.UnitX;
        _up = Vector3.Cross(_right, _forward);
        _tanY = MathF.Tan(float.DegreesToRadians(verticalFov) / 2);
        _tanX = _tanY * width / height;
        _near = near;
        Width = width;
        Height = height;
    }

    internal int Width { get; }
    internal int Height { get; }

    internal ThawWorldzoneView CreateView(float coordinateScale) =>
        new(_right, _up, -_forward, default, 1, 0, 1, Width, Height, 0, coordinateScale, _eye * coordinateScale);

    internal void Draw(ThawWorldzoneFrame frame, Ps2WorldzonePreparedDraw draw, ThawWorldzonePlacement placement,
        Vector4 tint, float coordinateScale, ThawWorldzoneFragment shader, GsTexture? texture, bool gouraud,
        CancellationToken token)
    {
        var vertices = draw.Vertices.Span;
        var scratch = ArrayPool<ClipVertex>.Shared.Rent(vertices.Length);
        try
        {
            for (var i = 0; i < vertices.Length; i++)
            {
                ref readonly var source = ref vertices[i];
                var color = source.HasColor ? new Vector4(source.R, source.G, source.B, source.A) : new Vector4(128);
                var offset = placement.Position(source, i) / coordinateScale - _eye;
                scratch[i] = new ClipVertex(new Vector3(Vector3.Dot(offset, _right) / _tanX,
                    Vector3.Dot(offset, _up) / _tanY, Vector3.Dot(offset, _forward)),
                    new Vector2(source.U, source.V), Vector4.Min(color * tint, new Vector4(255)));
            }
            var indices = draw.Indices.Span;
            for (var i = 0; i < indices.Length; i += 3)
            {
                if ((i & 1023) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }
                DrawTriangle(frame, scratch[indices[i]], scratch[indices[i + 1]], scratch[indices[i + 2]],
                    shader, texture, gouraud, token);
            }
        }
        finally
        {
            ArrayPool<ClipVertex>.Shared.Return(scratch);
        }
    }

    // Clipping in camera space also bounds the rasterizer's fixed-point edge arithmetic at the viewport.
    internal void DrawTriangle(ThawWorldzoneFrame frame, ClipVertex a, ClipVertex b, ClipVertex c,
        ThawWorldzoneFragment shader, GsTexture? texture, bool gouraud, CancellationToken token)
    {
        var flagsA = Flags(a);
        var flagsB = Flags(b);
        var flagsC = Flags(c);
        if (flagsA < 0 || flagsB < 0 || flagsC < 0 || (flagsA & flagsB & flagsC) != 0)
        {
            return;
        }
        // GS flat shading uses the submitted kick vertex even when clipping removes it.
        if (!gouraud)
        {
            a = a with { Color = c.Color };
            b = b with { Color = c.Color };
        }
        var planes = flagsA | flagsB | flagsC;
        if (planes == 0)
        {
            frame.DrawTriangle(Project(a), Project(b), Project(c), shader, texture, gouraud, token);
            return;
        }
        const int capacity = 3 + PlaneCount;
        Span<ClipVertex> vertices = stackalloc ClipVertex[2 * capacity];
        vertices[0] = a;
        vertices[1] = b;
        vertices[2] = c;
        var start = 0;
        var count = 3;
        for (var plane = 0; plane < PlaneCount; plane++)
        {
            if ((planes & (1 << plane)) == 0)
            {
                continue;
            }
            var next = capacity - start;
            count = Clip(vertices.Slice(start, count), vertices.Slice(next, capacity), plane);
            if (count < 3)
            {
                return;
            }
            start = next;
        }
        var first = Project(vertices[start]);
        var previous = Project(vertices[start + 1]);
        for (var i = 2; i < count; i++)
        {
            var current = Project(vertices[start + i]);
            frame.DrawTriangle(first, previous, gouraud ? current : current with { Color = c.Color },
                shader, texture, gouraud, token);
            previous = current;
        }
    }

    private int Clip(ReadOnlySpan<ClipVertex> source, Span<ClipVertex> output, int plane)
    {
        var count = 0;
        var previous = source[^1];
        var d0 = Distance(previous.Position, plane);
        foreach (var current in source)
        {
            var d1 = Distance(current.Position, plane);
            if ((d0 > 0 && d1 < 0) || (d0 < 0 && d1 > 0))
            {
                var t = d0 / (d0 - d1);
                var p = Vector3.Lerp(previous.Position, current.Position, t);
                // UV follows the source edge in 3D. GS RGBA is affine in window space.
                var screenT = t * current.Position.Z / p.Z;
                output[count++] = new ClipVertex(p, Vector2.Lerp(previous.UV, current.UV, t),
                    Vector4.Lerp(previous.Color, current.Color, screenT));
            }
            if (d1 >= 0)
            {
                output[count++] = current;
            }
            previous = current;
            d0 = d1;
        }
        return count;
    }

    private int Flags(ClipVertex vertex)
    {
        var p = vertex.Position;
        if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z))
        {
            return -1;
        }
        var flags = 0;
        for (var i = 0; i < PlaneCount; i++)
        {
            if (Distance(vertex.Position, i) < 0)
            {
                flags |= 1 << i;
            }
        }
        return flags;
    }

    private float Distance(Vector3 p, int plane) => plane switch
    {
        0 => p.Z - _near,
        1 => p.Z + p.X,
        2 => p.Z - p.X,
        3 => p.Z + p.Y,
        _ => p.Z - p.Y
    };

    private ThawRasterVertex Project(ClipVertex vertex)
    {
        var q = 1f / vertex.Position.Z;
        var x = (1 + vertex.Position.X * q) * Width * 8;
        var y = (1 - vertex.Position.Y * q) * Height * 8;
        // Normalized reciprocal depth gives linear window Z and a larger value at nearer fragments.
        var z = 1 + 0xFFFFFE * Math.Clamp((double)_near / vertex.Position.Z, 0, 1);
        return new ThawRasterVertex((int)MathF.Round(x), (int)MathF.Round(y), z, vertex.UV, vertex.Color, Q: q);
    }

    internal readonly record struct ClipVertex(Vector3 Position, Vector2 UV, Vector4 Color);
}
