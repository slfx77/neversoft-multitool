// SPDX-License-Identifier: 0BSD
using System.Numerics;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Rendering;

internal readonly record struct WiiGxTextureLod(int Lod16, bool Linear);

/// <summary>Samples an original GX mip chain decoded into NMT's vertically flipped RGBA8 images.</summary>
internal sealed class WiiGxTextureSampler
{
    private readonly DecodedImage[] _levels;
    private readonly bool _clampS, _clampT, _diagonal, _magLinear, _minLinear;
    private readonly int _mipFilter, _bias16, _minimum16, _maximum16;

    internal WiiGxTextureSampler(IReadOnlyList<DecodedImage> levels, uint mode0, uint mode1)
    {
        var wrapS = mode0 & 3;
        var wrapT = (mode0 >> 2) & 3;
        _mipFilter = (int)((mode0 >> 5) & 3);
        _minimum16 = (int)(mode1 & 255);
        _maximum16 = (int)((mode1 >> 8) & 255);
        if (wrapS > 1 || wrapT > 1 || _mipFilter == 3 || (mode0 >> 17) != 0 || (mode1 >> 16) != 0 ||
            _minimum16 > _maximum16 || levels.Count is < 1 or > 11 ||
            _maximum16 > (levels.Count - 1) * 16)
        {
            throw new InvalidDataException("Unsupported GX sampler state or missing authored mip levels.");
        }
        _clampS = wrapS == 0;
        _clampT = wrapT == 0;
        _diagonal = (mode0 & 0x100) != 0;
        _minLinear = (mode0 & 0x80) != 0;
        _magLinear = (mode0 & 0x10) != 0;
        _bias16 = unchecked((sbyte)(mode0 >> 9)) >> 1;
        _levels = levels.ToArray();
        var first = _levels[0];
        if (!BitOperations.IsPow2(first.Width) || !BitOperations.IsPow2(first.Height) ||
            first.Width > 1024 || first.Height > 1024)
        {
            throw new InvalidDataException("The GX sampler requires power-of-two image dimensions up to 1024.");
        }
        for (var mip = 1; mip < _levels.Length; mip++)
        {
            if (_levels[mip].Width != Math.Max(1, first.Width >> mip) ||
                _levels[mip].Height != Math.Max(1, first.Height >> mip))
            {
                throw new InvalidDataException("GX mip dimensions disagree with the base image.");
            }
        }
    }

    // Normalized-coordinate derivatives, measured across one output pixel in a common 2x2 block.
    internal WiiGxTextureLod SelectLod(Vector2 dx, Vector2 dy)
    {
        var dimensions = new Vector2(_levels[0].Width, _levels[0].Height);
        return SelectTexelLod(dx * dimensions, dy * dimensions);
    }

    // For XF coordinates already scaled by their own SU_SSIZE/TSIZE.
    internal WiiGxTextureLod SelectTexelLod(Vector2 dx, Vector2 dy)
    {
        var x = Vector2.Abs(dx);
        var y = Vector2.Abs(dy);
        var delta = _diagonal ? x + y : Vector2.Max(x, y);
        var footprint = MathF.Max(delta.X, delta.Y);
        var lod = float.IsFinite(footprint)
            ? (BitConverter.SingleToInt32Bits(footprint) >> 19) - (127 << 4) + _bias16
            : _maximum16;
        // Filtering switches at biased LOD zero, before applying the visible mip limits.
        return new WiiGxTextureLod(Math.Clamp(lod, _minimum16, _maximum16), lod > 0 ? _minLinear : _magLinear);
    }

    // s and t are native signed texel coordinates with seven fractional bits, at level zero.
    internal Vector4 SampleNative(int s128, int t128, WiiGxTextureLod selection)
    {
        var lod = Math.Clamp(selection.Lod16, _minimum16, _maximum16);
        if (_mipFilter != 2)
        {
            var mip = _mipFilter == 1 ? (lod + 8) >> 4 : 0;
            return AtLevel(s128, t128, mip, selection.Linear, nativeRows: true);
        }
        var first = lod >> 4;
        var lower = AtLevel(s128, t128, first, selection.Linear, nativeRows: true);
        var fraction = lod & 15;
        if (fraction == 0)
        {
            return lower;
        }
        var upper = AtLevel(s128, t128, first + 1, selection.Linear, nativeRows: true);
        return Shift(lower * (16 - fraction) + upper * fraction, 4);
    }

    // The four-layer model UVs and PNG rows both already use the exported image orientation.
    internal Vector4 SampleImageLevel(Vector2 uv, int mip)
    {
        var first = _levels[0];
        var s = ImageCoordinate(uv.X, first.Width, _clampS);
        var t = ImageCoordinate(uv.Y, first.Height, _clampT);
        return AtLevel(s, t, mip, linear: true, nativeRows: false);
    }

    private static int ImageCoordinate(float uv, int size, bool clamp)
    {
        // Preserve signed truncation while bounding arbitrary GLB UVs.
        var normalized = clamp ? Math.Clamp(uv, -1f, 2f) : uv % 1f;
        return (int)(normalized * size * 128f);
    }

    private Vector4 AtLevel(int s128, int t128, int mip, bool linear, bool nativeRows)
    {
        var image = _levels[mip];
        var s = s128 >> mip;
        var t = t128 >> mip;
        if (linear)
        {
            s -= 64;
            t -= 64;
        }
        var x = s >> 7;
        var y = t >> 7;
        int x0 = Wrap(x, image.Width, _clampS), y0 = Row(y, image.Height, nativeRows);
        var pixels = image.Pixels.Span;
        var top = Texel(pixels, y0 * image.Width + x0);
        if (!linear)
        {
            return top;
        }
        int x1 = Wrap(x + 1, image.Width, _clampS), y1 = Row(y + 1, image.Height, nativeRows);
        int fx = s & 127, fy = t & 127;
        var upper = top * (128 - fx) + Texel(pixels, y0 * image.Width + x1) * fx;
        var lower = Texel(pixels, y1 * image.Width + x0) * (128 - fx) + Texel(pixels, y1 * image.Width + x1) * fx;
        return Shift(upper * (128 - fy) + lower * fy, 14);
    }

    private int Row(int y, int height, bool nativeRows)
    {
        var row = Wrap(y, height, _clampT);
        return nativeRows ? height - 1 - row : row;
    }

    private static int Wrap(int value, int extent, bool clamp) =>
        clamp ? Math.Clamp(value, 0, extent - 1) : value & (extent - 1);

    private static Vector4 Shift(Vector4 value, int bits) =>
        new((int)value.X >> bits, (int)value.Y >> bits, (int)value.Z >> bits, (int)value.W >> bits);

    private static Vector4 Texel(ReadOnlySpan<byte> data, int index)
    {
        var i = index * 4;
        return new Vector4(data[i], data[i + 1], data[i + 2], data[i + 3]);
    }
}
