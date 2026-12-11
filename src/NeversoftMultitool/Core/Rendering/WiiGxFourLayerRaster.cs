// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Rendering;

internal readonly record struct WiiFourLayerCorner(Vector2 Uv0, Vector2 Uv1, Vector2 Uv2, Vector2 Uv3)
{
    internal Vector2 this[int i] => i switch
    {
        0 => Uv0, 1 => Uv1, 2 => Uv2, 3 => Uv3, _ => throw new ArgumentOutOfRangeException(nameof(i))
    };

    internal static WiiFourLayerCorner Lerp(WiiFourLayerCorner a, WiiFourLayerCorner b, float t) =>
        new(Vector2.Lerp(a.Uv0, b.Uv0, t), Vector2.Lerp(a.Uv1, b.Uv1, t),
            Vector2.Lerp(a.Uv2, b.Uv2, t), Vector2.Lerp(a.Uv3, b.Uv3, t));
}

internal sealed record WiiFourLayerTriangle(WiiFourLayerCorner A, WiiFourLayerCorner B, WiiFourLayerCorner C,
    bool Perspective = false)
{
    internal Vector2 Uv(int lane, Vector3 w)
    {
        var first = A[lane];
        return first + w.Y * (B[lane] - first) + w.Z * (C[lane] - first);
    }

    internal Vector3 TextureWeights(Vector3 weights, Vector3 inverseDepth)
    {
        if (!Perspective)
        {
            return weights;
        }
        var weighted = weights * inverseDepth;
        return weighted / (weighted.X + weighted.Y + weighted.Z);
    }
}

internal sealed record WiiGxFourLayerRaster(WiiGxFourLayerTexture[] Layers, WiiFourLayerCorner[] Uvs,
    bool Mirrored, float UOffset)
{
    internal static float Scroll(float seconds)
    {
        // The game clock is an unsigned millisecond counter; PPC truncates q before clearing its low four bits.
        var milliseconds = (uint)Math.Clamp(Math.Floor(seconds * 1000d), 0d, uint.MaxValue);
        float q = -(milliseconds * 0.001f) + 8f;
        float r = q - ((int)q & ~15);
        return r < 0f ? r + 8f : r - 8f;
    }

    internal void WritePixel(Span<byte> target, in RenderTriangle triangle, WiiFourLayerTriangle uvs,
        Vector3 w, Vector3 stepX, Vector3 stepY, int px, int py, int samplesPerPixel)
    {
        var inverseDepth = new Vector3(triangle.Z0, triangle.Z1, triangle.Z2);
        var uvWeights = uvs.TextureWeights(w, inverseDepth);
        // GX interpolates raster colour on screen-space planes, separately from perspective-correct UVs.
        var first = new Vector4(triangle.R0, triangle.G0, triangle.B0, triangle.A0);
        var raw = first + w.Y * (new Vector4(triangle.R1, triangle.G1, triangle.B1, triangle.A1) - first) +
                  w.Z * (new Vector4(triangle.R2, triangle.G2, triangle.B2, triangle.A2) - first);
        var raster = Vector4.Clamp(raw * new Vector4(128, 128, 128, 255), Vector4.Zero, new Vector4(255));
        // LOD is shared by a 2x2 block of output pixels. SSAA positions are in subpixels.
        float ox = ((px / samplesPerPixel & ~1) * samplesPerPixel) + samplesPerPixel * 0.5f - (px + 0.5f);
        float oy = ((py / samplesPerPixel & ~1) * samplesPerPixel) + samplesPerPixel * 0.5f - (py + 0.5f);
        var corner = w + ox * stepX + oy * stepY;
        var uv00 = uvs.Uv(2, uvs.TextureWeights(corner, inverseDepth));
        var dx = uvs.Uv(2, uvs.TextureWeights(corner + samplesPerPixel * stepX, inverseDepth)) - uv00;
        var dy = uvs.Uv(2, uvs.TextureWeights(corner + samplesPerPixel * stepY, inverseDepth)) - uv00;
        var mip = Layers[2].SelectMip(dx, dy);
        int r = 0, g = 0, b = 0, sourceAlpha = 0;
        for (var i = 0; i < 4; i++)
        {
            var uv = uvs.Uv(i, uvWeights);
            if (i == 1)
            {
                uv.X += UOffset;
            }
            var sample = Layers[i].Sample(uv, i == 2 ? mip : 0);
            var alpha = Product((int)sample.W, (int)raster.W, 1);
            var red = Product((int)sample.X, Product((int)raster.X, i == 0 ? 66 : 255, 2), 2);
            var green = Product((int)sample.Y, Product((int)raster.Y, i == 0 ? 193 : 255, 2), 2);
            var blue = Product((int)sample.Z, Product((int)raster.Z, i == 0 ? 204 : 255, 2), 2);
            if (i == 0)
            {
                (r, g, b, sourceAlpha) = (red, green, blue, alpha);
            }
            else
            {
                int factor = alpha + (alpha >> 7);
                r = Mix(r, red, factor);
                g = Mix(g, green, factor);
                b = Mix(b, blue, factor);
            }
        }

        int sf = sourceAlpha + (sourceAlpha >> 7);
        target[0] = (byte)Math.Min(255, target[0] + ((r * sf) >> 8));
        target[1] = (byte)Math.Min(255, target[1] + ((g * sf) >> 8));
        target[2] = (byte)Math.Min(255, target[2] + ((b * sf) >> 8));
    }

    private static int Product(int value, int fraction, int scale) =>
        Math.Min(255, (value * (fraction + (fraction >> 7)) * scale + 128) >> 8);

    private static int Mix(int a, int b, int factor) => (a * (256 - factor) + b * factor + 128) >> 8;
}
