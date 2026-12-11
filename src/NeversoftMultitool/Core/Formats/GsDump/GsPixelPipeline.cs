// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

using NeversoftMultitool.Core.Formats.Texture.Ps2;

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>
///     The per-pixel pipeline: depth and destination alpha tests, texture sampling, fog, source alpha test, depth write, alpha
///     blending and the frame write, followed by texture-cache invalidation and pixel probes. The texture lookup,
///     the alpha test and the blend are pure functions of <see cref="GsTextureSampler" />,
///     <see cref="GsAlphaTest" /> and <see cref="GsAlphaBlend" />.
/// </summary>
internal sealed class GsPixelPipeline
{
    /// <summary>The ZBUF bits that key a depth buffer: ZBP (bits 0 to 8) and the format (bits 24 to 27).</summary>
    private const ulong DepthBufferKeyBits = 0x1FFUL | (0xFUL << 24);

    /// <summary>The smallest float that no longer fits a 32-bit unsigned depth value: two to the power 32.</summary>
    private const float DepthCeiling = 4294967296f;

    /// <summary>The replay state.</summary>
    private readonly GsReplayState _state;

    /// <summary>The audit records.</summary>
    private readonly GsReplayAudit _audit;

    /// <summary>Creates the pixel pipeline over the replay state, with the collaborators it calls.</summary>
    internal GsPixelPipeline(GsReplayState state, GsReplayAudit audit)
    {
        _state = state;
        _audit = audit;
    }

    /// <summary>
    ///     Runs one covered pixel through the depth and destination alpha tests, shading, source alpha test,
    ///     depth write, blending and the frame write. Returns true when the pixel reached
    ///     the colour write stage (a pass, or an alpha fail that still writes colour).
    /// </summary>
    internal bool ShadePixel(
        GsDrawPass pass,
        int x,
        int y,
        float z,
        float vertexR,
        float vertexG,
        float vertexB,
        float vertexA,
        float fog,
        float u,
        float v)
    {
        var context = pass.Context;
        var index = y * _state.Width + x;
        var test = new GsTest(context.Test);
        if (test.Zte && !DepthTestPasses(test.Ztst, z, pass.Depth[index]))
        {
            _state.Render.DepthRejectedPixels++;
            return false;
        }

        var hasDestination = false;
        var destination = (R: (byte)0, G: (byte)0, B: (byte)0, A: (byte)255);
        if (test.Date)
        {
            hasDestination = TryReadDestination(pass.Target, x, y, out destination);
            if (!hasDestination || !GsAlphaTest.PassesDestination(test, pass.Target.Psm, destination.A))
            {
                _state.Render.DestinationAlphaRejectedPixels++;
                return false;
            }
        }

        var sample = (R: 255f, G: 255f, B: 255f, A: 255f);
        if (pass.TextureEnabled)
        {
            if (pass.FixedCoordinates)
            {
                _state.Render.FixedTexturePixels++;
            }
            else
            {
                _state.Render.PerspectiveTexturePixels++;
            }

            if (pass.Texture is not null)
            {
                sample = GsTextureSampler.Sample(pass.Texture, context, u, v);
            }
        }

        var tex0 = new GsTex0(pass.Tex0);
        var source = pass.TextureEnabled
            ? GsTextureSampler.ApplyFunction(tex0, vertexR, vertexG, vertexB, vertexA, sample)
            : (R: Math.Clamp(vertexR, 0f, 255f),
                G: Math.Clamp(vertexG, 0f, 255f),
                B: Math.Clamp(vertexB, 0f, 255f),
                A: Math.Clamp(vertexA, 0f, 255f));

        if (pass.FogEnabled)
        {
            source = ApplyFog(source, fog, _state.Regs.FogCol);
        }

        var zbuf = new GsZbuf(context.Zbuf);
        var outcome = GsAlphaTest.Outcome(test, source.A, pass.Target.Psm);
        uint extraMask = 0;
        if (outcome == GsAlphaOutcome.Pass)
        {
            if (!zbuf.Masked)
            {
                WriteDepthValue(pass, x, y, index, z);
            }
        }
        else
        {
            _state.Render.AlphaFailedPixels++;
            _audit.CountAlphaFailure(pass.Tex0, pass.Target, outcome, x, y);
            switch (outcome)
            {
                case GsAlphaOutcome.FailKeep:
                    return false;
                case GsAlphaOutcome.FailFramebufferOnly:
                    _state.Render.AlphaFailFramebufferOnlyPixels++;
                    break;
                case GsAlphaOutcome.FailZBufferOnly:
                    _state.Render.AlphaFailZBufferOnlyPixels++;
                    if (!zbuf.Masked)
                    {
                        WriteDepthValue(pass, x, y, index, z);
                    }

                    return false;
                case GsAlphaOutcome.FailRgbOnly:
                    _state.Render.AlphaFailRgbOnlyPixels++;
                    extraMask = GsAlphaTest.RgbOnlyMask(pass.Target.Psm);
                    break;
            }
        }

        (byte R, byte G, byte B, byte A) colour;
        var blend = pass.BlendEnabled && (!_state.Regs.PixelAlphaBlend || source.A >= 128f);
        var colorClamp = _state.Regs.ColorClamp;
        var dither = GetFrameDither(pass.Target, x, y);
        if (blend)
        {
            if (!hasDestination)
            {
                hasDestination = TryReadDestination(pass.Target, x, y, out destination);
            }

            colour = GsAlphaBlend.Blend(new GsAlpha(context.Alpha), source, destination, dither, colorClamp);
        }
        else
        {
            colour = (
                GsAlphaBlend.FinishColorChannel(source.R + dither, colorClamp),
                GsAlphaBlend.FinishColorChannel(source.G + dither, colorClamp),
                GsAlphaBlend.FinishColorChannel(source.B + dither, colorClamp),
                GsAlphaBlend.FloorClampByte(source.A));
        }

        var written = WriteFramePixel(pass, x, y, colour, extraMask);

        _state.Render.PixelsTouched++;
        pass.AddPixel(x, y);
        if (IsProbedPixel(x, y, pass.Target.Fbp))
        {
            var preBlend = hasDestination ? destination : ((byte)0, (byte)0, (byte)0, (byte)0);
            _state.Options.PixelProbe!(new GsPixelProbeInfo(
                x,
                y,
                pass.ProbeLabel,
                _state.Render.DrawsSeen,
                pass.Target.Fbp,
                pass.Target.Fbw,
                pass.Target.Psm,
                pass.Target.Fbmsk,
                pass.Tex0,
                context.Alpha,
                context.Test,
                pass.TextureEnabled,
                blend,
                pass.TextureEnabled,
                sample.R,
                sample.G,
                sample.B,
                sample.A,
                vertexR,
                vertexG,
                vertexB,
                vertexA,
                source.R,
                source.G,
                source.B,
                source.A,
                z,
                hasDestination,
                preBlend.Item1,
                preBlend.Item2,
                preBlend.Item3,
                preBlend.Item4,
                written.R,
                written.G,
                written.B,
                written.A));
        }

        return true;
    }

