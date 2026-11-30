// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Orthographic inspection camera in the original Y-up world. Depth increases toward the viewer.</summary>
internal readonly record struct ThawWorldzoneView(
    Vector3 Right, Vector3 Up, Vector3 Outward, Vector3 Center, float PixelsPerUnit,
    double FarDepth, double DepthSpan, int Width, int Height, double EyeDepth, float CoordinateScale,
    Vector3? PerspectiveEye = null)
{
    internal static ThawWorldzoneView Fit(Ps2WorldzonePreparedScene scene, int longEdge, float azimuth,
        float elevation, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentOutOfRangeException.ThrowIfLessThan(longEdge, 16);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(longEdge, 4096);
        if (!float.IsFinite(azimuth) || !float.IsFinite(elevation))
        {
            throw new ArgumentException("Worldzone capture requires finite view angles.");
        }
        float alpha = float.DegreesToRadians(azimuth % 360f);
        float theta = float.DegreesToRadians(elevation % 360f);
        var (sa, ca) = MathF.SinCos(alpha);
        var (st, ct) = MathF.SinCos(theta);
        var basis = new ThawWorldzoneView(new Vector3(-sa, 0, -ca), new Vector3(-st * ca, ct, st * sa),
            new Vector3(ca * ct, st, -sa * ct), default, 1, 0, 1, 0, 0, 1, scene.CoordinateScale);
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        foreach (var draw in scene.Draws)
        {
            token.ThrowIfCancellationRequested();
            var placement = basis.GetPlacement(draw);
            var vertices = draw.Vertices.Span;
            foreach (var index in draw.Indices.Span)
            {
                var view = basis.ToView(placement.Position(vertices[index], index));
                min = Vector3.Min(min, view);
                max = Vector3.Max(max, view);
            }
        }
        var span = max - min;
        var longest = Math.Max(span.X, span.Y);
        if (!float.IsFinite(longest) || longest <= 0 || !float.IsFinite(span.Z))
        {
            throw new InvalidDataException("The selected worldzone has no finite visible extent.");
        }
        // Leave a pixel at either end so vertices on the measured bounds survive subpixel rounding.
        var scale = (longEdge - 2) / longest;
        return basis with
        {
            Width = Math.Clamp((int)MathF.Ceiling(span.X * scale) + 2, 2, longEdge),
            Height = Math.Clamp((int)MathF.Ceiling(span.Y * scale) + 2, 2, longEdge),
            Center = min + span * 0.5f,
            PixelsPerUnit = scale,
            FarDepth = min.Z,
            DepthSpan = span.Z > 0 ? span.Z : 1,
            EyeDepth = max.Z + Math.Max(scene.CoordinateScale, Math.Max(span.Z, Math.Abs((double)max.Z) * 0.0001))
        };
    }

    private Vector3 ToView(Vector3 world) =>
        new(Vector3.Dot(world, Right), Vector3.Dot(world, Up), Vector3.Dot(world, Outward));

    internal ThawRasterVertex Project(Vector3 world, in Ps2Vertex source)
    {
        var view = ToView(world);
        var x = (view.X - Center.X) * PixelsPerUnit + Width * 0.5f;
        var y = (Center.Y - view.Y) * PixelsPerUnit + Height * 0.5f;
        // Reserve zero for a cleared depth buffer; equal authored positions produce identical depths.
        var z = 1 + Math.Clamp(((double)view.Z - FarDepth) / DepthSpan, 0, 1) * 0xFFFFFE;
        var color = source.HasColor ? new Vector4(source.R, source.G, source.B, source.A) : new Vector4(128);
        return new ThawRasterVertex((int)MathF.Round(x * 16), (int)MathF.Round(y * 16), z,
            new Vector2(source.U, source.V), color, (float)((EyeDepth - view.Z) / CoordinateScale));
    }

    internal ThawWorldzoneReflection? GetReflection(Ps2WorldzonePreparedDraw draw)
    {
        if (draw.Reflection is null)
        {
            return null;
        }
        var eye = (Right * Center.X + Up * Center.Y + Outward * (float)EyeDepth) / CoordinateScale;
        return ThawWorldzoneReflection.For(draw, eye, Right, Up, Outward);
    }

    internal ThawWorldzonePlacement GetPlacement(Ps2WorldzonePreparedDraw draw)
    {
        if (draw.Billboard is not { } b)
        {
            return new ThawWorldzonePlacement(draw.Transform, false, default, default, default);
        }
        return GetBillboardPlacement(b, draw.Transform);
    }

    internal ThawWorldzonePlacement GetBillboardPlacement(Ps2BillboardDescriptor b, Matrix4x4 transform)
    {
        var scale = Vector3.TransformNormal(Vector3.UnitX, transform).Length();
        var anchor = Vector3.Transform(b.Anchor, transform);
        var pivot = b.PivotLocal * scale;
        var size = b.Size * scale;
        if (b.Kind == Ps2BillboardKind.ScreenAligned)
        {
            return new ThawWorldzonePlacement(default, true, anchor - Right * pivot.X - Up * pivot.Y,
                Right * size.X, Up * size.Y);
        }
        var longAxis = b.Kind == Ps2BillboardKind.LongAxis;
        var axis = Vector3.TransformNormal(b.Axis, transform) / scale;
        var direction = PerspectiveEye is { } eye ? anchor - eye : -Outward;
        var transverse = longAxis ? Vector3.Cross(direction, axis) : Vector3.Cross(axis, direction);
        if (transverse.LengthSquared() > 0)
        {
            transverse = Vector3.Normalize(transverse);
        }
        var normal = Vector3.Cross(transverse, axis);
        var center = anchor - transverse * (longAxis ? pivot.X : pivot.Y) -
            axis * (longAxis ? pivot.Y : pivot.X) - normal * pivot.Z;
        // The retail VU adds transverse dimensions only to projected XY. Anchor and pivot use full XYZW.
        var transverseInPlane = transverse - Outward * Vector3.Dot(transverse, Outward);
        // ShortAxis (VU 1427–1433) uses +axis on kicks 0/1, -axis on 2/3; 0/2 use -transverse.
        return longAxis
            ? new ThawWorldzonePlacement(default, true, center, transverseInPlane * size.X, axis * size.Y)
            : new ThawWorldzonePlacement(default, true, center, transverseInPlane * size.Y, -axis * size.X);
    }
}

internal readonly record struct ThawWorldzonePlacement(
    Matrix4x4 Transform, bool FacesCamera, Vector3 Center, Vector3 HalfWidth, Vector3 HalfHeight)
{
    internal Vector3 Position(in Ps2Vertex vertex, int index) => FacesCamera
        ? Center + ((index & 1) == 0 ? -HalfWidth : HalfWidth) + ((index & 2) == 0 ? -HalfHeight : HalfHeight)
        : Vector3.Transform(vertex.Position, Transform);
}

internal readonly record struct ThawRasterVertex(int X, int Y, double Z, Vector2 UV, Vector4 Color,
    float SourceEyeDistance = 1, float Q = 0, float Fog = 255);
