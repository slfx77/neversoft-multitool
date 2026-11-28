using NeversoftMultitool.Core.Formats.GsDump;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Chooses and filters original GS texture levels for a single material.</summary>
internal sealed class ThawWorldzoneTextureSampler
{
    private readonly GsTexture _base;
    private readonly GsDrawingContext _magnification;
    private readonly GsDrawingContext[] _minification;
    private readonly bool _fixedLod;
    private readonly float _bias;
    private readonly int _lodScale;
    private readonly uint _minFilter;

    internal ThawWorldzoneTextureSampler(GsTexture texture, ulong tex0, ulong tex1, ulong clamp)
    {
        _base = texture;
        var filter = new GsTex1(tex1);
        _fixedLod = filter.Lcm == 1;
        _minFilter = filter.Mmin;
        _lodScale = 1 << (int)((tex1 >> 19) & 3);
        _bias = ((int)((tex1 >> 32) & 0xFFF) << 20 >> 20) / 16f;
        _magnification = Context(tex0, clamp, filter.Mmag != 0);
        var maxLevel = Math.Min((int)filter.Mxl, texture.Mipmaps.Count);
        _minification = new GsDrawingContext[maxLevel + 1];
        var region = new GsClamp(clamp);
        // The GS uses MMAG for every sample when TEX1 declares MXL=0 (PCSX2 GSVertexTrace::Update).
        var linear = filter.Mxl == 0 ? filter.Mmag != 0 : _minFilter is 1 or 4 or 5;
        for (var level = 0; level <= maxLevel; level++)
        {
            var scaled = (clamp & 15)
                         | ((ulong)(region.MinU >> level) << 4)
                         | ((ulong)(region.MaxU >> level) << 14)
                         | ((ulong)(region.MinV >> level) << 24)
                         | ((ulong)(region.MaxV >> level) << 34);
            _minification[level] = Context(tex0, scaled, linear);
        }
    }

    internal (float R, float G, float B, float A) Sample(float u, float v, bool minifying, float q)
    {
        var lod = _bias;
        if (_minification.Length == 1 && _magnification.Tex1 == _minification[0].Tex1)
        {
            return SampleLevel(_base, _magnification, u, v);
        }

        if (!_fixedLod && q != 1 && q > 0 && float.IsFinite(q))
        {
            lod -= MathF.Log2(q) * _lodScale;
        }

        if (lod <= 0 && (_fixedLod || !minifying))
        {
            return SampleLevel(_base, _magnification, u, v);
        }

        if (_minFilter < 2 || _minification.Length == 1)
        {
            return SampleLevel(_base, _minification[0], u, v);
        }

        lod = Math.Clamp(lod, 0, _minification.Length - 1);
        if (_minFilter is 2 or 4)
        {
            var nearest = (int)MathF.Floor(lod + 0.5f);
            return SampleLevel(Level(nearest), _minification[nearest], u, v);
        }

        var lower = (int)lod;
        var first = SampleLevel(Level(lower), _minification[lower], u, v);
        var fraction = lod - lower;
        if (fraction == 0)
        {
            return first;
        }

        var second = SampleLevel(Level(lower + 1), _minification[lower + 1], u, v);
        return (float.Lerp(first.R, second.R, fraction), float.Lerp(first.G, second.G, fraction),
            float.Lerp(first.B, second.B, fraction), float.Lerp(first.A, second.A, fraction));
    }

    private GsTexture Level(int index)
    {
        return index == 0 ? _base : _base.Mipmaps[index - 1];
    }

    private static GsDrawingContext Context(ulong tex0, ulong clamp, bool linear)
    {
        return new GsDrawingContext { Tex0 = tex0, Clamp = clamp, Tex1 = linear ? 32UL : 0UL };
    }

    private static (float R, float G, float B, float A) SampleLevel(GsTexture texture, GsDrawingContext context,
        float u, float v)
    {
        var scaleU = texture.Width * 16f;
        var scaleV = texture.Height * 16f;
        u = MathF.Floor(u * scaleU) / scaleU;
        v = MathF.Floor(v * scaleV) / scaleV;
        return GsTextureSampler.Sample(texture, context, u, v);
    }
}
