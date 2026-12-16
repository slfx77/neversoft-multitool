using System.Numerics;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>
///     Scanline triangle rasterizer with per-pixel Z-buffer, normal-based lighting,
///     vertex colors, one nearest-sampled texture, and alpha testing or blending.
///     Ported from Xbox360MemoryCarver's NifScanlineRasterizer.
/// </summary>
internal static class SoftwareRasterizer
{
    // Lighting constants — soft fill for low-poly game models
    private const float SkyAmbient = 0.65f;
    private const float GroundAmbient = 0.45f;
    private const float LightIntensity = 0.40f;

    private static readonly Vector3 LightDir = Vector3.Normalize(new Vector3(0.3f, 0.2f, 1.0f));
    private static readonly Vector3 HalfVec = Vector3.Normalize(LightDir + Vector3.UnitZ);
    private static readonly float HdotNegL = Vector3.Dot(HalfVec, -LightDir);

    /// <summary>
    ///     Rasterize a single filled triangle into the pixel/depth buffers.
    /// </summary>
    internal static void RasterizeTriangle(byte[] pixels, float[] depthBuffer,
        int width, int height, RenderTriangle tri,
        List<RenderSubmesh>? submeshes = null, int samplesPerPixel = 1, WiiGxIndirectFrame? indirectFrame = null)
    {
        // Bounding box (clipped to image)
        var minPx = Math.Max(0, (int)MathF.Floor(MathF.Min(tri.Sx0, MathF.Min(tri.Sx1, tri.Sx2))));
        var maxPx = Math.Min(width - 1, (int)MathF.Ceiling(MathF.Max(tri.Sx0, MathF.Max(tri.Sx1, tri.Sx2))));
        var minPy = Math.Max(0, (int)MathF.Floor(MathF.Min(tri.Sy0, MathF.Min(tri.Sy1, tri.Sy2))));
        var maxPy = Math.Min(height - 1, (int)MathF.Ceiling(MathF.Max(tri.Sy0, MathF.Max(tri.Sy1, tri.Sy2))));

        if (minPx > maxPx || minPy > maxPy)
        {
            return;
        }

        // Edge function denominator — sign indicates winding
        var denom = (tri.Sy1 - tri.Sy2) * (tri.Sx0 - tri.Sx2) +
                    (tri.Sx2 - tri.Sx1) * (tri.Sy0 - tri.Sy2);
        if (MathF.Abs(denom) < 0.0001f)
        {
            return; // Degenerate
        }

        var isBackFacing = denom > 0;
        var submesh = submeshes != null && (uint)tri.SubmeshIndex < (uint)submeshes.Count
            ? submeshes[tri.SubmeshIndex] : null;
        var overlay = submesh?.WiiOverlay;
        var fourLayer = submesh?.WiiFourLayer;
        var indirect = indirectFrame is not null && tri.WiiIndirectUvs is not null && submesh?.WiiIndirect is { } geometry
            ? indirectFrame.Fragment(geometry.Material) : null;
        var mirrored = overlay?.Mirrored ?? fourLayer?.Mirrored ?? (indirect is not null ? false : (bool?)null);
        if (mirrored.HasValue ? isBackFacing == mirrored.Value : isBackFacing && !tri.IsDoubleSided)
        {
            return;
        }

        var invDenom = 1f / denom;
        Vector3 stepX = default, stepY = default;
        if (fourLayer is not null || indirect is not null)
        {
            stepX = new Vector3(tri.Sy1 - tri.Sy2, tri.Sy2 - tri.Sy0, tri.Sy0 - tri.Sy1) * invDenom;
            stepY = new Vector3(tri.Sx2 - tri.Sx1, tri.Sx0 - tri.Sx2, tri.Sx1 - tri.Sx0) * invDenom;
        }
        var unlit = submesh?.IsUnlit == true;
        var useLinearBaseColor = unlit || submesh?.TextureData is not null;
        var isBlended = submesh?.IsBlended == true && !mirrored.HasValue;
        // A blended layer often lies exactly on a solid one that has the same corners in another order.
        var layerTolerance = isBlended ? 1e-5f * (MathF.Abs(tri.Z0) + MathF.Abs(tri.Z1) + MathF.Abs(tri.Z2)) : 0f;

        for (var py = minPy; py <= maxPy; py++)
        {
            for (var px = minPx; px <= maxPx; px++)
            {
                var cx = px + 0.5f;
                var cy = py + 0.5f;

                // Barycentric coordinates
                var w0 = ((tri.Sy1 - tri.Sy2) * (cx - tri.Sx2) +
                          (tri.Sx2 - tri.Sx1) * (cy - tri.Sy2)) * invDenom;
                var w1 = ((tri.Sy2 - tri.Sy0) * (cx - tri.Sx2) +
                          (tri.Sx0 - tri.Sx2) * (cy - tri.Sy2)) * invDenom;
                var w2 = 1f - w0 - w1;

                if (w0 < 0 || w1 < 0 || w2 < 0)
                {
                    continue;
                }

                // Depth test
                var z = tri.Z0 * w0 + tri.Z1 * w1 + tri.Z2 * w2;
                var idx = py * width + px;
                // GX ZMODE 0x17 accepts equal depth on the qualified Wii material.
                if (mirrored.HasValue || isBlended ? z + layerTolerance < depthBuffer[idx] : z <= depthBuffer[idx])
                {
                    continue;
                }

                var prevDepth = depthBuffer[idx];
                depthBuffer[idx] = z;

                if (fourLayer is not null && tri.WiiFourLayerUvs is { } fourUvs)
                {
                    fourLayer.WritePixel(pixels.AsSpan(idx * 4, 4), tri, fourUvs,
                        new Vector3(w0, w1, w2), stepX, stepY, px, py, samplesPerPixel);
                    continue;
                }
                if (overlay is not null && tri.OverlayUvs is { } overlayUvs)
                {
                    overlay.WritePixel(pixels.AsSpan(idx * 4, 4), submesh!, tri, overlayUvs, new Vector3(w0, w1, w2), z);
                    continue;
                }
                if (indirect is not null && tri.WiiIndirectUvs is { } indirectUvs)
                {
                    indirectUvs.WritePixel(pixels.AsSpan(idx * 4, 4), indirect, tri,
                        new Vector3(w0, w1, w2), stepX, stepY, px, py, samplesPerPixel);
                    continue;
                }
                if (tri.IsPerspective)
                {
                    // Equal steps on the screen are not equal steps on a surface that leads away from the eye.
                    (w0, w1) = (w0 * tri.Z0 / z, w1 * tri.Z1 / z);
                    w2 = 1f - w0 - w1;
                }

                // Compute shade
                float shade;
                if (unlit)
                {
                    shade = 1f;
                }
                else if (tri.HasNormals)
                {
                    var nx = tri.Nx0 * w0 + tri.Nx1 * w1 + tri.Nx2 * w2;
                    var ny = tri.Ny0 * w0 + tri.Ny1 * w1 + tri.Ny2 * w2;
                    var nz = tri.Nz0 * w0 + tri.Nz1 * w1 + tri.Nz2 * w2;

                    if (isBackFacing)
                    {
                        nx = -nx;
                        ny = -ny;
                        nz = -nz;
                    }

                    var nLen = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                    if (nLen > 0.001f)
                    {
                        nx /= nLen;
                        ny /= nLen;
                        nz /= nLen;
                    }

                    shade = ComputeShade(nx, ny, nz, tri.IsDoubleSided);
                }
                else
                {
                    shade = tri.FlatShade;
                }

                // Sample texture if available
                float texR = 255f, texG = 255f, texB = 255f, texA = 255f;
                if (submesh is { TextureData: { } texture })
                {
                    var u = tri.U0 * w0 + tri.U1 * w1 + tri.U2 * w2;
                    var v = tri.V0 * w0 + tri.V1 * w1 + tri.V2 * w2;

                    u = Wrap(u, submesh.WrapU);
                    v = Wrap(v, submesh.WrapV);

                    // Nearest-neighbor sample
                    var tx = Math.Clamp((int)(u * submesh.TextureWidth), 0, submesh.TextureWidth - 1);
                    var ty = Math.Clamp((int)(v * submesh.TextureHeight), 0, submesh.TextureHeight - 1);
                    var tIdx = (ty * submesh.TextureWidth + tx) * 4;
                    texR = texture[tIdx];
                    texG = texture[tIdx + 1];
                    texB = texture[tIdx + 2];
                    texA = texture[tIdx + 3];
                }

                // MASK alpha test. glTF base-color alpha is the product of the
                // sampled texture, material factor, and vertex color.
                var effectiveAlpha = texA / 255f;
                if (submesh != null)
                {
                    effectiveAlpha *= submesh.BaseColorA;
                }

                if (tri.HasVertexColors)
                {
                    effectiveAlpha *= tri.A0 * w0 + tri.A1 * w1 + tri.A2 * w2;
                }

                if (submesh is { AlphaMode: 1 } && effectiveAlpha < submesh.AlphaCutoff)
                {
                    depthBuffer[idx] = prevDepth; // restore depth
                    continue;
                }

                if (isBlended)
                {
                    // What lies behind shows through, and further layers may follow at this depth.
                    depthBuffer[idx] = prevDepth;
                    if (effectiveAlpha <= 0f)
                    {
                        continue;
                    }
                }

                // Base color: texture * vertex color * base color factor * shade
                float fr, fg, fb;
                var bcR = submesh?.BaseColorR ?? 1f;
                var bcG = submesh?.BaseColorG ?? 1f;
                var bcB = submesh?.BaseColorB ?? 1f;
                if (useLinearBaseColor)
                {
                    var linearTexR = SrgbByteToLinear(texR);
                    var linearTexG = SrgbByteToLinear(texG);
                    var linearTexB = SrgbByteToLinear(texB);

                    if (tri.HasVertexColors)
                    {
                        var cr = tri.R0 * w0 + tri.R1 * w1 + tri.R2 * w2;
                        var cg = tri.G0 * w0 + tri.G1 * w1 + tri.G2 * w2;
                        var cb = tri.B0 * w0 + tri.B1 * w1 + tri.B2 * w2;
                        fr = LinearToSrgbByte(linearTexR * cr * bcR * shade);
                        fg = LinearToSrgbByte(linearTexG * cg * bcG * shade);
                        fb = LinearToSrgbByte(linearTexB * cb * bcB * shade);
                    }
                    else
                    {
                        fr = LinearToSrgbByte(linearTexR * bcR * shade);
                        fg = LinearToSrgbByte(linearTexG * bcG * shade);
                        fb = LinearToSrgbByte(linearTexB * bcB * shade);
                    }
                }
                else if (tri.HasVertexColors)
                {
                    var cr = tri.R0 * w0 + tri.R1 * w1 + tri.R2 * w2;
                    var cg = tri.G0 * w0 + tri.G1 * w1 + tri.G2 * w2;
                    var cb = tri.B0 * w0 + tri.B1 * w1 + tri.B2 * w2;
                    fr = cr * bcR * 255f * shade;
                    fg = cg * bcG * 255f * shade;
                    fb = cb * bcB * 255f * shade;
                }
                else
                {
                    fr = 200f * bcR * shade;
                    fg = 200f * bcG * shade;
                    fb = 200f * bcB * shade;
                }

                var pIdx = idx * 4;
                if (isBlended)
                {
                    Mix(pixels.AsSpan(pIdx, 4), fr, fg, fb, Math.Min(effectiveAlpha, 1f));
                    continue;
                }

                pixels[pIdx + 0] = (byte)Math.Clamp((int)fr, 0, 255);
                pixels[pIdx + 1] = (byte)Math.Clamp((int)fg, 0, 255);
                pixels[pIdx + 2] = (byte)Math.Clamp((int)fb, 0, 255);
                pixels[pIdx + 3] = 255;
            }
        }
    }

