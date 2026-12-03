// SPDX-License-Identifier: 0BSD
using System.Buffers;
using System.Numerics;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>A Y-up inspection camera in the original WorldZone coordinates.</summary>
internal sealed class ThawWorldzonePerspective
{
    private const int WorldPlaneCount = 5;
    private const int SkyPlaneCount = 6;
    private const float RetailFar = 100000f;
    private const double RetailDepthScale = 0.999f * (1 << 22);
    private const double RetailDepthOffset = 1.5 * (1 << 23);
    private const double RetailTagScale = 6144;
    private const float RetailSkyBasisScale = 1f / 16;
    private readonly Vector3 _eye;
    private readonly Vector3 _right;
    private readonly Vector3 _up;
    private readonly Vector3 _forward;
    private readonly float _tanX;
    private readonly float _tanY;
    private readonly float _near;
    private readonly bool _skyProjection;
    private readonly double _worldDepthOffset;
    private readonly double _worldDepthNumerator;

    internal ThawWorldzonePerspective(Vector3 eye, Vector3 target, float verticalFov, int width, int height,
        float near = 1, Vector3? upHint = null, float? projectionAspect = null)
        : this(eye, (target - eye, upHint), verticalFov, width, height, near, projectionAspect)
    {
    }

    internal ThawWorldzonePerspective(ViewPose pose, float? projectionAspect = null)
        : this(pose.Eye, GetOrientation(pose), pose.FovDegrees, pose.Width, pose.Height, 1, projectionAspect)
    {
    }

