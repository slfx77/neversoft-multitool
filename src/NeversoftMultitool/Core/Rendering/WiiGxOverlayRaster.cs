// SPDX-License-Identifier: 0BSD
using System.Numerics;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Rendering;

internal sealed record WiiOverlayUvs(Vector2 A, Vector2 B, Vector2 C, bool Perspective = false);

/// <summary>The qualified opaque MP08 material, evaluated on encoded RGBA8 texels at LOD zero.</summary>
internal sealed record WiiGxOverlayRaster(Vector2[] TexCoords, DecodedImage Image, bool Mirrored)
{
    internal void WritePixel(Span<byte> target, RenderSubmesh mesh, in RenderTriangle tri,
        WiiOverlayUvs uv, Vector3 weights, float depth)
    {
        if (uv.Perspective)
        {
            // PerspectiveProjector stores 1/view depth at each post-clip corner.
            weights *= new Vector3(tri.Z0, tri.Z1, tri.Z2) / depth;
        }
        var baseUv = weights.X * new Vector2(tri.U0, tri.V0) + weights.Y * new Vector2(tri.U1, tri.V1) +
                     weights.Z * new Vector2(tri.U2, tri.V2);
        var overlayUv = weights.X * uv.A + weights.Y * uv.B + weights.Z * uv.C;
        var color = weights.X * new Vector4(tri.R0, tri.G0, tri.B0, tri.A0) +
                    weights.Y * new Vector4(tri.R1, tri.G1, tri.B1, tri.A1) +
                    weights.Z * new Vector4(tri.R2, tri.G2, tri.B2, tri.A2);
        var lower = Sample(mesh.TextureData!, mesh.TextureWidth, mesh.TextureHeight, baseUv);
        var upper = Sample(Image.Pixels.Span, Image.Width, Image.Height, overlayUv);
        // Model RGB is byte/128. Apply both TEV scale-two operations, with the original intermediate clamp.
        var lit = Vector3.Clamp(new Vector3(color.X, color.Y, color.Z) * (256f / 255f), Vector3.Zero, Vector3.One);
        var a = Vector3.Min(2f * new Vector3(lower.X, lower.Y, lower.Z) * lit, new Vector3(255f));
        var b = Vector3.Min(2f * new Vector3(upper.X, upper.Y, upper.Z) * lit, new Vector3(255f));
        var result = Vector3.Clamp(Vector3.Lerp(a, b, upper.W / 255f * color.W), Vector3.Zero, new Vector3(255f));
        target[0] = (byte)MathF.Round(result.X);
        target[1] = (byte)MathF.Round(result.Y);
        target[2] = (byte)MathF.Round(result.Z);
        target[3] = 255;
    }

    private static Vector4 Sample(ReadOnlySpan<byte> pixels, int width, int height, Vector2 uv)
    {
        var x = (uv.X - MathF.Floor(uv.X)) * width - 0.5f;
        var y = (uv.Y - MathF.Floor(uv.Y)) * height - 0.5f;
        var left = (int)MathF.Floor(x);
        var top = (int)MathF.Floor(y);
        var fx = x - left;
        var fy = y - top;
        left = (left + width) % width;
        top = (top + height) % height;
        var right = (left + 1) % width;
        var bottom = (top + 1) % height;
        return Vector4.Lerp(
            Vector4.Lerp(Texel(pixels, top * width + left), Texel(pixels, top * width + right), fx),
            Vector4.Lerp(Texel(pixels, bottom * width + left), Texel(pixels, bottom * width + right), fx), fy);
    }

    private static Vector4 Texel(ReadOnlySpan<byte> pixels, int index)
    {
        var offset = index * 4;
        return new Vector4(pixels[offset], pixels[offset + 1], pixels[offset + 2], pixels[offset + 3]);
    }
}
