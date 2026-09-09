using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.GsDump;

internal sealed partial class GsGifInterpreter
{
    private void ProcessPackedXyz(ReadOnlySpan<byte> qword, bool xyzf, bool forceNoKick = false)
    {
        var rawX = BinaryPrimitives.ReadUInt16LittleEndian(qword);
        var rawY = BinaryPrimitives.ReadUInt16LittleEndian(qword[4..]);
        var z = BinaryPrimitives.ReadUInt32LittleEndian(qword[8..]);
        if (xyzf)
        {
            z &= 0x00FFFFFF;
            _state.Fog = (byte)((BinaryPrimitives.ReadUInt32LittleEndian(qword[12..]) >> 4) & 0xFF);
        }

        var noKick = forceNoKick || (BinaryPrimitives.ReadUInt32LittleEndian(qword[12..]) & 0x8000) != 0;
        ProcessXyz(rawX, rawY, z, noKick);
    }

    private void ProcessXyz(ulong value, bool xyzf, bool forceNoKick = false)
    {
        var rawX = (int)(value & 0xFFFF);
        var rawY = (int)((value >> 16) & 0xFFFF);
        var z = xyzf ? (uint)((value >> 32) & 0x00FFFFFF) : (uint)(value >> 32);
        if (xyzf)
        {
            _state.Fog = (byte)(value >> 56);
        }

        ProcessXyz(rawX, rawY, z, forceNoKick);
    }

    private void ProcessXyz(int rawX, int rawY, uint z, bool noKick)
    {
        _gifAudit.XyzWriteCount++;
        var primName = PrimitiveNames[Math.Clamp(_state.PrimType, 0, 7)];
        AddCount(_gifAudit.XyzWritesByPrimitive, primName);
        AddCount(_xyzByTex0, _state.Context.Tex0);

        var (screenX, screenY) = Project(rawX, rawY);
        var vertex = new GsVertex(
            screenX,
            screenY,
            z,
            _state.ColorR,
            _state.ColorG,
            _state.ColorB,
            _state.ColorA,
            CurrentU(),
            CurrentV(),
            CurrentQ(),
            _state.Fog,
            noKick);

        _options.DrawVertexSink?.Invoke(new GsDrawVertexInfo(
            (int)_gifAudit.GifTagCount,
            _currentVsync,
            _state.Context.Tex0,
            _state.PrimType,
            screenX,
            screenY,
            z,
            _state.Fst ? CurrentU() : _state.S,
            _state.Fst ? CurrentV() : _state.T,
            CurrentQ(),
            noKick));

        EmitVertex(vertex);
    }

    private (float X, float Y) Project(int rawX, int rawY)
    {
        var ofx = (int)(_state.Context.XyOffset & 0xFFFF);
        var ofy = (int)((_state.Context.XyOffset >> 32) & 0xFFFF);
        return ((rawX - ofx) / 16f * _options.CoordinateScaleX, (rawY - ofy) / 16f * _options.CoordinateScaleY);
    }

    private float CurrentU()
    {
        if (_state.Fst)
        {
            var width = Math.Max(1, 1 << (int)((_state.Context.Tex0 >> 26) & 0xF));
            return _state.U / 16f / width;
        }

        return _state.S;
    }

    private float CurrentV()
    {
        if (_state.Fst)
        {
            var height = Math.Max(1, 1 << (int)((_state.Context.Tex0 >> 30) & 0xF));
            return _state.V / 16f / height;
        }

        return _state.T;
    }

    private float CurrentQ()
    {
        return _state.Fst ? 1f : _state.Q;
    }

    // Projected coordinates originate from the same integer GS fixed-point values,
    // so exact equality is required to identify deliberate strip-restart vertices.
#pragma warning disable S1244
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "CompareOfFloatsByEqualityOperator",
        Justification = "Identical projected GS fixed-point coordinates mark intentional strip restarts; tolerances would change rasterization.")]
    private static bool IsDegenerateXy(GsVertex a, GsVertex b, GsVertex c)
    {
        // Compare in fixed-point screen-space (PCSX2 uses integer XY pre-offset for this cull).
        // Using float equality at this scale is fine because Project() produces deterministic
        // values from the same integer source.
        return (a.X == b.X && a.Y == b.Y)
               || (a.X == c.X && a.Y == c.Y)
               || (b.X == c.X && b.Y == c.Y);
    }