    /// <summary>Takes a texture coordinate into the texture, the way its material says.</summary>
    private static float Wrap(float coordinate, TextureWrapMode mode)
    {
        return mode switch
        {
            TextureWrapMode.CLAMP_TO_EDGE => Math.Clamp(coordinate, 0f, 1f),
            TextureWrapMode.MIRRORED_REPEAT => 1f - MathF.Abs(1f - (coordinate - 2f * MathF.Floor(coordinate / 2f))),
            _ => coordinate - MathF.Floor(coordinate)
        };
    }

    /// <summary>Lays a color over a pixel whose background may still be empty.</summary>
    private static void Mix(Span<byte> pixel, float red, float green, float blue, float alpha)
    {
        var below = pixel[3] / 255f * (1f - alpha);
        var total = alpha + below;
        pixel[0] = (byte)Math.Clamp((int)((red * alpha + pixel[0] * below) / total), 0, 255);
        pixel[1] = (byte)Math.Clamp((int)((green * alpha + pixel[1] * below) / total), 0, 255);
        pixel[2] = (byte)Math.Clamp((int)((blue * alpha + pixel[2] * below) / total), 0, 255);
        pixel[3] = (byte)Math.Clamp((int)MathF.Round(total * 255f), 0, 255);
    }

    private static float SrgbByteToLinear(float value)
    {
        value = Math.Clamp(value / 255f, 0f, 1f);
        return value <= 0.04045f
            ? value / 12.92f
            : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
    }