    /// <summary>
    ///     The screen-sized depth buffer for a ZBUF value, created all zero on first use. Only ZBP and the format
    ///     bits key it, not ZMSK, kept from the earlier interpreter so that test-only draws see the depth that
    ///     writing draws left. It is never loaded from local memory, cleared or limited to the format's precision.
    /// </summary>
    internal float[] DepthBufferFor(ulong zbuf)
    {
        var key = zbuf & DepthBufferKeyBits;
        if (!_state.DepthBuffers.TryGetValue(key, out var buffer))
        {
            buffer = new float[_state.Width * _state.Height];
            _state.DepthBuffers[key] = buffer;
        }

        return buffer;
    }

    /// <summary>TEST.ZTST: 0 never, 1 always, 2 greater or equal, 3 greater, comparing floats.</summary>
    private static bool DepthTestPasses(uint ztst, float z, float stored)
    {
        return ztst switch
        {
            0 => false,
            1 => true,
            2 => z >= stored,
            _ => z > stored
        };
    }

    /// <summary>
    ///     Fog (PRIM.FGE): each colour channel moves toward FOGCOL (FCR bits 0 to 7, FCG 8 to 15, FCB 16 to 23) by
    ///     the weight F / 256 limited to 0 .. 1, and is truncated toward zero. Alpha is unchanged.
    /// </summary>
    internal static (float R, float G, float B, float A) ApplyFog((float R, float G, float B, float A) colour,
        float fog, ulong fogColour)
    {
        var weight = Math.Clamp(fog / 256f, 0f, 1f);
        var fogR = (float)(fogColour & 0xFF);
        var fogG = (float)((fogColour >> 8) & 0xFF);
        var fogB = (float)((fogColour >> 16) & 0xFF);
        return ((int)(fogR + (colour.R - fogR) * weight),
            (int)(fogG + (colour.G - fogG) * weight),
            (int)(fogB + (colour.B - fogB) * weight),
            colour.A);
    }

