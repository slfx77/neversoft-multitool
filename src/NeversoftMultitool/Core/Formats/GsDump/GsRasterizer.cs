// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

using System.Globalization;

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>The software rasterizer: points, triangles and sprites.</summary>
internal sealed class GsRasterizer
{
    /// <summary>Twice a triangle's signed area below which, in output pixels, it is not drawn.</summary>
    private const float MinimumTwiceArea = 0.0001f;

    /// <summary>The replay state.</summary>
    private readonly GsReplayState _state;

    /// <summary>The audit records.</summary>
    private readonly GsReplayAudit _audit;

    /// <summary>The pixel pipeline.</summary>
    private readonly GsPixelPipeline _pixels;

    /// <summary>The texture cache.</summary>
    private readonly GsTextureStore _textureStore;

    /// <summary>The frame buffer reads and the display.</summary>
    private readonly GsDisplayOutput _display;

    /// <summary>Creates the rasterizer over the replay state, with the collaborators it calls.</summary>
    internal GsRasterizer(
        GsReplayState state,
        GsReplayAudit audit,
        GsPixelPipeline pixels,
        GsTextureStore textureStore,
        GsDisplayOutput display)
    {
        _state = state;
        _audit = audit;
        _pixels = pixels;
        _textureStore = textureStore;
        _display = display;
    }

    /// <summary>Limits a pixel coordinate to 0 .. <paramref name="last" />; 0 wins when the range is empty.</summary>
    private static int LimitToOutput(int value, int last)
    {
        if (value > last)
        {
            value = last;
        }

        return value < 0 ? 0 : value;
    }

    /// <summary>
    ///     Draws a point: the pixel that contains the vertex position, with no half-pixel offset. The draw is
    ///     counted first; a pixel outside the scissor or the output is dropped without a material record.
    /// </summary>
    internal void RasterPoint(in GsVertex vertex)
    {
        _state.Render.DrawsSeen++;
        _state.Render.PointsDrawn++;

        var x = (int)MathF.Floor(vertex.X);
        var y = (int)MathF.Floor(vertex.Y);
        var context = _state.Regs.Context;
        var scissor = _state.ScissorRect(context);
        if (x < scissor.X0 || x > scissor.X1 || y < scissor.Y0 || y > scissor.Y1)
        {
            return;
        }

        if (x < 0 || y < 0 || x >= _state.Width || y >= _state.Height)
        {
            return;
        }

        var target = _audit.FrameTarget(context);
        var tex0 = context.Tex0;
        GsTexture? texture = null;
        if (_state.Regs.TextureEnabled)
        {
            texture = _textureStore.ResolveTexture(tex0);
            if (texture is null)
            {
                SkipMissingTexture("POINT", tex0, target, x, y, x, y, vertex, vertex, vertex, 1);
                return;
            }
        }

        NoteDrawApproximations(target);
        _audit.BeginMaterial("POINT", target, x, y, x, y, false, vertex, vertex, vertex, 1);
        _audit.CountFrameDraw(target);

        var pass = OpenDrawPass(context, target, texture, "POINT");
        var u = vertex.U;
        var v = vertex.V;
        if (!pass.FixedCoordinates && MathF.Abs(vertex.Q) >= GsPrimitiveAssembler.MinimumPerspectiveQ)
        {
            u /= vertex.Q;
            v /= vertex.Q;
        }

        var reachedWrite = _pixels.ShadePixel(
            pass,
            x,
            y,
            vertex.Z,
            vertex.R,
            vertex.G,
            vertex.B,
            vertex.A,
            vertex.Fog,
            u,
            v);
        if (!reachedWrite)
        {
            return;
        }

        _audit.CountFramePixels(target, tex0, 1, x, y, x, y);
        _pixels.DropOverwrittenTextures(target.Fbp);
        _display.MaybeSaveTarget(target);
    }