    private static float LinearToSrgbByte(float value)
    {
        value = Math.Max(value, 0f);
        var encoded = value <= 0.0031308f
            ? value * 12.92f
            : 1.055f * MathF.Pow(value, 1f / 2.4f) - 0.055f;
        return Math.Clamp(encoded * 255f, 0f, 255f);
    }

    /// <summary>
    ///     Hemisphere ambient + directional + Fresnel rim light shading.
    ///     Ported from NifSpriteRenderer.ComputeShade.
    /// </summary>
    internal static float ComputeShade(float nx, float ny, float nz, bool twoSided = false)
    {
        // Hemisphere ambient: blend sky/ground based on vertical normal component
        var hemiBlend = -ny * 0.5f + 0.5f;
        var ambient = GroundAmbient + (SkyAmbient - GroundAmbient) * hemiBlend;

        // Diffuse with wrap lighting
        const float wrap = 0.25f;
        var rawNdotL = nx * LightDir.X + ny * LightDir.Y + nz * LightDir.Z;
        if (twoSided)
        {
            rawNdotL = MathF.Abs(rawNdotL);
        }

        var ndotL = MathF.Max(0, (rawNdotL + wrap) / (1f + wrap));

        // Fresnel rim light
        var ndotH = MathF.Max(0, nx * HalfVec.X + ny * HalfVec.Y + nz * HalfVec.Z);
        var oneMinusNdotH = 1f - ndotH;
        var fresnel = MathF.Max(0, HdotNegL) * oneMinusNdotH * oneMinusNdotH;

        var directional = MathF.Min(LightIntensity * ndotL + LightIntensity * fresnel * 0.5f, 1f);
        return Math.Clamp(directional + ambient, 0f, 1f);
    }

