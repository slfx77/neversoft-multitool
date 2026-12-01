// SPDX-License-Identifier: 0BSD
using System.Buffers;
using System.Numerics;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Inspection of an original WorldZone. All draws share the same GS color and Z storage.</summary>
internal static class ThawWorldzoneRasterizer
{
    internal static ThawWorldzoneFrame Render(Ps2WorldzonePreparedScene scene, int size, float azimuth,
        float elevation, CancellationToken token, ThawWorldzonePerspective? camera = null, bool skyBackground = false,
        uint gameTimeMilliseconds = 0) =>
        RenderScene(scene, size, azimuth, elevation, camera, skyBackground, gameTimeMilliseconds, trace: null, token);

    internal static ThawWorldzonePixelTrace TracePixel(Ps2WorldzonePreparedScene scene, int size, float azimuth,
        float elevation, int x, int y, CancellationToken token, ThawWorldzonePerspective? camera = null,
        bool skyBackground = false, uint gameTimeMilliseconds = 0)
    {
        var trace = new ThawWorldzonePixelTrace(x, y);
        _ = RenderScene(scene, size, azimuth, elevation, camera, skyBackground, gameTimeMilliseconds, trace, token);
        return trace;
    }

    private static ThawWorldzoneFrame RenderScene(Ps2WorldzonePreparedScene scene, int size, float azimuth,
        float elevation, ThawWorldzonePerspective? camera, bool skyBackground,
        uint gameTimeMilliseconds, ThawWorldzonePixelTrace? trace, CancellationToken token)
    {
        var view = camera?.CreateView(scene.CoordinateScale) ?? ThawWorldzoneView.Fit(scene, size, azimuth, elevation, token);
        if (trace is not null && ((uint)trace.X >= (uint)view.Width || (uint)trace.Y >= (uint)view.Height))
        {
            throw new ArgumentOutOfRangeException(nameof(trace), "The pixel is outside the WorldZone viewport.");
        }
        var frame = new ThawWorldzoneFrame(view.Width, view.Height, trace);
        if (skyBackground)
        {
            if (camera is null || scene.Sky is not { } sky)
            {
                throw new InvalidDataException("The sky backdrop requires a perspective camera and the original level sky.");
            }
            var skyCamera = camera.ForSky();
            Draw(frame, sky.Draws, skyCamera.CreateView(scene.CoordinateScale), skyCamera, sky.Colour, null, 0, token);
            // This inspection mode puts the sky behind the world irrespective of streaming completion order.
            frame.ClearDepth();
        }
        Draw(frame, scene.Draws, view, camera, null, scene.Fog, gameTimeMilliseconds, token);
        frame.CompleteTrace();
        return frame;
    }

    private static void Draw(ThawWorldzoneFrame frame, IReadOnlyList<Ps2WorldzonePreparedDraw> draws,
        ThawWorldzoneView view, ThawWorldzonePerspective? camera, uint? skyColour, Ps2WorldzoneFog? sceneFog,
        uint gameTimeMilliseconds, CancellationToken token)
    {
        var scratch = camera == null ? ArrayPool<ThawRasterVertex>.Shared.Rent(draws.Max(draw => draw.Vertices.Length)) : null;
        try
        {
            // Files contain the source traversal. The compatibility export's guessed blend-class
            // order would move mask writers past consumers and cannot reconstruct the runtime DMA list.
            foreach (var draw in draws)
            {
                token.ThrowIfCancellationRequested();
                var state = draw.State;
                var attributes = state.Prmodecont switch
                {
                    { } mode when (mode & 1) == 0 => state.Prmode,
                    _ => state.Prim
                };
                // A level stream can omit state supplied by the game's render loop. Fall back to the
                // retained texture binding, blend equation and inspection depth in that case.
                var textured = attributes is { } prim ? (prim & 16) != 0 :
                    draw.Texture != null || state.Tex0.HasValue || state.TextureChecksum is > 0;
                if (textured && draw.Texture is null)
                {
                    frame.MissingTextureDraws++;
                    continue;
                }
                frame.BeginDraw(draw, skyColour.HasValue);
                var texture = textured ? draw.Texture : null;
                var blended = attributes is { } attrib ? (attrib & 64) != 0 : state.Alpha.HasValue;
                var gouraud = attributes is not { } modeBits || (modeBits & 8) != 0;
                var fog = camera?.ResolveFog(draw, sceneFog);
                var shader = new ThawWorldzoneFragment(state.Tex0 ?? 0, state.Tex1 ?? 0, state.Clamp ?? 0,
                    state.Alpha ?? 0, state.Test ?? 0x50000, state.Frame ?? 0, blended,
                    ((state.Zbuf ?? 0) & (1UL << 32)) == 0, texture, fog?.Fog.Rgb);
                var placement = view.GetPlacement(draw);
                var uvOffset = draw.UvMotion?.Sample(gameTimeMilliseconds) ?? Vector2.Zero;
                var vertices = draw.Vertices.Span;
                var tint = (skyColour ?? draw.SectorColour) is { } rgb
                    ? Ps2WorldzoneVertexColour.FromSector(rgb)
                    : Ps2WorldzoneVertexColour.FromNode((draw.NodeFlags & 16) != 0 ? draw.NodeColour : 0x80808080u,
                        draw.Billboard is { HasRetailDispatch: true });
                if (camera != null)
                {
                    camera.Draw(frame, draw, placement, tint, view.CoordinateScale, shader, texture, gouraud, token, fog, uvOffset);
                    continue;
                }
                var projected = scratch!.AsSpan(0, vertices.Length);
                var reflection = view.GetReflection(draw);
                for (var i = 0; i < vertices.Length; i++)
                {
                    var vertex = view.Project(placement.Position(vertices[i], i), vertices[i]);
                    projected[i] = vertex with
                    {
                        UV = reflection?.Coordinates(vertices[i].Position, i) ?? vertex.UV + uvOffset,
                        Color = tint.Apply(vertex.Color)
                    };
                }
                var indices = draw.Indices.Span;
                var singleSided = ThawWorldzoneKickCulling.IsEligible(draw);
                for (var i = 0; i < indices.Length; i += 3)
                {
                    if ((i & 1023) == 0)
                    {
                        token.ThrowIfCancellationRequested();
                    }
                    var kick = indices[i + 2];
                    if (singleSided && kick >= 2 &&
                        ThawWorldzoneKickCulling.RejectOrthographic(projected[kick - 2], projected[kick - 1],
                            projected[kick], vertices[kick].SourcePositionW))
                    {
                        continue;
                    }
                    frame.DrawTriangle(projected[indices[i]], projected[indices[i + 1]], projected[kick],
                        shader, texture, gouraud, token);
                }
            }
            token.ThrowIfCancellationRequested();
        }
        finally
        {
            if (scratch != null)
            {
                ArrayPool<ThawRasterVertex>.Shared.Return(scratch);
            }
        }
    }
}