    /// <summary>
    ///     Draws a triangle with an inclusive fill rule: a pixel is covered when its centre has no negative
    ///     barycentric weight, so shared edges are drawn by both triangles (kept from the earlier interpreter to
    ///     match its reference images). A counted triangle adds to DrawsSeen and may save the render target; the
    ///     two halves of a sprite are not counted.
    /// </summary>
    internal void RasterTriangle(in GsVertex a, in GsVertex b, in GsVertex c, bool counted)
    {
        if (counted)
        {
            _state.Render.DrawsSeen++;
        }

        var denominator = (b.Y - c.Y) * (a.X - c.X) + (c.X - b.X) * (a.Y - c.Y);
        if (MathF.Abs(denominator) < MinimumTwiceArea)
        {
            return;
        }

        var context = _state.Regs.Context;
        var minX = LimitToOutput((int)MathF.Floor(Math.Min(a.X, Math.Min(b.X, c.X))), _state.Width - 1);
        var maxX = LimitToOutput((int)MathF.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X))), _state.Width - 1);
        var minY = LimitToOutput((int)MathF.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))), _state.Height - 1);
        var maxY = LimitToOutput((int)MathF.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y))), _state.Height - 1);
        var scissor = _state.ScissorRect(context);
        var x0 = Math.Max(scissor.X0, minX);
        var x1 = Math.Min(scissor.X1, maxX);
        var y0 = Math.Max(scissor.Y0, minY);
        var y1 = Math.Min(scissor.Y1, maxY);
        if (x0 > x1 || y0 > y1)
        {
            return;
        }

        var primitive = GsReplayAudit.PrimitiveNames[_state.Regs.PrimitiveType];
        var target = _audit.FrameTarget(context);
        var tex0 = context.Tex0;
        GsTexture? texture = null;
        if (_state.Regs.TextureEnabled)
        {
            texture = _textureStore.ResolveTexture(tex0);
            if (texture is null)
            {
                SkipMissingTexture(primitive, tex0, target, x0, y0, x1, y1, a, b, c, 3);
                return;
            }
        }

        NoteDrawApproximations(target);
        var material = _audit.BeginMaterial(primitive, target, x0, y0, x1, y1, false, a, b, c, 3);
        _audit.CountFrameDraw(target);
        var pass = OpenDrawPass(context, target, texture, "TRIANGLE");

        var reciprocal = 1f / denominator;
        double lowestZ = Math.Min(a.Z, Math.Min(b.Z, c.Z));
        double highestZ = Math.Max(a.Z, Math.Max(b.Z, c.Z));
        for (var y = y0; y <= y1; y++)
        {
            var py = y + 0.5f;
            for (var x = x0; x <= x1; x++)
            {
                var px = x + 0.5f;
                var w0 = ((b.Y - c.Y) * (px - c.X) + (c.X - b.X) * (py - c.Y)) * reciprocal;
                var w1 = ((c.Y - a.Y) * (px - c.X) + (a.X - c.X) * (py - c.Y)) * reciprocal;
                var w2 = 1f - w0 - w1;
                if (w0 < 0f || w1 < 0f || w2 < 0f)
                {
                    continue;
                }

                ShadeTrianglePixel(pass, a, b, c, x, y, w0, w1, w2, lowestZ, highestZ);
            }
        }

        _audit.CountFramePixels(target, tex0, pass.Pixels, pass.MinX, pass.MinY, pass.MaxX, pass.MaxY);
        if (pass.Pixels > 0)
        {
            _pixels.DropOverwrittenTextures(target.Fbp);
        }

        material.PixelsWritten += pass.Pixels;
        _state.Render.TrianglesDrawn++;
        if (counted)
        {
            _display.MaybeSaveTarget(target);
        }
    }

    /// <summary>
    ///     Interpolates one covered triangle pixel and runs it through the pixel pipeline. Depth is interpolated in
    ///     double precision, rounded half to even and limited to the vertices' range, kept from the earlier
    ///     interpreter because weights summing past one punched holes in equal-depth layers. Flat shading takes
    ///     its colour from the vertex that kicked the draw. S and T are divided by Q unless |Q| is tiny.
    /// </summary>
    private void ShadeTrianglePixel(
        GsDrawPass pass,
        in GsVertex a,
        in GsVertex b,
        in GsVertex c,
        int x,
        int y,
        float w0,
        float w1,
        float w2,
        double lowestZ,
        double highestZ)
    {
        var exactZ = a.Z * (double)w0 + b.Z * (double)w1 + c.Z * (double)w2;
        var z = (float)Math.Clamp(Math.Round(exactZ), lowestZ, highestZ);

        var (red, green, blue, alpha) = pass.GouraudShading
            ? (a.R * w0 + b.R * w1 + c.R * w2, a.G * w0 + b.G * w1 + c.G * w2,
                a.B * w0 + b.B * w1 + c.B * w2, a.A * w0 + b.A * w1 + c.A * w2)
            : ((float)c.R, c.G, c.B, c.A);
        var fog = pass.FogEnabled ? a.Fog * w0 + b.Fog * w1 + c.Fog * w2 : 255f;

        var u = a.U * w0 + b.U * w1 + c.U * w2;
        var v = a.V * w0 + b.V * w1 + c.V * w2;
        if (!pass.FixedCoordinates)
        {
            var q = a.Q * w0 + b.Q * w1 + c.Q * w2;
            if (MathF.Abs(q) >= GsPrimitiveAssembler.MinimumPerspectiveQ)
            {
                u /= q;
                v /= q;
            }
        }

        _pixels.ShadePixel(pass, x, y, z, red, green, blue, alpha, fog, u, v);
    }

    /// <summary>
    ///     Draws a sprite as two triangles. With flat shading both halves use the second vertex's colour.
    ///     The sprite counts one draw and saves the render target once.
    /// </summary>
    internal void RasterSprite(in GsVertex a, in GsVertex b)
    {
        _state.Render.DrawsSeen++;
        _state.Render.SpritesDrawn++;

        var topLeft = _state.Regs.GouraudShading ? a : a with { R = b.R, G = b.G, B = b.B, A = b.A };
        var topRight = topLeft with { X = b.X, Z = b.Z, U = b.U, Q = b.Q };
        var bottomLeft = topLeft with { Y = b.Y, Z = b.Z, V = b.V, Q = b.Q };
        RasterTriangle(topLeft, topRight, bottomLeft, counted: false);
        RasterTriangle(bottomLeft, topRight, b, counted: false);
        _display.MaybeSaveTarget(_audit.FrameTarget(_state.Regs.Context));
    }

    /// <summary>
    ///     Records a textured draw whose texture could not be resolved: a decode miss, a missing-texture row, a
    ///     material draw flagged missing and the unsupported state. The draw is skipped, not drawn untextured.
    /// </summary>
    private void SkipMissingTexture(
        string primitive,
        ulong tex0,
        GsFrameTarget target,
        int minX,
        int minY,
        int maxX,
        int maxY,
        in GsVertex a,
        in GsVertex b,
        in GsVertex c,
        int vertexCount)
    {
        _state.Render.TextureDecodeMisses++;
        _audit.CountMissingTexture(tex0, target, minX, minY, maxX, maxY);
        _audit.BeginMaterial(primitive, target, minX, minY, maxX, maxY, true, a, b, c, vertexCount);
        _audit.Unsupported("textured_draw_skipped_missing_texture");
    }

    /// <summary>
    ///     Notes, once per drawn point or triangle, that blending (PRIM.ABE) is approximated and that the frame
    ///     buffer's format (FRAME.PSM) is not one this replay writes; the draw goes on in both cases.
    /// </summary>
    private void NoteDrawApproximations(GsFrameTarget target)
    {
        if (_state.Regs.BlendEnabled)
        {
            _audit.Approximation("gs_alpha_blend_approximated");
        }

        if (!GsGifInterpreter.IsFramebufferPsmSupported(target.Psm))
        {
            _audit.Unsupported("framebuffer_psm_0x" + target.Psm.ToString("X2", CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Gathers what every pixel of one point or triangle reads, at the moment the draw starts.</summary>
    private GsDrawPass OpenDrawPass(GsDrawingContext context, GsFrameTarget target, GsTexture? texture, string label)
    {
        return new GsDrawPass(
            context,
            target,
            texture,
            _pixels.DepthBufferFor(context.Zbuf),
            label,
            _state.Regs.TextureEnabled,
            _state.Regs.FogEnabled,
            _state.Regs.BlendEnabled,
            _state.Regs.FixedTextureCoordinates)
        {
            GouraudShading = _state.Regs.GouraudShading
        };
    }
}
