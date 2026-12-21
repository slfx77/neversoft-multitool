// SPDX-License-Identifier: 0BSD

using System.Numerics;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Reads the base color texture of a submesh. Colors are bytes held in floats, 0 to 255.</summary>
internal static class RenderTextureSampler
{
    /// <summary>Reads the one texel under a coordinate.</summary>
    internal static Vector4 Nearest(RenderSubmesh submesh, byte[] texture, float u, float v)
    {
        var x = Math.Clamp((int)(Wrap(u, submesh.WrapU) * submesh.TextureWidth), 0, submesh.TextureWidth - 1);
        var y = Math.Clamp((int)(Wrap(v, submesh.WrapV) * submesh.TextureHeight), 0, submesh.TextureHeight - 1);
        return Texel(submesh, texture, x, y);
    }

    /// <summary>
    ///     Mixes the four texels around a coordinate. Each color counts by its alpha, so the unseen color of a transparent
    ///     texel makes no fringe round a cut-out.
    /// </summary>
    internal static Vector4 Smooth(RenderSubmesh submesh, byte[] texture, float u, float v)
    {
        var x = u * submesh.TextureWidth - 0.5f;
        var y = v * submesh.TextureHeight - 0.5f;
        var left = MathF.Floor(x);
        var top = MathF.Floor(y);
        var right = x - left;
        var down = y - top;
        var x0 = Index((int)left, submesh.TextureWidth, submesh.WrapU);
        var x1 = Index((int)left + 1, submesh.TextureWidth, submesh.WrapU);
        var y0 = Index((int)top, submesh.TextureHeight, submesh.WrapV);
        var y1 = Index((int)top + 1, submesh.TextureHeight, submesh.WrapV);
        var a = Texel(submesh, texture, x0, y0);
        var b = Texel(submesh, texture, x1, y0);
        var c = Texel(submesh, texture, x0, y1);
        var d = Texel(submesh, texture, x1, y1);
        var weights = new Vector4((1f - right) * (1f - down), right * (1f - down), (1f - right) * down, right * down);
        var alpha = Vector4.Dot(weights, new Vector4(a.W, b.W, c.W, d.W));
        if (alpha > 0f)
        {
            weights = new Vector4(weights.X * a.W, weights.Y * b.W, weights.Z * c.W, weights.W * d.W) / alpha;
        }

        var color = a * weights.X + b * weights.Y + c * weights.Z + d * weights.W;
        return color with { W = alpha };
    }

    private static Vector4 Texel(RenderSubmesh submesh, byte[] texture, int x, int y)
    {
        var at = (y * submesh.TextureWidth + x) * 4;
        return new Vector4(texture[at], texture[at + 1], texture[at + 2], texture[at + 3]);
    }

    /// <summary>Takes a texel number into the texture, the way its material says.</summary>
    private static int Index(int texel, int size, TextureWrapMode mode)
    {
        switch (mode)
        {
            case TextureWrapMode.CLAMP_TO_EDGE:
                return Math.Clamp(texel, 0, size - 1);
            case TextureWrapMode.MIRRORED_REPEAT:
                var mirrored = Modulo(texel, 2 * size);
                return mirrored < size ? mirrored : 2 * size - 1 - mirrored;
            default:
                return Modulo(texel, size);
        }
    }

    private static int Modulo(int value, int size)
    {
        var rest = value % size;
        return rest < 0 ? rest + size : rest;
    }

    /// <summary>Takes a texture coordinate into the texture, the way its material says.</summary>
    private static float Wrap(float coordinate, TextureWrapMode mode) => mode switch
    {
        TextureWrapMode.CLAMP_TO_EDGE => Math.Clamp(coordinate, 0f, 1f),
        TextureWrapMode.MIRRORED_REPEAT => 1f - MathF.Abs(1f - (coordinate - 2f * MathF.Floor(coordinate / 2f))),
        _ => coordinate - MathF.Floor(coordinate)
    };
}