    private ThawWorldzonePerspective(Vector3 eye, (Vector3 Direction, Vector3? UpHint) orientation,
        float verticalFov, int width, int height, float near, float? projectionAspect)
    {
        var (direction, upHint) = orientation;
        var directionLengthSquared = direction.LengthSquared();
        if (!float.IsFinite(eye.X) || !float.IsFinite(eye.Y) || !float.IsFinite(eye.Z) ||
            !float.IsFinite(directionLengthSquared) || directionLengthSquared <= 0)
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
        _right = FindRight(_forward, upHint);
        _up = Vector3.Cross(_right, _forward);
        _tanY = MathF.Tan(float.DegreesToRadians(verticalFov) / 2);
        _tanX = projectionAspect is { } aspect ? _tanY * aspect : _tanY * width / height;
        if (!float.IsFinite(_tanX) || _tanX <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(projectionAspect), "The camera projection aspect must be finite and positive.");
        }
        _near = near;
        // Retail EE 001E373C/001E3A48: project camera Z, then apply the GS viewport scale and offset.
        // For inspection near planes beyond the game's far distance, use the infinite-far limit.
        var nearOverRange = near < RetailFar ? near / ((double)RetailFar - near) : 0;
        _worldDepthOffset = RetailDepthOffset - RetailDepthScale * (1 + 2 * nearOverRange);
        _worldDepthNumerator = 2 * RetailDepthScale * near * (1 + nearOverRange);
        Width = width;
        Height = height;
    }

    internal int Width { get; }
    internal int Height { get; }

    private static (Vector3 Direction, Vector3 UpHint) GetOrientation(ViewPose pose)
    {
        var (_, up, forward) = pose.GetBasis();
        return (forward, up);
    }

    private static Vector3 FindRight(Vector3 forward, Vector3? upHint)
    {
        var up = upHint ?? Vector3.UnitY;
        var lengthSquared = up.LengthSquared();
        if (!float.IsFinite(lengthSquared) || lengthSquared <= 0)
        {
            throw new ArgumentException("Camera up must be a finite nonzero direction.", nameof(upHint));
        }
        var cross = Vector3.Cross(forward, Vector3.Normalize(up));
        if (upHint.HasValue && cross.LengthSquared() <= 1e-12f)
        {
            throw new ArgumentException("Camera up must not be parallel to the viewing direction.", nameof(upHint));
        }
        return cross.LengthSquared() > 0 ? Vector3.Normalize(cross) : Vector3.UnitX;
    }

    private ThawWorldzonePerspective(ThawWorldzonePerspective world)
    {
        // The retail sky context copies the view basis and removes camera translation.
        _eye = Vector3.Zero;
        _right = world._right;
        _up = world._up;
        _forward = world._forward;
        _tanX = world._tanX;
        _tanY = world._tanY;
        _near = 1;
        _skyProjection = true;
        Width = world.Width;
        Height = world.Height;
    }

    internal ThawWorldzonePerspective ForSky() => new(this);

    internal ThawWorldzoneFogProjection? ResolveFog(Ps2WorldzonePreparedDraw draw, Ps2WorldzoneFog? fog) =>
        _skyProjection ? null : ThawWorldzoneFogProjection.Create(fog, draw, _eye, _right, _up, _forward,
            _tanX, _tanY, _near, RetailFar);

    private int PlaneCount => _skyProjection ? SkyPlaneCount : WorldPlaneCount;

    internal ThawWorldzoneView CreateView(float coordinateScale) =>
        new(_right, _up, -_forward, default, 1, 0, 1, Width, Height, 0, coordinateScale, _eye * coordinateScale);

    internal Vector3 ToClipPosition(Vector3 eyeRelativePosition) =>
        new(Vector3.Dot(eyeRelativePosition, _right) / _tanX, Vector3.Dot(eyeRelativePosition, _up) / _tanY,
            Vector3.Dot(eyeRelativePosition, _forward));

    internal void Draw(ThawWorldzoneFrame frame, Ps2WorldzonePreparedDraw draw, ThawWorldzonePlacement placement,
        Ps2WorldzoneVertexColour tint, float coordinateScale, ThawWorldzoneFragment shader, GsTexture? texture, bool gouraud,
        CancellationToken token, ThawWorldzoneFogProjection? fog = null, Vector2 uvOffset = default)
        => EmitTriangles(draw, placement, tint, coordinateScale, gouraud,
            new ThawWorldzoneRasterTarget(frame, shader, texture, gouraud), token, fog, uvOffset);

    /// <summary>Emits the projected 1/16-pixel geometry for one ordered draw without retaining a triangle buffer.</summary>
    internal void EmitTriangles<TTarget>(Ps2WorldzonePreparedDraw draw, ThawWorldzonePlacement placement,
        Ps2WorldzoneVertexColour tint, float coordinateScale, bool gouraud, TTarget target,
        CancellationToken token, ThawWorldzoneFogProjection? fog = null, Vector2 uvOffset = default)
        where TTarget : IThawWorldzoneTriangleTarget
    {
        var vertices = draw.Vertices.Span;
        // SetupAsSky applies this basis scale after decoding the VU's fixed-point coordinates.
        var basisScale = _skyProjection ? RetailSkyBasisScale : 1f;
        var reflection = ThawWorldzoneReflection.For(draw, _eye, _right, _up, -_forward);
        var scratch = ArrayPool<ClipVertex>.Shared.Rent(vertices.Length);
        try
        {
            var batchStarts = draw.SourceBatchStarts.Span;
            var batch = 0;
            var clipHistory = 0;
            for (var i = 0; i < vertices.Length; i++)
            {
                ref readonly var source = ref vertices[i];
                var color = source.HasColor ? new Vector4(source.R, source.G, source.B, source.A) : new Vector4(128);
                var offset = (placement.Position(source, i) / coordinateScale - _eye) * basisScale;
                if (batch < batchStarts.Length && i == batchStarts[batch])
                {
                    clipHistory = 0;
                    batch++;
                }
                var position = ToClipPosition(offset);
                var factor = fog is { } projector ? projector.SourceFactor(position, source.SourcePositionW ?? 0, ref clipHistory) : 255;
                scratch[i] = new ClipVertex(position,
                    reflection?.Coordinates(source.Position, i) ?? new Vector2(source.U, source.V) + uvOffset, tint.Apply(color), factor);
            }
            var indices = draw.Indices.Span;
            var singleSided = !_skyProjection && ThawWorldzoneKickCulling.IsEligible(draw);
            var depthTag = draw.DepthTag.GetValueOrDefault();
            var clipDepthShift = depthTag * RetailTagScale / RetailDepthScale;
            for (var i = 0; i < indices.Length; i += 3)
            {
                if ((i & 1023) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }
                var kick = indices[i + 2];
                // Prepared strip indices retain the emitting vertex last. The VU reads
                // the two preceding uploaded vertices in their original order at either parity.
                if (singleSided && kick >= 2 &&
                    ThawWorldzoneKickCulling.Reject(scratch[kick - 2].Position, scratch[kick - 1].Position,
                        scratch[kick].Position, _near, vertices[kick].SourcePositionW, clipDepthShift))
                {
                    continue;
                }
                EmitTriangle(i / 3, scratch[indices[i]], scratch[indices[i + 1]], scratch[kick],
                    gouraud, depthTag, target, token, fog);
            }
        }
        finally
        {
            ArrayPool<ClipVertex>.Shared.Return(scratch);
        }
    }

    internal void DrawTriangle(ThawWorldzoneFrame frame, ClipVertex a, ClipVertex b, ClipVertex c,
        ThawWorldzoneFragment shader, GsTexture? texture, bool gouraud, float depthTag, CancellationToken token,
        ThawWorldzoneFogProjection? fog = null)
        => EmitTriangle(0, a, b, c, gouraud, depthTag,
            new ThawWorldzoneRasterTarget(frame, shader, texture, gouraud), token, fog);

    // Clipping in camera space also bounds the rasterizer's fixed-point edge arithmetic at the viewport.
    internal void EmitTriangle<TTarget>(int sourceTriangleIndex, ClipVertex a, ClipVertex b, ClipVertex c,
        bool gouraud, float depthTag, TTarget target, CancellationToken token, ThawWorldzoneFogProjection? fog = null)
        where TTarget : IThawWorldzoneTriangleTarget
    {
        var flagsA = Flags(a, fog);
        var flagsB = Flags(b, fog);
        var flagsC = Flags(c, fog);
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
        // VU 103 loads 6144 and VU 104 adds tag.z * I to the translation's clip-Z component.
        // The resulting depth increment varies with reciprocal eye distance across the triangle.
        var depthNumerator = _worldDepthNumerator + depthTag * RetailTagScale;
        if (planes == 0)
        {
            target.Emit(sourceTriangleIndex, Project(a, depthNumerator), Project(b, depthNumerator),
                Project(c, depthNumerator), token);
            return;
        }
        const int capacity = 3 + SkyPlaneCount;
        Span<ClipVertex> vertices = stackalloc ClipVertex[2 * capacity];
        vertices[0] = a;
        vertices[1] = b;
        vertices[2] = c;
        var start = 0;
        var count = 3;
        for (var plane = 0; plane < (fog.HasValue ? 6 : PlaneCount); plane++)
        {
            if ((planes & (1 << plane)) == 0)
            {
                continue;
            }
            var next = capacity - start;
            count = Clip(vertices.Slice(start, count), vertices.Slice(next, capacity), plane, fog);
            if (count < 3)
            {
                return;
            }
            start = next;
        }
        if (fog is { } clipped)
        {
            // Retail FanLoop evaluates fog on the re-emitted polygon after clipping to the outer volume.
            for (var i = start; i < start + count; i++)
            {
                vertices[i] = vertices[i] with { Fog = clipped.Fog.VertexFactor(vertices[i].Position.Z, 0) };
            }
        }
        var first = Project(vertices[start], depthNumerator);
        var previous = Project(vertices[start + 1], depthNumerator);
        for (var i = 2; i < count; i++)
        {
            var current = Project(vertices[start + i], depthNumerator);
            target.Emit(sourceTriangleIndex, first, previous, gouraud ? current : current with { Color = c.Color }, token);
            previous = current;
        }
    }

    private int Clip(ReadOnlySpan<ClipVertex> source, Span<ClipVertex> output, int plane, ThawWorldzoneFogProjection? fog)
    {
        var count = 0;
        var previous = source[^1];
        var d0 = Distance(previous.Position, plane, fog);
        foreach (var current in source)
        {
            var d1 = Distance(current.Position, plane, fog);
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

    private int Flags(ClipVertex vertex, ThawWorldzoneFogProjection? fog)
    {
        var p = vertex.Position;
        if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z))
        {
            return -1;
        }
        var flags = 0;
        for (var i = 0; i < (fog.HasValue ? 6 : PlaneCount); i++)
        {
            if (Distance(vertex.Position, i, fog) < 0)
            {
                flags |= 1 << i;
            }
        }
        return flags;
    }

    private float Distance(Vector3 p, int plane, ThawWorldzoneFogProjection? fog) => fog?.Distance(p, plane) ?? (plane switch
    {
        0 => p.Z - _near,
        1 => p.Z + p.X,
        2 => p.Z - p.X,
        3 => p.Z + p.Y,
        4 => p.Z - p.Y,
        _ => RetailFar - p.Z
    });

    private ThawRasterVertex Project(ClipVertex vertex, double depthNumerator)
    {
        var q = 1f / vertex.Position.Z;
        var x = (1 + vertex.Position.X * q) * Width * 8;
        var y = (1 - vertex.Position.Y * q) * Height * 8;
        var z = Math.Clamp(_worldDepthOffset + depthNumerator / vertex.Position.Z, 0, 0xFFFFFF);
        if (_skyProjection)
        {
            // The retail view maps near/far to +1/-1. The sky viewport scales clip Z/W
            // by .01, adds 1, then VU FTOI4 converts it to the GS integer depth.
            var ndcZ = (2d * _near * RetailFar / vertex.Position.Z - RetailFar - _near) / (RetailFar - _near);
            z = Math.Truncate(16 * (1 + .01 * ndcZ));
        }
        // FTOI4 truncates after adding the positive GS viewport origin. After
        // subtracting that integer origin, this is floor in image coordinates.
        return new ThawRasterVertex((int)MathF.Floor(x), (int)MathF.Floor(y), z, vertex.UV, vertex.Color, Q: q, Fog: vertex.Fog);
    }

    internal readonly record struct ClipVertex(Vector3 Position, Vector2 UV, Vector4 Color, float Fog = 255);
}

/// <summary>Consumes projected triangles with their ordinal in the prepared leaf's index list.</summary>
/// <remarks>Every triangle in a clipped fan retains the same source ordinal.</remarks>
internal interface IThawWorldzoneTriangleTarget
{
    void Emit(int sourceTriangleIndex, ThawRasterVertex a, ThawRasterVertex b, ThawRasterVertex c, CancellationToken token);
}

internal readonly struct ThawWorldzoneRasterTarget(
    ThawWorldzoneFrame frame, ThawWorldzoneFragment shader, GsTexture? texture, bool gouraud) : IThawWorldzoneTriangleTarget
{
    public void Emit(int sourceTriangleIndex, ThawRasterVertex a, ThawRasterVertex b, ThawRasterVertex c,
        CancellationToken token) => frame.DrawTriangle(a, b, c, shader, texture, gouraud, token, sourceTriangleIndex);
}