#pragma warning restore S1244

    private void EmitVertex(GsVertex vertex)
    {
        switch (_state.PrimType)
        {
            case 0:
                if (!vertex.NoKick)
                {
                    DrawPoint(vertex);
                }

                break;
            case 3:
                _state.PrimitiveVertices.Add(vertex);
                if (_state.PrimitiveVertices.Count == 3)
                {
                    if (!_state.PrimitiveVertices.Any(static v => v.NoKick))
                    {
                        DrawTriangle(_state.PrimitiveVertices[0], _state.PrimitiveVertices[1],
                            _state.PrimitiveVertices[2]);
                    }

                    _state.PrimitiveVertices.Clear();
                }

                break;
            case 4:
                _state.PrimitiveVertices.Add(vertex);
                if (_state.PrimitiveVertices.Count >= 3 && !vertex.NoKick)
                {
                    var n = _state.PrimitiveVertices.Count;
                    var v0 = _state.PrimitiveVertices[n - 3];
                    var v1 = _state.PrimitiveVertices[n - 2];
                    var v2 = _state.PrimitiveVertices[n - 1];
                    // Cull degenerate triangles (two vertices share the same XY). HUD font strips use
                    // this to restart between glyphs: a XYZ3 vertex with the same XY as a neighbour
                    // collapses the bridging triangle to zero area, which the PS2 GS culls. Without
                    // this cull, the bridge interpolates UV across atlas regions and scrambles text
                    // (e.g. SPECIAL / score meters).
                    if (!IsDegenerateXy(v0, v1, v2))
                    {
                        if ((n & 1) == 1)
                        {
                            DrawTriangle(v0, v1, v2);
                        }
                        else
                        {
                            DrawTriangle(v1, v0, v2);
                        }
                    }
                }

                break;
            case 5:
                _state.PrimitiveVertices.Add(vertex);
                if (_state.PrimitiveVertices.Count >= 3 && !vertex.NoKick)
                {
                    var n = _state.PrimitiveVertices.Count;
                    var v0 = _state.PrimitiveVertices[0];
                    var v1 = _state.PrimitiveVertices[n - 2];
                    var v2 = _state.PrimitiveVertices[n - 1];
                    if (!IsDegenerateXy(v0, v1, v2))
                    {
                        DrawTriangle(v0, v1, v2);
                    }
                }

                break;
            case 6:
                _state.PrimitiveVertices.Add(vertex);
                if (_state.PrimitiveVertices.Count == 2)
                {
                    if (!_state.PrimitiveVertices.Any(static v => v.NoKick))
                    {
                        DrawSprite(_state.PrimitiveVertices[0], _state.PrimitiveVertices[1]);
                    }

                    _state.PrimitiveVertices.Clear();
                }

                break;
            default:
                NoteUnsupported($"primitive_{PrimitiveNames[Math.Clamp(_state.PrimType, 0, 7)].ToLowerInvariant()}");
                break;
        }
    }

    private void DrawPoint(GsVertex vertex)
    {
        _renderAudit.DrawsSeen++;
        _renderAudit.PointsDrawn++;

        var context = _state.Context;
        var framebufferTarget = DecodeFramebufferTarget(context);
        var scissor = DecodeScissor(context);
        var x = (int)MathF.Floor(vertex.X);
        var y = (int)MathF.Floor(vertex.Y);
        if (x < scissor.X0 || x > scissor.X1 || y < scissor.Y0 || y > scissor.Y1 ||
            x < 0 || x >= _options.Width || y < 0 || y >= _options.Height)
        {
            return;
        }

        var texture = _state.Tme ? ResolveTexture(context.Tex0) : null;
        if (_state.Tme && texture == null)
        {
            _renderAudit.TextureDecodeMisses++;
            RecordMissingTextureDraw(context.Tex0, framebufferTarget, x, y, x, y);
            BeginMaterialDraw("POINT", framebufferTarget, x, y, x, y, true, vertex, default, default, 1);
            NoteUnsupported("textured_draw_skipped_missing_texture");
            return;
        }

        if (_state.Abe)
        {
            NoteApproximation("gs_alpha_blend_approximated");
        }

        if (!IsFramebufferPsmSupported(framebufferTarget.Psm))
        {
            NoteUnsupported($"framebuffer_psm_0x{framebufferTarget.Psm:X2}");
        }

        var material = BeginMaterialDraw("POINT", framebufferTarget, x, y, x, y, false, vertex, default, default, 1);
        RecordFramebufferDraw(framebufferTarget);
        var depthBuffer = GetDepthBuffer(context);
        var idx = y * _options.Width + x;
        if (!PassesDepth(vertex.Z, idx, context, depthBuffer))
        {
            _renderAudit.DepthRejectedPixels++;
            return;
        }

        var sample = Sample(
            context,
            texture,
            PointTextureCoordinate(vertex.U, vertex.Q),
            PointTextureCoordinate(vertex.V, vertex.Q));
        if (_state.Tme)
        {
            if (_state.Fst)
            {
                _renderAudit.FixedTexturePixels++;
            }
            else
            {
                _renderAudit.PerspectiveTexturePixels++;
            }
        }

        CombineTextureFunction(context, sample, vertex.R, vertex.G, vertex.B, vertex.A,
            out var srcR, out var srcG, out var srcB, out var srcA);
        if (_state.Fge)
        {
            ApplyFog(vertex.Fog, ref srcR, ref srcG, ref srcB);
        }

        var alphaTest = EvaluateAlphaTest(srcA, context);
        if (alphaTest != GsAlphaTestResult.Pass)
        {
            _renderAudit.AlphaFailedPixels++;
            RecordAlphaFailure(context.Tex0, framebufferTarget, alphaTest, x, y);
            switch (alphaTest)
            {
                case GsAlphaTestResult.FailFramebufferOnly:
                    _renderAudit.AlphaFailFramebufferOnlyPixels++;
                    break;
                case GsAlphaTestResult.FailZBufferOnly:
                    _renderAudit.AlphaFailZBufferOnlyPixels++;
                    if (!ZWriteMasked(context))
                    {
                        depthBuffer[idx] = vertex.Z;
                        WriteDepthToVram(context, x, y, vertex.Z);
                    }

                    return;
                case GsAlphaTestResult.FailRgbOnly:
                    _renderAudit.AlphaFailRgbOnlyPixels++;
                    break;
                default:
                    return;
            }
        }

        if (alphaTest == GsAlphaTestResult.Pass && !ZWriteMasked(context))
        {
            depthBuffer[idx] = vertex.Z;
            WriteDepthToVram(context, x, y, vertex.Z);
        }

        var p = idx * 4;
        var extraFbmsk = alphaTest == GsAlphaTestResult.FailRgbOnly
            ? AlphaWriteMaskForPsm(framebufferTarget.Psm)
            : 0u;
        var probe = ShouldProbe(x, y, framebufferTarget);
        GsSample written;
        GsSample? preBlendDst = null;
        if (_state.Abe)
        {
            if (probe && TryReadFramebufferPixel(framebufferTarget, x, y, out var dstSample))
            {
                preBlendDst = dstSample;
            }

            var blended = BlendPixel(context, framebufferTarget, x, y, p, srcR, srcG, srcB, srcA);
            written = WriteFramebufferPixel(
                framebufferTarget,
                context,
                x,
                y,
                ClampByte(blended.R),
                ClampByte(blended.G),
                ClampByte(blended.B),
                ClampByte(blended.A),
                extraFbmsk);
        }
        else
        {
            written = WriteFramebufferPixel(
                framebufferTarget,
                context,
                x,
                y,
                ClampByte(srcR),
                ClampByte(srcG),
                ClampByte(srcB),
                ClampByte(srcA),
                extraFbmsk);
        }

        // Per-FBP isolation: the rasterizer no longer writes a screen-space pixels[]
        // buffer here. The post-blend RGBA already landed in the per-(FBP,FBW,PSM)
        // surface via WriteFramebufferPixel → renderTargetCache.WritePixel. pixels[]
        // is now populated only by PCRTC composition at frame end (Present.cs), so
        // the magenta-strip pattern (a draw to FBP=11200 stomping the FBP=0 main
        // scene at screen Y=0..50) no longer happens — the two FBPs stay separate
        // until PCRTC composes them with proper source-rect / dest-pos mapping.
        if (probe)
        {
            EmitPixelProbe(x, y, "POINT", framebufferTarget, context, _state.Tme, sample,
                vertex.R, vertex.G, vertex.B, vertex.A, srcR, srcG, srcB, srcA, vertex.Z, preBlendDst, written);
        }

        _ = p;
        _renderAudit.PixelsTouched++;
        material.PixelsWritten++;
        RecordFramebufferPixels(framebufferTarget, context.Tex0, 1, x, y, x, y);
        InvalidateTextureCacheForFramebufferWrite(framebufferTarget);
        MaybeSaveDrawRt(framebufferTarget);
    }

    private void DrawSprite(GsVertex a, GsVertex b)
    {
        _renderAudit.DrawsSeen++;
        _renderAudit.SpritesDrawn++;
        var v0 = a;
        var v1 = new GsVertex(b.X, a.Y, b.Z, a.R, a.G, a.B, a.A, b.U, a.V, b.Q, a.Fog, false);
        var v2 = new GsVertex(a.X, b.Y, b.Z, a.R, a.G, a.B, a.A, a.U, b.V, b.Q, a.Fog, false);
        var v3 = b;
        DrawTriangle(v0, v1, v2, false);
        DrawTriangle(v2, v1, v3, false);
        MaybeSaveDrawRt(DecodeFramebufferTarget(_state.Context));
    }

    private void DrawTriangle(GsVertex a, GsVertex b, GsVertex c, bool countDraw = true)
    {
        if (countDraw)
        {
            _renderAudit.DrawsSeen++;
        }

        var denom = (b.Y - c.Y) * (a.X - c.X) + (c.X - b.X) * (a.Y - c.Y);
        if (MathF.Abs(denom) < 0.0001f)
        {
            return;
        }

        var minX = MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X)));
        var maxX = MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X)));
        var minY = MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)));
        var maxY = MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)));
        var context = _state.Context;
        var framebufferTarget = DecodeFramebufferTarget(context);
        var scissor = DecodeScissor(context);
        var x0 = Math.Max(scissor.X0, Math.Clamp((int)minX, 0, _options.Width - 1));
        var x1 = Math.Min(scissor.X1, Math.Clamp((int)maxX, 0, _options.Width - 1));
        var y0 = Math.Max(scissor.Y0, Math.Clamp((int)minY, 0, _options.Height - 1));
        var y1 = Math.Min(scissor.Y1, Math.Clamp((int)maxY, 0, _options.Height - 1));
        if (x0 > x1 || y0 > y1)
        {
            return;
        }

        var primitiveName = PrimitiveNames[Math.Clamp(_state.PrimType, 0, 7)];
        var invDenom = 1f / denom;
        var texture = _state.Tme ? ResolveTexture(context.Tex0) : null;
        if (_state.Tme && texture == null)
        {
            _renderAudit.TextureDecodeMisses++;
            RecordMissingTextureDraw(context.Tex0, framebufferTarget, x0, y0, x1, y1);
            BeginMaterialDraw(primitiveName, framebufferTarget, x0, y0, x1, y1, true, a, b, c, 3);
            NoteUnsupported("textured_draw_skipped_missing_texture");
            return;
        }

        if (_state.Abe)
        {
            NoteApproximation("gs_alpha_blend_approximated");
        }

        if (!IsFramebufferPsmSupported(framebufferTarget.Psm))
        {
            NoteUnsupported($"framebuffer_psm_0x{framebufferTarget.Psm:X2}");
        }

        var material = BeginMaterialDraw(primitiveName, framebufferTarget, x0, y0, x1, y1, false, a, b, c, 3);
        RecordFramebufferDraw(framebufferTarget);
        var depthBuffer = GetDepthBuffer(context);
        var zMin = (double)Math.Min(a.Z, Math.Min(b.Z, c.Z));
        var zMax = (double)Math.Max(a.Z, Math.Max(b.Z, c.Z));
        long pixelsWritten = 0;
        var writeMinX = _options.Width;
        var writeMinY = _options.Height;
        var writeMaxX = -1;
        var writeMaxY = -1;
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var px = x + 0.5f;
                var py = y + 0.5f;
                var w0 = ((b.Y - c.Y) * (px - c.X) + (c.X - b.X) * (py - c.Y)) * invDenom;
                var w1 = ((c.Y - a.Y) * (px - c.X) + (a.X - c.X) * (py - c.Y)) * invDenom;
                var w2 = 1f - w0 - w1;
                if (w0 < 0 || w1 < 0 || w2 < 0)
                {
                    continue;
                }

                // Interpolate Z in double precision then round to the integer the GS
                // depth buffer actually stores. float32 cannot represent consecutive
                // integers past 2^24, so single-precision interpolation of a flat Z at
                // the 24-bit ceiling jitters by ±1-2 — enough to make equal-Z HUD
                // overlays (drawn at z≈0xFFFFFF) randomly fail the GEQUAL depth test
                // against the layer beneath, punching scattered holes in the SPECIAL/
                // speedometer meter. Rounding the double-precision result keeps equal-Z
                // layers exactly equal (and matches the integer GS z-buffer semantics).
                // Clamp to the vertex extremes: barycentric interpolation is a convex
                // combination, so the true result can never leave [min(zv), max(zv)].
                // Float weights can sum to slightly over 1.0 (half an ulp), and at the
                // 24-bit ceiling that overshoot rounds 16777215 -> 16777216 — a value no
                // vertex holds — making later equal-Z HUD layers fail GEQUAL on a lattice
                // of pixels (scattered black holes in the SPECIAL-orb / meter stack).
                var z = (float)Math.Clamp(
                    Math.Round((double)a.Z * w0 + (double)b.Z * w1 + (double)c.Z * w2), zMin, zMax);
                var idx = y * _options.Width + x;
                if (!PassesDepth(z, idx, context, depthBuffer))
                {
                    _renderAudit.DepthRejectedPixels++;
                    continue;
                }

                var sample = Sample(
                    context,
                    texture,
                    InterpolateTextureCoordinate(a.U, b.U, c.U, a.Q, b.Q, c.Q, w0, w1, w2),
                    InterpolateTextureCoordinate(a.V, b.V, c.V, a.Q, b.Q, c.Q, w0, w1, w2));
                if (_state.Tme)
                {
                    if (_state.Fst)
                    {
                        _renderAudit.FixedTexturePixels++;
                    }
                    else
                    {
                        _renderAudit.PerspectiveTexturePixels++;
                    }
                }

                var vr = a.R * w0 + b.R * w1 + c.R * w2;
                var vg = a.G * w0 + b.G * w1 + c.G * w2;
                var vb = a.B * w0 + b.B * w1 + c.B * w2;
                var va = a.A * w0 + b.A * w1 + c.A * w2;
                CombineTextureFunction(context, sample, vr, vg, vb, va,
                    out var srcR, out var srcG, out var srcB, out var srcA);
                if (_state.Fge)
                {
                    var fog = a.Fog * w0 + b.Fog * w1 + c.Fog * w2;
                    ApplyFog(fog, ref srcR, ref srcG, ref srcB);
                }

                var alphaTest = EvaluateAlphaTest(srcA, context);
                if (alphaTest != GsAlphaTestResult.Pass)
                {
                    _renderAudit.AlphaFailedPixels++;
                    RecordAlphaFailure(context.Tex0, framebufferTarget, alphaTest, x, y);
                    switch (alphaTest)
                    {
                        case GsAlphaTestResult.FailFramebufferOnly:
                            _renderAudit.AlphaFailFramebufferOnlyPixels++;
                            break;
                        case GsAlphaTestResult.FailZBufferOnly:
                            _renderAudit.AlphaFailZBufferOnlyPixels++;
                            if (!ZWriteMasked(context))
                            {
                                depthBuffer[idx] = z;
                                WriteDepthToVram(context, x, y, z);
                            }

                            continue;
                        case GsAlphaTestResult.FailRgbOnly:
                            _renderAudit.AlphaFailRgbOnlyPixels++;
                            break;
                        default:
                            continue;
                    }
                }

                if (alphaTest == GsAlphaTestResult.Pass && !ZWriteMasked(context))
                {
                    depthBuffer[idx] = z;
                    WriteDepthToVram(context, x, y, z);
                }

                var p = idx * 4;
                var extraFbmsk = alphaTest == GsAlphaTestResult.FailRgbOnly
                    ? AlphaWriteMaskForPsm(framebufferTarget.Psm)
                    : 0u;
                var probe = ShouldProbe(x, y, framebufferTarget);
                if (_state.Abe)
                {
                    GsSample? preBlendDst = null;
                    if (probe && TryReadFramebufferPixel(framebufferTarget, x, y, out var dstSample))
                    {
                        preBlendDst = dstSample;
                    }

                    var blended = BlendPixel(context, framebufferTarget, x, y, p, srcR, srcG, srcB, srcA);
                    var written = WriteFramebufferPixel(
                        framebufferTarget,
                        context,
                        x,
                        y,
                        ClampByte(blended.R),
                        ClampByte(blended.G),
                        ClampByte(blended.B),
                        ClampByte(blended.A),
                        extraFbmsk);
                    // Per-FBP isolation: see DrawPoint above. pixels[] no longer touched
                    // by the rasterizer — PCRTC composition at frame end fills it.
                    _ = p;
                    if (probe)
                    {
                        EmitPixelProbe(x, y, "TRIANGLE", framebufferTarget, context, _state.Tme, sample,
                            vr, vg, vb, va, srcR, srcG, srcB, srcA, z, preBlendDst, written);
                    }
                }
                else
                {
                    // Route through ClampByte so non-blended (TFX combine) writes use the
                    // same GS-accurate truncation as the blended path (PCSX2 truncates the
                    // texture-combine modulate too).
                    var outR = ClampByte(srcR);
                    var outG = ClampByte(srcG);
                    var outB = ClampByte(srcB);
                    var outA = ClampByte(srcA);
                    var written = WriteFramebufferPixel(framebufferTarget, context, x, y, outR, outG, outB, outA,
                        extraFbmsk);
                    if (probe)
                    {
                        EmitPixelProbe(x, y, "TRIANGLE", framebufferTarget, context, _state.Tme, sample,
                            vr, vg, vb, va, srcR, srcG, srcB, srcA, z, null, written);
                    }
                }

                _renderAudit.PixelsTouched++;
                pixelsWritten++;
                writeMinX = Math.Min(writeMinX, x);
                writeMinY = Math.Min(writeMinY, y);
                writeMaxX = Math.Max(writeMaxX, x);
                writeMaxY = Math.Max(writeMaxY, y);
            }
        }

        RecordFramebufferPixels(framebufferTarget, context.Tex0, pixelsWritten, writeMinX, writeMinY, writeMaxX,
            writeMaxY);
        if (pixelsWritten > 0)
        {
            InvalidateTextureCacheForFramebufferWrite(framebufferTarget);
        }

        material.PixelsWritten += pixelsWritten;
        _renderAudit.TrianglesDrawn++;
        if (countDraw)
        {
            MaybeSaveDrawRt(framebufferTarget);
        }
    }
}
