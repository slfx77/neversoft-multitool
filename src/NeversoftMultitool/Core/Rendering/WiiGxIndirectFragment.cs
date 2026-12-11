// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Native GX texel coordinates with seven fractional bits and signed 24-bit wrap.</summary>
internal readonly record struct WiiGxTexelCoord
{
    internal WiiGxTexelCoord(int s128, int t128)
    {
        S128 = (s128 << 8) >> 8;
        T128 = (t128 << 8) >> 8;
    }

    internal int S128 { get; }
    internal int T128 { get; }
}

/// <summary>Evaluates the six-stage opaque Wii indirect program. RGB is written; framebuffer alpha is preserved.</summary>
internal sealed class WiiGxIndirectFragment
{
    private readonly WiiGxTextureSampler _base;
    private readonly WiiGxTextureSampler _auxiliary;
    private readonly WiiGxTextureSampler _lookup;
    private readonly int _scaleS, _scaleT, _matrixShift;

    internal WiiGxIndirectFragment(WiiGxTextureSampler baseSampler, WiiGxTextureSampler auxiliarySampler,
        WiiGxTextureSampler lookupSampler, int scaleS, int scaleT, int matrixScale)
    {
        if (matrixScale is < 15 or > 17 ||
            !((scaleS == 0 && scaleT == 0) || (scaleS == 1 && scaleT == 1 && matrixScale == 15)))
        {
            throw new InvalidDataException("Unsupported Wii indirect texture scales.");
        }
        _base = baseSampler;
        _auxiliary = auxiliarySampler;
        _lookup = lookupSampler;
        _scaleS = scaleS;
        _scaleT = scaleT;
        _matrixShift = 17 - matrixScale;
    }

    // All materials drawn with the same original lighting state can share this unit 7 sampler.
    internal static WiiGxTextureSampler CreateLookupSampler(float ambient, float specularStrength, Vector3 viewLightDirection) =>
        new([WiiGxIndirectLightLookup.Create(64, ambient, specularStrength, viewLightDirection)], 0x90, 0);

    internal WiiGxTextureLod SelectBaseLod(Vector2 dx, Vector2 dy) => _base.SelectTexelLod(dx, dy);

    // GX selects indirect LOD using the original gradients, before shifting the sample coordinate.
    internal WiiGxTextureLod SelectAuxiliaryLod(Vector2 dx, Vector2 dy) => _auxiliary.SelectTexelLod(dx, dy);

    // Coordinates are already SU-scaled by their own texgen. The two LODs come from their original
    // unperturbed gradients. The supplied lookup is the view-dependent unit 7 image, sampled at LOD zero.
    internal Vector3 EvaluateRgb(WiiGxTexelCoord uv0, WiiGxTexelCoord coord1, WiiGxTexelCoord coord2,
        WiiGxTexelCoord coord3, WiiGxTextureLod baseLod, WiiGxTextureLod auxiliaryLod, Vector4 rasterBytes)
    {
        var color = _base.SampleNative(uv0.S128, uv0.T128, baseLod);
        var bump = _auxiliary.SampleNative(uv0.S128 >> _scaleS, uv0.T128 >> _scaleT, auxiliaryLod);
        // The indirect unit routes sampled A,B,G to S,T,U. An IA8 image supplies intensity in B.
        var uv = LookupCoordinate(coord1, coord2, coord3, (int)bump.W - 128, (int)bump.Z - 128);
        var light = _lookup.SampleNative(uv.S128, uv.T128, new WiiGxTextureLod(0, true));
        var highlight = Product(25, (int)light.W, 1);
        return new Vector3(
            Shade((int)color.X, rasterBytes.X, (int)light.X, highlight),
            Shade((int)color.Y, rasterBytes.Y, (int)light.Y, highlight),
            Shade((int)color.Z, rasterBytes.Z, (int)light.Z, highlight));
    }

    internal WiiGxTexelCoord LookupCoordinate(WiiGxTexelCoord coord1, WiiGxTexelCoord coord2,
        WiiGxTexelCoord coord3, int biasedAlpha, int biasedIntensity)
    {
        // Stages 2 and 3 use the S and T indirect matrix modes. Their regular coordinates wrap to zero;
        // stage 4 adds its regular coordinate and stage 5 reuses that sum for the same lookup.
        int Offset(int operand, int sample) => ((operand * sample) >> 8) >> _matrixShift;
        return new WiiGxTexelCoord(
            Offset(coord1.S128, biasedAlpha) + Offset(coord2.S128, biasedIntensity) + coord3.S128,
            Offset(coord1.T128, biasedAlpha) + Offset(coord2.T128, biasedIntensity) + coord3.T128);
    }

    private static int Shade(int diffuse, float raster, int intensity, int highlight)
    {
        var prelit = Product((int)Math.Clamp(raster, 0, 255), 255, 2);
        var modulated = Product(diffuse, prelit, 2);
        return Math.Min(255, Product(modulated, intensity, 1) + highlight);
    }

    // Fixed-point GX color interpolation rounds once after applying the stage scale.
    private static int Product(int a, int c, int scale) => Math.Min(255, (scale * a * (c + (c >> 7)) + 128) >> 8);
}
