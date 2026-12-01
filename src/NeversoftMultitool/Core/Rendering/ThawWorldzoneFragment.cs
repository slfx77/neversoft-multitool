using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Texture.Ps2;

namespace NeversoftMultitool.Core.Rendering;

[Flags]
internal enum WorldzoneWrites
{
    None = 0,
    Rgb = 1,
    Alpha = 2,
    Depth = 4
}

/// <summary>Per-draw GS state applied to one covered sample in submission order.</summary>
internal sealed class ThawWorldzoneFragment
{
    private const uint RgbMask = 0x00FF_FFFF;
    private const uint AlphaMask = 0xFF00_0000;
    private readonly GsTex0 _tex0;
    private readonly GsAlpha _alpha;
    private readonly GsTest _test;
    private readonly GsFrame _frame;
    private readonly bool _blendEnabled;
    private readonly bool _depthWrite;
    private readonly uint? _fogColour;
    private readonly ThawWorldzoneTextureSampler? _texture;

    internal ThawWorldzoneFragment(ulong tex0, ulong tex1, ulong clamp, ulong alpha, ulong test, ulong frame,
        bool blendEnabled, bool depthWrite, GsTexture? texture, uint? fogColour = null)
    {
        _tex0 = new GsTex0(tex0);
        _alpha = new GsAlpha(alpha);
        _test = new GsTest(test);
        _frame = new GsFrame(frame);
        _blendEnabled = blendEnabled;
        _depthWrite = depthWrite;
        _fogColour = fogColour;
        _texture = texture != null ? new ThawWorldzoneTextureSampler(texture, tex0, tex1, clamp) : null;
    }

    /// <summary>RGBA words have red in the low byte. Larger unsigned Z values are closer.</summary>
    internal WorldzoneWrites Shade(float u, float v, uint rgba, uint z, ref uint destinationRgba,
        ref uint destinationZ, bool minifying = false, float textureQ = 1f, float fog = 255f)
    {
        var psm = _frame.Psm;
        if (!AcceptsTarget(psm, z, destinationRgba, destinationZ))
        {
            return WorldzoneWrites.None;
        }

        var source = SourceColourWithFog(u, v, rgba, minifying, textureQ, fog);
        var outcome = GsAlphaTest.Outcome(_test, source.A, psm);
        var writes = WorldzoneWrites.None;
        if (_depthWrite && outcome is GsAlphaOutcome.Pass or GsAlphaOutcome.FailZBufferOnly)
        {
            destinationZ = z;
            writes |= WorldzoneWrites.Depth;
        }

        if (outcome is GsAlphaOutcome.FailKeep or GsAlphaOutcome.FailZBufferOnly)
        {
            return writes;
        }

        // FBMSK is expressed in RGBA32 *before* the 16-bit frame format discards low channel bits.
        var storedBits = psm switch
        {
            Ps2GsVram.PSMCT24 => RgbMask,
            Ps2GsVram.PSMCT16 or Ps2GsVram.PSMCT16S => 0x80F8_F8F8u,
            _ => uint.MaxValue
        };
        var writable = storedBits & ~_frame.Fbmsk;
        if (outcome == GsAlphaOutcome.FailRgbOnly)
        {
            writable &= RgbMask;
        }

        if (writable == 0)
        {
            return writes;
        }

        uint colour = Pack(source.R, source.G, source.B, source.A);
        if (_blendEnabled)
        {
            var destination = Unpack(destinationRgba);
            if (psm == Ps2GsVram.PSMCT24)
            {
                destination.A = 128;
            }
            else if (psm is Ps2GsVram.PSMCT16 or Ps2GsVram.PSMCT16S)
            {
                destination = Unpack(destinationRgba & storedBits);
            }

            var blended = GsAlphaBlend.Blend(_alpha, source, destination);
            colour = Pack(blended.R, blended.G, blended.B, blended.A);
        }

        destinationRgba = (destinationRgba & ~writable) | (colour & writable);
        if (psm is Ps2GsVram.PSMCT16 or Ps2GsVram.PSMCT16S)
        {
            destinationRgba &= storedBits;
        }

        if ((writable & RgbMask) != 0)
        {
            writes |= WorldzoneWrites.Rgb;
        }

        if ((writable & AlphaMask) != 0)
        {
            writes |= WorldzoneWrites.Alpha;
        }

        return writes;
    }

    internal uint? TraceSourceRgba(float u, float v, uint rgba, uint z, uint destinationRgba, uint destinationZ,
        bool minifying, float textureQ, float fog)
    {
        if (!AcceptsTarget(_frame.Psm, z, destinationRgba, destinationZ))
        {
            return null;
        }

        var source = SourceColourWithFog(u, v, rgba, minifying, textureQ, fog);
        return Pack(source.R, source.G, source.B, source.A);
    }

    private bool AcceptsTarget(uint psm, uint z, uint destinationRgba, uint destinationZ) =>
        psm is (Ps2GsVram.PSMCT32 or Ps2GsVram.PSMCT24 or Ps2GsVram.PSMCT16 or Ps2GsVram.PSMCT16S) &&
        (!_test.Date || psm == Ps2GsVram.PSMCT24 || destinationRgba >> 31 == _test.Datm) &&
        (!_test.Zte || !RejectDepth(z, destinationZ));

    private (byte R, byte G, byte B, byte A) SourceColourWithFog(float u, float v, uint rgba,
        bool minifying, float textureQ, float fog)
    {
        var source = SourceColour(u, v, rgba, minifying, textureQ);
        if (_fogColour is { } fogColour)
        {
            var mixed = GsPixelPipeline.ApplyFog((source.R, source.G, source.B, source.A), fog, fogColour);
            source = ((byte)mixed.R, (byte)mixed.G, (byte)mixed.B, source.A);
        }

        return source;
    }

    private bool RejectDepth(uint z, uint destination)
    {
        return _test.Ztst switch
        {
            0 => true,
            2 => z < destination,
            3 => z <= destination,
            _ => false
        };
    }

    private (byte R, byte G, byte B, byte A) SourceColour(float u, float v, uint rgba, bool minifying, float textureQ)
    {
        var vertex = Unpack(rgba);
        if (_texture == null)
        {
            return vertex;
        }

        var texel = _texture.Sample(u, v, minifying, textureQ);
        var source = GsTextureSampler.ApplyFunction(_tex0, vertex.R, vertex.G, vertex.B, vertex.A,
            (MathF.Floor(texel.R), MathF.Floor(texel.G), MathF.Floor(texel.B), MathF.Floor(texel.A)));
        return ((byte)source.R, (byte)source.G, (byte)source.B, (byte)source.A);
    }

    private static (byte R, byte G, byte B, byte A) Unpack(uint colour)
    {
        return ((byte)colour, (byte)(colour >> 8), (byte)(colour >> 16), (byte)(colour >> 24));
    }

    private static uint Pack(byte r, byte g, byte b, byte a)
    {
        return r | ((uint)g << 8) | ((uint)b << 16) | ((uint)a << 24);
    }
}
