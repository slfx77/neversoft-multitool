using NeversoftMultitool.Core.Formats.GsDump;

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
    private readonly GsTex0 _tex0;
    private readonly ThawWorldzoneFramebufferState _framebuffer;
    private readonly uint? _fogColour;
    private readonly ThawWorldzoneTextureSampler? _texture;

    internal ThawWorldzoneFragment(ulong tex0, ulong tex1, ulong clamp, ulong alpha, ulong test, ulong frame,
        bool blendEnabled, bool depthWrite, GsTexture? texture, uint? fogColour = null,
        ulong fba = 0, ulong dthe = 0, ulong dimx = 0)
        : this(tex0, tex1, clamp,
            ThawWorldzoneFramebufferState.FromRegisters(alpha, test, frame, blendEnabled, depthWrite, fba, dthe, dimx),
            texture, fogColour)
    {
    }

    internal ThawWorldzoneFragment(ulong tex0, ulong tex1, ulong clamp, ThawWorldzoneFramebufferState framebuffer,
        GsTexture? texture, uint? fogColour = null)
    {
        _tex0 = new GsTex0(tex0);
        _framebuffer = framebuffer;
        _fogColour = fogColour;
        _texture = texture != null ? new ThawWorldzoneTextureSampler(texture, tex0, tex1, clamp) : null;
    }

    /// <summary>RGBA words have red in the low byte. Larger unsigned Z values are closer.</summary>
    internal WorldzoneWrites Shade(float u, float v, uint rgba, uint z, ref uint destinationRgba,
        ref uint destinationZ, bool minifying = false, float textureQ = 1f, float fog = 255f,
        int pixelX = 0, int pixelY = 0)
    {
        if (!_framebuffer.AcceptsTarget(z, destinationRgba, destinationZ))
        {
            return WorldzoneWrites.None;
        }

        var source = SourceColourWithFog(u, v, rgba, minifying, textureQ, fog);
        return _framebuffer.Apply(source, z, ref destinationRgba, ref destinationZ, pixelX, pixelY);
    }

    internal uint? TraceSourceRgba(float u, float v, uint rgba, uint z, uint destinationRgba, uint destinationZ,
        bool minifying, float textureQ, float fog)
    {
        if (!_framebuffer.AcceptsTarget(z, destinationRgba, destinationZ))
        {
            return null;
        }

        return SourceColourWithFog(u, v, rgba, minifying, textureQ, fog);
    }

    private uint SourceColourWithFog(float u, float v, uint rgba, bool minifying, float textureQ, float fog)
    {
        var source = SourceColour(u, v, rgba, minifying, textureQ);
        if (_fogColour is { } fogColour)
        {
            var mixed = GsPixelPipeline.ApplyFog((source.R, source.G, source.B, source.A), fog, fogColour);
            source = ((byte)mixed.R, (byte)mixed.G, (byte)mixed.B, source.A);
        }

        return ThawWorldzoneFramebufferState.PackRgba(source.R, source.G, source.B, source.A);
    }

    private (byte R, byte G, byte B, byte A) SourceColour(float u, float v, uint rgba, bool minifying, float textureQ)
    {
        var vertex = ThawWorldzoneFramebufferState.UnpackRgba(rgba);
        if (_texture == null)
        {
            return vertex;
        }

        var texel = _texture.Sample(u, v, minifying, textureQ);
        var source = GsTextureSampler.ApplyFunction(_tex0, vertex.R, vertex.G, vertex.B, vertex.A,
            (MathF.Floor(texel.R), MathF.Floor(texel.G), MathF.Floor(texel.B), MathF.Floor(texel.A)));
        return ((byte)source.R, (byte)source.G, (byte)source.B, (byte)source.A);
    }
}
