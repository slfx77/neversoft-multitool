// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>
///     Texture lookup for one pixel: the CLAMP wrap modes, nearest or bilinear filtering by TEX1, and the
///     texture function of TEX0. Pure functions; the pixel pipeline calls them.
/// </summary>
internal static class GsTextureSampler
{
    /// <summary>
    ///     Samples the texture at normalised coordinates with the context's CLAMP wrap modes.
    ///     MMAG selects the filter when MXL is zero. With mip levels, this sampler allows either
    ///     declared linear filter because it does not compute a level of detail.
    ///     Alpha is the texel's when TEX0.TCC is 1, else 255.
    /// </summary>
    internal static (float R, float G, float B, float A) Sample(
        GsTexture texture,
        GsDrawingContext context,
        float u,
        float v)
    {
        var tex1 = new GsTex1(context.Tex1);
        var clamp = new GsClamp(context.Clamp);
        var useTextureAlpha = new GsTex0(context.Tex0).Tcc == 1;
        var bilinear = tex1.Mmag == 1 || (tex1.Mxl != 0 && (tex1.Mmin == 1 || (tex1.Mmin & 4) != 0));
        if (!bilinear)
        {
            var column = NearestTexel(u, texture.Width, clamp.Wms, clamp.MinU, clamp.MaxU);
            var row = NearestTexel(v, texture.Height, clamp.Wmt, clamp.MinV, clamp.MaxV);
            var texel = TexelAt(texture, column, row);
            return (texel.R, texel.G, texel.B, useTextureAlpha ? texel.A : 255f);
        }

        var fu = u * texture.Width - 0.5f;
        var fv = v * texture.Height - 0.5f;
        var i0 = (int)MathF.Floor(fu);
        var j0 = (int)MathF.Floor(fv);
        var du = fu - i0;
        var dv = fv - j0;
        var left = WrapTexelIndex(i0, texture.Width, clamp.Wms, clamp.MinU, clamp.MaxU);
        var right = WrapTexelIndex(i0 + 1, texture.Width, clamp.Wms, clamp.MinU, clamp.MaxU);
        var top = WrapTexelIndex(j0, texture.Height, clamp.Wmt, clamp.MinV, clamp.MaxV);
        var bottom = WrapTexelIndex(j0 + 1, texture.Height, clamp.Wmt, clamp.MinV, clamp.MaxV);
        var t00 = TexelAt(texture, left, top);
        var t10 = TexelAt(texture, right, top);
        var t01 = TexelAt(texture, left, bottom);
        var t11 = TexelAt(texture, right, bottom);
        var w00 = (1f - du) * (1f - dv);
        var w10 = du * (1f - dv);
        var w01 = (1f - du) * dv;
        var w11 = du * dv;
        var red = t00.R * w00 + t10.R * w10 + t01.R * w01 + t11.R * w11;
        var green = t00.G * w00 + t10.G * w10 + t01.G * w01 + t11.G * w11;
        var blue = t00.B * w00 + t10.B * w10 + t01.B * w01 + t11.B * w11;
        var alpha = useTextureAlpha ? t00.A * w00 + t10.A * w10 + t01.A * w01 + t11.A * w11 : 255f;
        return (red, green, blue, alpha);
    }

    /// <summary>
    ///     The nearest texel on one axis for CLAMP's WMS or WMT mode: 0 repeats the fractional part, 1 clamps to the
    ///     texture, 2 clamps to the MIN..MAX region and 3 applies (texel AND MSK) OR FIX.
    /// </summary>
    private static int NearestTexel(float coordinate, int size, uint mode, uint min, uint max)
    {
        if (mode == 0)
        {
            var fraction = coordinate - MathF.Floor(coordinate);
            return LimitTexel((int)MathF.Floor(fraction * size), 0, size - 1);
        }

        return WrapTexelIndex((int)MathF.Floor(coordinate * size), size, mode, min, max);
    }

    /// <summary>
    ///     Brings a texel index into the texture for CLAMP's WMS or WMT mode: 0 wraps it (non-negative modulo), 1
    ///     clamps it, 2 clamps it into the MIN..MAX region (each end limited to the texture, swapped when reversed)
    ///     and 3 replaces it by (index AND MSK) OR FIX limited to the texture.
    /// </summary>
    private static int WrapTexelIndex(int texel, int size, uint mode, uint min, uint max)
    {
        var last = size - 1;
        switch (mode)
        {
            case 0:
                return size <= 0 ? 0 : ((texel % size) + size) % size;
            case 1:
                return LimitTexel(texel, 0, last);
            case 2:
            {
                var low = LimitTexel((int)min, 0, last);
                var high = LimitTexel((int)max, 0, last);
                if (low > high)
                {
                    (low, high) = (high, low);
                }

                return LimitTexel(texel, low, high);
            }
            default:
                return LimitTexel((texel & (int)min) | (int)max, 0, last);
        }
    }

    /// <summary>Limits a texel index to low .. high; low wins when the range is empty.</summary>
    private static int LimitTexel(int value, int low, int high)
    {
        if (value > high)
        {
            value = high;
        }

        return value < low ? low : value;
    }

    /// <summary>One texel's four bytes as floats; a texel outside the stored data reads as zero.</summary>
    private static (float R, float G, float B, float A) TexelAt(GsTexture texture, int column, int row)
    {
        var offset = ((long)row * texture.Width + column) * 4;
        if (offset < 0 || offset + 3 >= texture.Rgba.Length)
        {
            return (0f, 0f, 0f, 0f);
        }

        var at = (int)offset;
        return (texture.Rgba[at], texture.Rgba[at + 1], texture.Rgba[at + 2], texture.Rgba[at + 3]);
    }

    /// <summary>
    ///     TEX0.TFX with TEX0.TCC, in float: modulate gives Tc x Cv / 128, decal Tc, highlight and highlight 2
    ///     Tc x Cv / 128 + Av. Alpha is At x Av / 128, At, At + Av or At with TCC = 1, and Av with TCC = 0. Every
    ///     channel is then limited to 0 .. 255 without rounding.
    /// </summary>
    internal static (float R, float G, float B, float A) ApplyFunction(
        GsTex0 tex0,
        float vertexR,
        float vertexG,
        float vertexB,
        float vertexA,
        (float R, float G, float B, float A) texel)
    {
        var useTextureAlpha = tex0.Tcc == 1;
        float red;
        float green;
        float blue;
        float alpha;
        switch (tex0.Tfx)
        {
            case 0:
                red = texel.R * vertexR / 128f;
                green = texel.G * vertexG / 128f;
                blue = texel.B * vertexB / 128f;
                alpha = useTextureAlpha ? texel.A * vertexA / 128f : vertexA;
                break;
            case 1:
                red = texel.R;
                green = texel.G;
                blue = texel.B;
                alpha = useTextureAlpha ? texel.A : vertexA;
                break;
            case 2:
                red = texel.R * vertexR / 128f + vertexA;
                green = texel.G * vertexG / 128f + vertexA;
                blue = texel.B * vertexB / 128f + vertexA;
                alpha = useTextureAlpha ? texel.A + vertexA : vertexA;
                break;
            default:
                red = texel.R * vertexR / 128f + vertexA;
                green = texel.G * vertexG / 128f + vertexA;
                blue = texel.B * vertexB / 128f + vertexA;
                alpha = useTextureAlpha ? texel.A : vertexA;
                break;
        }

        return (Math.Clamp(red, 0f, 255f), Math.Clamp(green, 0f, 255f), Math.Clamp(blue, 0f, 255f),
            Math.Clamp(alpha, 0f, 255f));
    }
}
