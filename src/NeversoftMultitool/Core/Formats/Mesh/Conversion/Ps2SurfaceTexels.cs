// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>What a PS2 surface shows at a place on it.</summary>
/// <param name="surface">The surface.</param>
/// <param name="picture">Its picture, or null when it has none.</param>
internal sealed class Ps2SurfaceTexels(Ps2GeomLeaf surface, DecodedImage? picture)
{
    private readonly byte[] _pixels = picture?.Pixels.ToArray() ?? [255, 255, 255, 255];
    private readonly bool _clampU = (surface.DmaClamp1 & 3) != 0, _clampV = (surface.DmaClamp1 >> 2 & 3) != 0;
    private readonly ulong? _test = Ps2GeomRenderSemantics.UsesAlphaTestMask(surface.DmaTest1) && (surface.DmaTest1 >> 12 & 3) is 0 or 2
        ? surface.DmaTest1
        : null;

    /// <summary>The surface.</summary>
    public Ps2GeomLeaf Surface => surface;

    /// <summary>The size of the picture.</summary>
    public (int Width, int Height) Size { get; } = (picture?.Width ?? 1, picture?.Height ?? 1);

    /// <summary>Where a corner lies on the picture, from its upper left, 1 for one repeat. The console counts V from below.</summary>
    /// <param name="corner">The corner's number.</param>
    public Vector2 Place(int corner) => new(surface.Vertices[corner].U, 1f - surface.Vertices[corner].V);

    /// <summary>Gets a triangle ready to be asked for many places.</summary>
    /// <param name="a">Its first corner.</param>
    /// <param name="b">Its second corner.</param>
    /// <param name="c">Its third corner.</param>
    public Triangle At(int a, int b, int c)
    {
        Vector2 pa = Place(a), pb = Place(b), pc = Place(c);
        var corners = surface.Vertices;
        return new Triangle(new Vector3(pa.X, pb.X, pc.X) * Size.Width, new Vector3(pa.Y, pb.Y, pc.Y) * Size.Height,
            new Vector3(corners[a].A, corners[b].A, corners[c].A) / 128f);
    }

    /// <summary>The picture's color between four texels, from 0 to 1.</summary>
    /// <param name="triangle">The triangle.</param>
    /// <param name="shares">The place on it, as the shares of its corners.</param>
    public Vector4 Color(in Triangle triangle, Vector3 shares)
    {
        float u = Vector3.Dot(triangle.U, shares) - 0.5f, v = Vector3.Dot(triangle.V, shares) - 0.5f;
        float left = MathF.Floor(u), top = MathF.Floor(v);
        int x0 = Wrap((int)left, Size.Width, _clampU), x1 = Wrap((int)left + 1, Size.Width, _clampU);
        int y0 = Wrap((int)top, Size.Height, _clampV) * Size.Width, y1 = Wrap((int)top + 1, Size.Height, _clampV) * Size.Width;
        var upper = Vector4.Lerp(Texel(y0 + x0), Texel(y0 + x1), u - left);
        return Vector4.Lerp(upper, Vector4.Lerp(Texel(y1 + x0), Texel(y1 + x1), u - left), v - top);
    }

    /// <summary>Whether the alpha test lets a texel through (TEST_1). One that fails but is kept all the same counts as let through.</summary>
    /// <param name="alpha">The texel's alpha, 1 for opaque.</param>
    public bool Passes(float alpha)
    {
        if (_test is not { } test)
        {
            return true;
        }

        float value = alpha * 128f, reference = test >> 4 & 0xFF;
        return (test >> 1 & 7) switch
        {
            0 => false,
            2 => value < reference,
            3 => value <= reference,
            5 => value >= reference,
            6 => value > reference,
            _ => true
        };
    }

    private Vector4 Texel(int at) => new Vector4(_pixels[at * 4], _pixels[at * 4 + 1], _pixels[at * 4 + 2], _pixels[at * 4 + 3]) / 255f;

    private static int Wrap(int at, int length, bool clamp) =>
        clamp ? Math.Clamp(at, 0, length - 1) : (at % length + length) % length;

    /// <summary>The corners of a triangle: where they lie on the picture, in texels, and how far they fade it.</summary>
    internal readonly record struct Triangle(Vector3 U, Vector3 V, Vector3 Fade);
}
