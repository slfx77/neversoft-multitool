// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>One camera's unit 7 image and the indirect fragment programs sharing it.</summary>
internal sealed class WiiGxIndirectFrame
{
    private readonly Dictionary<WiiGxIndirectMaterialInputs, WiiGxIndirectFragment> _fragments = [];

    private WiiGxIndirectFrame(WiiGxTextureSampler lookup, List<RenderSubmesh> submeshes)
    {
        foreach (var mesh in submeshes)
        {
            if (mesh.WiiIndirect?.Material is { } material && !_fragments.ContainsKey(material))
            {
                _fragments.Add(material, new WiiGxIndirectFragment(material.Base, material.Auxiliary, lookup,
                    material.ScaleS, material.ScaleT, material.MatrixScale));
            }
        }
    }

    internal static WiiGxIndirectFrame? Create(RenderScene scene, Vector3 cameraForward) =>
        scene.WiiIndirectLighting is { } lighting && scene.Submeshes.Exists(static mesh => mesh.WiiIndirect is not null)
            ? new(lighting.CreateLookup(cameraForward), scene.Submeshes) : null;

    internal WiiGxIndirectFragment Fragment(WiiGxIndirectMaterialInputs material) => _fragments[material];
}

internal sealed record WiiGxIndirectTriangle(WiiGxIndirectCoordinates A, WiiGxIndirectCoordinates B,
    WiiGxIndirectCoordinates C, bool Perspective = false)
{
    private Vector3 TextureWeights(Vector3 weights, Vector3 inverseDepth)
    {
        if (!Perspective)
        {
            return weights;
        }
        var weighted = weights * inverseDepth;
        return weighted / (weighted.X + weighted.Y + weighted.Z);
    }

    private static Vector2 Interpolate(Vector2 a, Vector2 b, Vector2 c, Vector3 weights) =>
        a + weights.Y * (b - a) + weights.Z * (c - a);

    private Vector2 BaseAt(Vector3 weights, Vector3 inverseDepth) =>
        Interpolate(A.Base, B.Base, C.Base, TextureWeights(weights, inverseDepth));

    internal void WritePixel(Span<byte> target, WiiGxIndirectFragment fragment, in RenderTriangle triangle,
        Vector3 weights, Vector3 stepX, Vector3 stepY, int px, int py, int samplesPerPixel)
    {
        var inverseDepth = new Vector3(triangle.Z0, triangle.Z1, triangle.Z2);
        var tex = TextureWeights(weights, inverseDepth);
        var color = new Vector4(triangle.R0, triangle.G0, triangle.B0, triangle.A0);
        var raster = color + weights.Y * (new Vector4(triangle.R1, triangle.G1, triangle.B1, triangle.A1) - color) +
                     weights.Z * (new Vector4(triangle.R2, triangle.G2, triangle.B2, triangle.A2) - color);
        raster *= new Vector4(128, 128, 128, 255);

        // GX shares the unperturbed LOD across a 2x2 output-pixel block.
        float ox = ((px / samplesPerPixel & ~1) * samplesPerPixel) + samplesPerPixel * 0.5f - (px + 0.5f);
        float oy = ((py / samplesPerPixel & ~1) * samplesPerPixel) + samplesPerPixel * 0.5f - (py + 0.5f);
        var corner = weights + ox * stepX + oy * stepY;
        var uv00 = BaseAt(corner, inverseDepth);
        var dx = BaseAt(corner + samplesPerPixel * stepX, inverseDepth) - uv00;
        var dy = BaseAt(corner + samplesPerPixel * stepY, inverseDepth) - uv00;
        var rgb = fragment.EvaluateRgb(
            Fixed(Interpolate(A.Base, B.Base, C.Base, tex)),
            Fixed(Interpolate(A.Tangent, B.Tangent, C.Tangent, tex)),
            Fixed(Interpolate(A.Binormal, B.Binormal, C.Binormal, tex)),
            Fixed(Interpolate(A.Lookup, B.Lookup, C.Lookup, tex)),
            fragment.SelectBaseLod(dx, dy), fragment.SelectAuxiliaryLod(dx, dy), raster);

        target[0] = (byte)rgb.X;
        target[1] = (byte)rgb.Y;
        target[2] = (byte)rgb.Z;
        // The PNG alpha channel reports coverage. The original GX pass only writes RGB.
        target[3] = byte.MaxValue;
    }

    private static WiiGxTexelCoord Fixed(Vector2 value) => new((int)(value.X * 128f), (int)(value.Y * 128f));
}