    /// <summary>
    ///     Writes a pixel's depth: into the screen-space buffer, then into local memory in ZBUF's format at
    ///     ZBP, with FRAME.FBW as the width (the depth buffer shares the colour buffer's stride). ZTE does not
    ///     matter. The format is ZBUF bits 24 to 27 with 0x30 added, kept from the earlier interpreter because reading
    ///     six bits rejected every depth write. The value is z truncated to 32 bits, 0 at or below zero and all ones
    ///     from two to the power 32 up.
    /// </summary>
    private void WriteDepthValue(GsDrawPass pass, int x, int y, int index, float z)
    {
        pass.Depth[index] = z;

        var zbuf = new GsZbuf(pass.Context.Zbuf);
        var format = zbuf.Format;
        if (format is not (Ps2GsVram.PSMZ32 or Ps2GsVram.PSMZ24 or Ps2GsVram.PSMZ16 or Ps2GsVram.PSMZ16S))
        {
            _state.Render.DepthVramWritesSkippedPsm++;
            return;
        }

        var width = pass.Target.Fbw;
        if (width == 0)
        {
            _state.Render.DepthVramWritesSkippedFbw0++;
            return;
        }

        uint value;
        if (z <= 0f)
        {
            value = 0;
        }
        else if (z >= DepthCeiling)
        {
            value = uint.MaxValue;
        }
        else
        {
            value = (uint)z;
        }

        _state.Vram.WritePixel(
            zbuf.Zbp,
            width,
            format,
            x,
            y,
            (byte)value,
            (byte)(value >> 8),
            (byte)(value >> 16),
            (byte)(value >> 24));
        _state.Render.DepthVramWrites++;
        if (format == Ps2GsVram.PSMZ16)
        {
            _state.Render.DepthVramWritesPsm16++;
        }
        else if (format == Ps2GsVram.PSMZ16S)
        {
            _state.Render.DepthVramWritesPsm16S++;
        }
    }

    /// <summary>
    ///     Reads framebuffer channels for blending and DATE. TEXA expands texture samples only.
    ///     Undrawable targets return opaque black and false.
    /// </summary>
    private bool TryReadDestination(
        GsFrameTarget target,
        int x,
        int y,
        out (byte R, byte G, byte B, byte A) destination)
    {
        if (target.Fbw == 0 || !GsGifInterpreter.IsFramebufferPsmSupported(target.Psm))
        {
            destination = (0, 0, 0, 255);
            return false;
        }

        var (red, green, blue, alpha) = _state.Vram.ReadPixelRgba(target.Fbp, target.Fbw, target.Psm, x, y);
        destination = (target.Psm & 0xF) switch
        {
            Ps2GsVram.PSMCT24 => (red, green, blue, (byte)128),
            Ps2GsVram.PSMCT16 or Ps2GsVram.PSMCT16S =>
                ((byte)(red & 0xF8), (byte)(green & 0xF8), (byte)(blue & 0xF8), (byte)(alpha & 0x80)),
            _ => (red, green, blue, alpha)
        };
        return true;
    }

    /// <summary>
    ///     Writes a colour into the frame buffer and mirrors what was stored into the render-target cache. Nothing is
    ///     written when FRAME.FBW is zero or the format is not one this replay draws in. FBA forces alpha bit 7.
    ///     FBMSK and the extra mask keep stored bits, the
    ///     16-bit formats taking the mask's low 16 bits as they are. Returns the stored value read back with TEXA.
    /// </summary>
    private (byte R, byte G, byte B, byte A) WriteFramePixel(
        GsDrawPass pass,
        int x,
        int y,
        (byte R, byte G, byte B, byte A) colour,
        uint extraMask)
    {
        var target = pass.Target;
        if (target.Fbw == 0 || !GsGifInterpreter.IsFramebufferPsmSupported(target.Psm))
        {
            return colour;
        }

        var (red, green, blue, alpha) = colour;
        if ((pass.Context.Fba & 1) != 0)
        {
            alpha = (byte)(alpha | 0x80);
        }

        var isColour16 = target.Psm is Ps2TexPixelDecoder.PSMCT16 or Ps2GsVram.PSMCT16S;
        _state.Vram.WritePixel(target.Fbp, target.Fbw, target.Psm, x, y, red, green, blue, alpha,
            target.Fbmsk | extraMask);
        var written = _state.Vram.ReadPixelRgba(target.Fbp, target.Fbw, target.Psm, x, y, _state.Regs.Texa);
        bool? storedAlphaBit = null;
        if (isColour16)
        {
            storedAlphaBit = _state.Vram.ReadPixelRgba(target.Fbp, target.Fbw, target.Psm, x, y).A != 0;
        }

        _state.Targets.WritePixel(
            target.Fbp,
            target.Fbw,
            target.Psm,
            x,
            y,
            written.R,
            written.G,
            written.B,
            written.A,
            storedAlphaBit);
        return written;
    }