/// <summary>Scan-converts on a 1/16-pixel grid. The top-left rule assigns a shared edge to exactly one primitive.</summary>
internal sealed class ThawWorldzoneFrame(int width, int height, ThawWorldzonePixelTrace? trace = null)
{
    private readonly uint[] _color = new uint[trace is null ? checked(width * height) : 1];
    private readonly uint[] _depth = new uint[trace is null ? checked(width * height) : 1];
    private readonly bool[] _covered = new bool[trace is null ? checked(width * height) : 1];

    internal int Width => width;
    internal int Height => height;
    internal int MissingTextureDraws { get; set; }

    internal void ClearDepth() => Array.Clear(_depth);

    internal void BeginDraw(Ps2WorldzonePreparedDraw draw, bool isSky) => trace?.BeginDraw(draw, isSky);

    internal void CompleteTrace() => trace?.Complete(_color[0], _depth[0], MissingTextureDraws);

    internal byte[] ReadDisplay()
    {
        if (trace is not null)
        {
            throw new InvalidOperationException("A one-pixel trace has no display buffer.");
        }

        var rgba = new byte[checked(_color.Length * 4)];
        for (var i = 0; i < _color.Length; i++)
        {
            var pixel = _color[i];
            rgba[4 * i] = (byte)pixel;
            rgba[4 * i + 1] = (byte)(pixel >> 8);
            rgba[4 * i + 2] = (byte)(pixel >> 16);
            // GS destination alpha participates in subsequent draws. Scanout presents the resulting RGB.
            rgba[4 * i + 3] = _covered[i] ? (byte)255 : (byte)0;
        }
        return rgba;
    }

