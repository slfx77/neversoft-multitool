// SPDX-License-Identifier: 0BSD
using System.Numerics;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Rebuilds the stock Wii indirect light and specular texture in NMT image row order.</summary>
internal static class WiiGxIndirectLightLookup
{
    private const float SpecularStart = 27.658639907836914f;
    private const float SpecularEnd = 31.937440872192383f;

    internal static DecodedImage Create(int width, float ambient, float specularStrength, Vector3 viewLightDirection)
    {
        if (width <= 0 || (width & 1) != 0 || (long)width * width > Array.MaxLength / 4)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "The paired lookup requires a positive even width.");
        }

        if (!float.IsFinite(ambient) || ambient is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(ambient));
        }

        var specularLevel = 255f * specularStrength;
        if (!float.IsFinite(specularLevel) || specularLevel < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(specularStrength));
        }

        if (!float.IsFinite(viewLightDirection.X) || !float.IsFinite(viewLightDirection.Y) ||
            !float.IsFinite(viewLightDirection.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(viewLightDirection));
        }

        var half = ScaleHalfVector(viewLightDirection + Vector3.UnitZ, 2f * MathF.Sqrt(specularLevel));
        var ambientLevel = 255f * ambient;
        // Retail 80168B50/70 rounds the product before subtracting it from 255.
        var diffuseLevel = 255f - ambientLevel;
        var outside = TruncateByte(ambientLevel);
        var step = 2.4f / width;
        var pixels = new byte[width * width * 4];
        var y = -1.2f;
        for (var row = 0; row < width; row++, y += step)
        {
            var rowOffset = (width - 1 - row) * width * 4;
            var ySquared = y * y;
            var x = -1.2f;
            for (var column = 0; column < width / 2; column++, x += step)
            {
                var left = rowOffset + column * 4;
                var right = rowOffset + (width - 1 - column) * 4;
                var radiusSquared = MathF.FusedMultiplyAdd(x, x, ySquared);
                if (radiusSquared >= 1f)
                {
                    WritePixel(pixels, left, outside, 0);
                    WritePixel(pixels, right, outside, 0);
                    continue;
                }

                // Both pixels reuse the left sample's z, even though the right sample's x differs by one step.
                var z = MathF.Sqrt(1f - radiusSquared);
                var intensity = TruncateByte(MathF.FusedMultiplyAdd(diffuseLevel, z, ambientLevel));
                WritePixel(pixels, left, intensity, Specular(x, y, z, half));
                WritePixel(pixels, right, intensity, Specular(-x - step, y, z, half));
            }
        }

        return new DecodedImage(width, width, pixels);
    }

    private static Vector3 ScaleHalfVector(Vector3 half, float gain)
    {
        if (half == Vector3.Zero || gain == 0)
        {
            return Vector3.Zero;
        }

        var scale = gain / MathF.Sqrt(LengthSquared(half));
        if (float.IsFinite(scale) && scale > 0)
        {
            return half * scale;
        }

        // Rescale exceptionally large or small finite inputs to avoid overflow or underflow in the norm.
        var maximum = MathF.Max(MathF.Abs(half.X), MathF.Max(MathF.Abs(half.Y), MathF.Abs(half.Z)));
        var scaled = new Vector3(half.X / maximum, half.Y / maximum, half.Z / maximum);
        return scaled * (gain / MathF.Sqrt(LengthSquared(scaled)));
    }

    private static float LengthSquared(Vector3 value) =>
        MathF.FusedMultiplyAdd(value.Z, value.Z, value.X * value.X) + value.Y * value.Y;

    private static byte Specular(float x, float y, float z, Vector3 half)
    {
        // The paired-single dot helper at 802EE364 adds the rounded z term after the x/y multiply-add.
        var dot = MathF.FusedMultiplyAdd(x, half.X, y * half.Y) + z * half.Z;
        if (dot <= SpecularStart)
        {
            return 0;
        }

        return dot >= SpecularEnd ? byte.MaxValue : TruncateByte(dot * dot - 765f);
    }

    private static byte TruncateByte(float value) => (byte)Math.Clamp(value, 0f, 255f);

    private static void WritePixel(Span<byte> pixels, int offset, byte intensity, byte alpha)
    {
        pixels[offset] = intensity;
        pixels[offset + 1] = intensity;
        pixels[offset + 2] = intensity;
        pixels[offset + 3] = alpha;
    }
}
