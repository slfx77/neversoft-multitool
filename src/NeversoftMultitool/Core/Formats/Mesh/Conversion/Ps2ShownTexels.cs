// SPDX-License-Identifier: 0BSD

using System.Numerics;
using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Tells how a placed model must be exported from the part of its picture that each surface shows.</summary>
/// <remarks>
///     The picture of a car holds its paint, windows, wheels and soft shadow. The console draws all of them with the same state
///     and notes their depth, so that the car hides its own underside. An exported material that blends notes no depth.
/// </remarks>
internal sealed class Ps2ShownTexels
{
    private const byte Hole = 8;

    // The windows of a car are at 218 of 255 and a part of its paint at 224.
    private const byte Solid = 200;

    // A texel counts from an eighth inside its edges, because parts of a picture meet at whole texels.
    private const float Edge = 0.125f;

    private static readonly ConditionalWeakTable<byte[], Ps2ShownTexels> Known = [];

    private readonly int _width;
    private readonly int _height;
    private readonly byte[] _alpha;

    private Ps2ShownTexels(byte[] png)
    {
        using var input = new MemoryStream(png, writable: false);
        var picture = ImageFrameDecoder.DecodeFirstFrame(input, "PNG", validateCompleteImage: true, skipMetadata: false);
        (_width, _height) = (picture.Width, picture.Height);
        var pixels = picture.Pixels.Span;
        _alpha = new byte[_width * _height];
        for (var i = 0; i < _alpha.Length; i++)
        {
            _alpha[i] = pixels[i * 4 + 3];
        }
    }

    /// <summary>Finds the alpha mode for a surface of a placed model that the console blends.</summary>
    /// <param name="surface">The surface.</param>
    /// <param name="png">Its picture.</param>
    /// <returns><c>OPAQUE</c> when it shows only solid texels, <c>MASK</c> when most others are holes, or <c>BLEND</c>.</returns>
    internal static string Classify(Ps2GeomLeaf surface, byte[] png)
    {
        var picture = Known.GetValue(png, static data => new Ps2ShownTexels(data));
        var size = new Vector2(picture._width, picture._height);
        bool clampU = (surface.DmaClamp1 & 3) != 0, clampV = (surface.DmaClamp1 >> 2 & 3) != 0;
        var corners = Array.ConvertAll(surface.Vertices, corner => new Vector2(corner.U, 1f - corner.V) * size);
        var shown = new Count();
        for (var i = 2; i < corners.Length; i++)
        {
            if (surface.Vertices[i].IsStripRestart)
            {
                continue;
            }

            if (Array.Exists(surface.Vertices[(i - 2)..(i + 1)], static corner => !corner.HasUV || corner.A < 128))
            {
                return "BLEND";
            }

            picture.Add(ref shown, corners[i - 2], corners[i - 1], corners[i], clampU, clampV);
        }

        return shown switch
        {
            { Holes: 0, Faint: 0, Solids: > 0 } => "OPAQUE",
            { Solids: > 0 } when shown.Faint * 5 <= shown.Holes + shown.Solids + shown.Faint => "MASK",
            _ => "BLEND"
        };
    }

    private void Add(ref Count shown, Vector2 a, Vector2 b, Vector2 c, bool clampU, bool clampV)
    {
        Vector2 low = Vector2.Min(a, Vector2.Min(b, c)), high = Vector2.Max(a, Vector2.Max(b, c));
        if (!(Vector2.Distance(low, high) < 1e6f))
        {
            return;
        }

        var (left, right) = Range(low.X, high.X);
        var (top, bottom) = Range(low.Y, high.Y);
        if ((long)(right - left + 1) * (bottom - top + 1) > 4L * _width * _height)
        {
            // The picture repeats several times.
            foreach (var alpha in _alpha)
            {
                shown.Add(alpha);
            }

            return;
        }

        for (var y = top; y <= bottom; y++)
        {
            var row = Wrap(y, _height, clampV) * _width;
            for (var x = left; x <= right; x++)
            {
                if (Touches(new Vector2(x + 0.5f, y + 0.5f), a, b, c))
                {
                    shown.Add(_alpha[row + Wrap(x, _width, clampU)]);
                }
            }
        }
    }

    private static (int First, int Last) Range(float low, float high)
    {
        var first = (int)MathF.Floor(low + Edge);
        return (first, Math.Max(first, (int)MathF.Ceiling(high - Edge) - 1));
    }

    /// <summary>Whether no edge of the triangle has the whole texel on its outer side. The texels around the triangle are left out already.</summary>
    private static bool Touches(Vector2 texel, Vector2 a, Vector2 b, Vector2 c)
    {
        return !Separates(a, b, c, texel) && !Separates(b, c, a, texel) && !Separates(c, a, b, texel);
    }

    private static bool Separates(Vector2 from, Vector2 to, Vector2 third, Vector2 texel)
    {
        var across = new Vector2(to.Y - from.Y, from.X - to.X);
        float inner = Vector2.Dot(third - from, across), at = Vector2.Dot(texel - from, across);
        var reach = (0.5f - Edge) * (MathF.Abs(across.X) + MathF.Abs(across.Y));
        return inner >= 0f ? at + reach < 0f || (inner == 0f && at - reach > 0f) : at - reach > 0f;
    }

    private static int Wrap(int at, int length, bool clamp) =>
        clamp ? Math.Clamp(at, 0, length - 1) : (at % length + length) % length;

    private struct Count
    {
        internal long Holes;
        internal long Faint;
        internal long Solids;

        internal void Add(byte alpha)
        {
            if (alpha <= Hole)
            {
                Holes++;
            }
            else if (alpha < Solid)
            {
                Faint++;
            }
            else
            {
                Solids++;
            }
        }
    }
}