    internal void DrawTriangle(ThawRasterVertex a, ThawRasterVertex b, ThawRasterVertex c,
        ThawWorldzoneFragment shader, GsTexture? texture, bool gouraud, CancellationToken token)
    {
        var flat = Pack(c.Color);
        var area = Edge(a, b, c.X, c.Y);
        if (area == 0)
        {
            return;
        }
        if (area < 0)
        {
            (b, c) = (c, b);
            area = -area;
        }
        var x0 = Math.Max(0, (Math.Min(a.X, Math.Min(b.X, c.X)) + 7) >> 4);
        var y0 = Math.Max(0, (Math.Min(a.Y, Math.Min(b.Y, c.Y)) + 7) >> 4);
        var x1 = Math.Min(width - 1, (Math.Max(a.X, Math.Max(b.X, c.X)) - 8) >> 4);
        var y1 = Math.Min(height - 1, (Math.Max(a.Y, Math.Max(b.Y, c.Y)) - 8) >> 4);
        if (trace is { } pixel)
        {
            x0 = Math.Max(x0, pixel.X);
            y0 = Math.Max(y0, pixel.Y);
            x1 = Math.Min(x1, pixel.X);
            y1 = Math.Min(y1, pixel.Y);
        }

        if (x1 < x0 || y1 < y0)
        {
            return;
        }
        var ab = new EdgeStep(a, b);
        var bc = new EdgeStep(b, c);
        var ca = new EdgeStep(c, a);
        var rowB = Edge(c, a, 16 * x0 + 8, 16 * y0 + 8);
        var rowC = Edge(a, b, 16 * x0 + 8, 16 * y0 + 8);
        double invArea = 1d / area;
        var perspective = a.Q > 0;
        var uvA = perspective ? a.UV * a.Q : a.UV;
        var uvB = (perspective ? b.UV * b.Q : b.UV) - uvA;
        var uvC = (perspective ? c.UV * c.Q : c.UV) - uvA;
        var colorB = b.Color - a.Color;
        var colorC = c.Color - a.Color;
        var fogB = b.Fog - a.Fog;
        var fogC = c.Fog - a.Fog;
        var eyeB = b.SourceEyeDistance - a.SourceEyeDistance;
        var eyeC = c.SourceEyeDistance - a.SourceEyeDistance;
        var pixelArea = (float)invArea;
        var minifying = false;
        var dx = Vector2.Zero;
        var dy = Vector2.Zero;
        var qB = b.Q - a.Q;
        var qC = c.Q - a.Q;
        var qDx = (qB * ca.Dx + qC * ab.Dx) * pixelArea;
        var qDy = (qB * ca.Dy + qC * ab.Dy) * pixelArea;
        if (texture != null)
        {
            var texels = new Vector2(texture.Width, texture.Height);
            dx = (uvB * ca.Dx + uvC * ab.Dx) * pixelArea;
            dy = (uvB * ca.Dy + uvC * ab.Dy) * pixelArea;
            minifying = Math.Max((texels * dx).LengthSquared(), (texels * dy).LengthSquared()) > 1;
        }
        for (var y = y0; y <= y1; y++, rowB += ca.Dy, rowC += ab.Dy)
        {
            if ((y & 31) == 0)
            {
                token.ThrowIfCancellationRequested();
            }
            var edgeB = rowB;
            var edgeC = rowC;
            var index = trace is null ? y * width + x0 : 0;
            for (var x = x0; x <= x1; x++, edgeB += ca.Dx, edgeC += ab.Dx, index++)
            {
                if (edgeB < ca.Minimum || edgeC < ab.Minimum || area - edgeB - edgeC < bc.Minimum)
                {
                    continue;
                }
                var wb = edgeB * invArea;
                var wc = edgeC * invArea;
                var uv = uvA + uvB * (float)wb + uvC * (float)wc;
                var q = perspective ? (float)(a.Q + qB * wb + qC * wc)
                    : 1f / (a.SourceEyeDistance + eyeB * (float)wb + eyeC * (float)wc);
                if (perspective)
                {
                    uv /= q;
                    if (texture != null)
                    {
                        var texels = new Vector2(texture.Width, texture.Height);
                        var texelDx = texels * (dx - uv * qDx);
                        var texelDy = texels * (dy - uv * qDy);
                        minifying = Math.Max(texelDx.LengthSquared(), texelDy.LengthSquared()) > q * q;
                    }
                }
                var color = gouraud ? Pack(a.Color + colorB * (float)wb + colorC * (float)wc) : flat;
                var depth = (uint)Math.Round(a.Z + wb * (b.Z - a.Z) + wc * (c.Z - a.Z));
                var fog = (float)(a.Fog + fogB * wb + fogC * wc);
                var writes = trace is null
                    ? shader.Shade(uv.X, uv.Y, color, depth, ref _color[index], ref _depth[index], minifying, q, fog)
                    : TraceShade(trace, shader, uv, color, depth, minifying, q, fog);
                if ((writes & WorldzoneWrites.Rgb) != 0)
                {
                    _covered[index] = true;
                }
            }
        }
    }

    private WorldzoneWrites TraceShade(ThawWorldzonePixelTrace pixel, ThawWorldzoneFragment shader, Vector2 uv,
        uint color, uint depth, bool minifying, float q, float fog)
    {
        var previousColor = _color[0];
        var previousDepth = _depth[0];
        var source = pixel.CanRetainSample
            ? shader.TraceSourceRgba(uv.X, uv.Y, color, depth, previousColor, previousDepth, minifying, q, fog)
            : null;
        var writes = shader.Shade(uv.X, uv.Y, color, depth, ref _color[0], ref _depth[0], minifying, q, fog);
        pixel.Record(uv, q, fog, color, source, depth, previousColor, previousDepth, _color[0], _depth[0], writes);
        return writes;
    }

    private static uint Pack(Vector4 c)
    {
        return (uint)Math.Clamp(c.X, 0, 255) | ((uint)Math.Clamp(c.Y, 0, 255) << 8)
            | ((uint)Math.Clamp(c.Z, 0, 255) << 16) | ((uint)Math.Clamp(c.W, 0, 255) << 24);
    }

    private static long Edge(in ThawRasterVertex a, in ThawRasterVertex b, int x, int y) =>
        (long)(b.X - a.X) * (y - a.Y) - (long)(b.Y - a.Y) * (x - a.X);

    private readonly struct EdgeStep(ThawRasterVertex a, ThawRasterVertex b)
    {
        internal int Dx { get; } = 16 * (a.Y - b.Y);
        internal int Dy { get; } = 16 * (b.X - a.X);
        internal int Minimum { get; } = b.Y < a.Y || b.Y == a.Y && b.X > a.X ? 0 : 1;
    }
}