    /// <summary>
    ///     The DIMX dither value of a pixel: the three bits at (y AND 3) x 16 + (x AND 3) x 4, sign-extended so
    ///     that 4 to 7 mean -4 to -1.
    /// </summary>
    private int GetFrameDither(GsFrameTarget target, int x, int y)
    {
        if (target.Fbw == 0 || (_state.Regs.Dthe & 1) == 0 ||
            target.Psm is not (Ps2TexPixelDecoder.PSMCT16 or Ps2GsVram.PSMCT16S))
        {
            return 0;
        }

        var bit = (y & 3) * 16 + (x & 3) * 4;
        var field = (int)((_state.Regs.Dimx >> bit) & 7);
        return field >= 4 ? field - 8 : field;
    }

    /// <summary>
    ///     True when a pixel probe is set up, at least one of ProbeX, ProbeY and ProbeFbp is given and every given
    ///     one matches this pixel and the frame buffer's first block.
    /// </summary>
    private bool IsProbedPixel(int x, int y, uint fbp)
    {
        if (_state.Options.PixelProbe is null)
        {
            return false;
        }

        if (_state.Options.ProbeX is null && _state.Options.ProbeY is null && _state.Options.ProbeFbp is null)
        {
            return false;
        }

        return (_state.Options.ProbeX is not { } probeX || probeX == x)
               && (_state.Options.ProbeY is not { } probeY || probeY == y)
               && (_state.Options.ProbeFbp is not { } probeFbp || probeFbp == fbp);
    }

    /// <summary>
    ///     Removes decoded textures that a frame write starting at block <paramref name="fbp" /> may have changed:
    ///     those whose texels, or whose look-up table for PSMT4 and PSMT8, cover that block. Only the frame's first
    ///     block is tested, kept from the earlier interpreter.
    /// </summary>
    internal void DropOverwrittenTextures(uint fbp)
    {
        if (_state.Textures.Count == 0)
        {
            return;
        }

        List<GsTextureKey>? stale = null;
        foreach (var key in _state.Textures.Keys)
        {
            if (TextureCoversBlock(key.Tex0, fbp))
            {
                (stale ??= []).Add(key);
            }
        }

        if (stale is null)
        {
            return;
        }

        foreach (var key in stale)
        {
            _state.Textures.Remove(key);
        }
    }

    /// <summary>
    ///     True when the texels of a TEX0 (from TBP, 2^TW x 2^TH texels at the format's bits per texel, in unsigned
    ///     32-bit arithmetic) or, for PSMT4 and PSMT8, its look-up table at CBP contain the given block.
    /// </summary>
    private static bool TextureCoversBlock(ulong tex0, uint block)
    {
        var fields = new GsTex0(tex0);
        var bitsPerTexel = fields.Psm switch
        {
            Ps2TexPixelDecoder.PSMCT32 or Ps2GsVram.PSMZ32 or Ps2TexPixelDecoder.PSMCT24 or Ps2GsVram.PSMZ24 => 32u,
            Ps2TexPixelDecoder.PSMCT16 or Ps2GsVram.PSMCT16S => 16u,
            Ps2TexPixelDecoder.PSMT8 => 8u,
            Ps2TexPixelDecoder.PSMT4 => 4u,
            _ => 32u
        };
        var bytes = unchecked((uint)fields.Width * (uint)fields.Height * bitsPerTexel / 8);
        var blocks = unchecked((bytes + 255) / 256);
        var start = fields.Tbp;
        if (block >= start && block < unchecked(start + blocks))
        {
            return true;
        }

        if (fields.Psm is not (Ps2TexPixelDecoder.PSMT4 or Ps2TexPixelDecoder.PSMT8))
        {
            return false;
        }

        var entries = fields.Psm == Ps2TexPixelDecoder.PSMT4 ? 16u : 256u;
        var bitsPerEntry = fields.Cpsm is Ps2TexPixelDecoder.PSMCT16 or Ps2GsVram.PSMCT16S ? 16u : 32u;
        var tableBlocks = Math.Max(1u, (entries * bitsPerEntry / 8 + 255) / 256);
        var tableStart = fields.Cbp;
        return block >= tableStart && block < tableStart + tableBlocks;
    }
}