    /// <summary>
    ///     Downsample a supersampled RGBA buffer by a given factor using box filter.
    ///     Ported from NifSpriteRenderer.Downsample.
    /// </summary>
    internal static byte[] Downsample(byte[] src, int srcW, int srcH, int factor)
    {
        var dstW = srcW / factor;
        var dstH = srcH / factor;
        var dst = new byte[dstW * dstH * 4];
        var invArea = 1f / (factor * factor);

        for (var dy = 0; dy < dstH; dy++)
        {
            for (var dx = 0; dx < dstW; dx++)
            {
                float r = 0, g = 0, b = 0, a = 0;
                var sx0 = dx * factor;
                var sy0 = dy * factor;

                for (var sy = sy0; sy < sy0 + factor; sy++)
                {
                    var rowOff = sy * srcW * 4 + sx0 * 4;
                    for (var sx = 0; sx < factor; sx++)
                    {
                        var i = rowOff + sx * 4;
                        r += src[i];
                        g += src[i + 1];
                        b += src[i + 2];
                        a += src[i + 3];
                    }
                }

                var dIdx = (dy * dstW + dx) * 4;
                dst[dIdx] = (byte)(r * invArea);
                dst[dIdx + 1] = (byte)(g * invArea);
                dst[dIdx + 2] = (byte)(b * invArea);
                dst[dIdx + 3] = (byte)(a * invArea);
            }
        }

        return dst;
    }
}
