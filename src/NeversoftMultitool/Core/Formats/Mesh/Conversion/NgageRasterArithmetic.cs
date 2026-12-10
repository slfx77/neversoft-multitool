// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The pixel arithmetic of the N-Gage THPS port's software PS1-GPU emulator, on the CPU: the twin of the N-Gage
///     level route's pixel stage (NgageLevelShader), which tests compare against.
/// </summary>
/// <remarks>
///     <para>
///         Addresses are virtual addresses in the decoded image of the 2003-10-1 final's tonyhawk.exe
///         (docs/formats/mobile-ngage-raster.md). The shade, key and quantization rules are integer and exact. The
///         interpolation (<see cref="Interpolate" />) is the port's scheme in single precision at each pixel centre: the
///         ring's left and right edges at the pixel's row, then linear across the span. The port steps 12.20 fixed-point
///         edges and spans through its reciprocal table (0x91D6E0) at 176 x 208; the accumulator biases it starts them
///         with are kept (<see cref="IntensityBias" />, <see cref="GouraudUvBias" />, <see cref="FlatUvBias" />,
///         <see cref="UntexturedBias" />).
///     </para>
///     <para>
///         The generic path's linear <see cref="GenericK" /> and the raw-texture intensity are here for the faces the
///         route does not draw yet (semi-transparent faces) and for packets the PS1 admission refuses (raw textures).
///     </para>
/// </remarks>
internal static class NgageRasterArithmetic
{
    /// <summary>The fast path's intensity accumulator starts at (I &lt;&lt; 20) | 0xFF000 (0x4970F8, 0x497688).</summary>
    internal const float IntensityBias = 0xFF000 / 1048576f;

    /// <summary>The gouraud fast path and the generic path start U and V at (c &lt;&lt; 20) | 0x7F000.</summary>
    internal const float GouraudUvBias = 0x7F000 / 1048576f;

    /// <summary>The flat fast path starts U and V at (c &lt;&lt; 20) | 0x5F000 (0x497688).</summary>
    internal const float FlatUvBias = 0x5F000 / 1048576f;

    /// <summary>Untextured gouraud colour accumulators start at c * 0x100000 + 0xF0000 (0x495378).</summary>
    internal const float UntexturedBias = 0xF0000 / 1048576f;

    /// <summary>The intensity of a raw-texture packet: the constant 0x00808080 at 0x91D7F8, set at 0x490408.</summary>
    internal const int RawIntensity = 128;

    /// <summary>
    ///     Row 3 of the gamma table at 0x4DC3CC (row 3 at 0x4DC42C): the start routine 0x44F064 sets the row selector
    ///     0x4DC3C8 to 3, and no other writer was found. The fast path's k is this row at I &gt;&gt; 3.
    /// </summary>
    internal static ReadOnlySpan<byte> GammaRow3 =>
    [
        0x00, 0x06, 0x0A, 0x0D, 0x10, 0x13, 0x15, 0x18, 0x1A, 0x1C, 0x1E, 0x20, 0x22, 0x24, 0x25, 0x27,
        0x29, 0x2A, 0x2C, 0x2E, 0x2F, 0x31, 0x32, 0x34, 0x35, 0x37, 0x38, 0x39, 0x3B, 0x3C, 0x3E, 0x3F
    ];

    /// <summary>One entry of the 64 shade tables built at start (0x49052C, base 0x91D6D0).</summary>
    /// <param name="c5">A 5-bit CLUT channel.</param>
    /// <param name="k">The table, 0 to 63.</param>
    /// <returns>min(15, ((8k + 7) * (8c5 + 7)) &gt;&gt; 12), a 4-bit channel.</returns>
    internal static int Shade(int c5, int k) => Math.Min(15, ((8 * k + 7) * (8 * c5 + 7)) >> 12);

    /// <summary>The 12-bit pixel of a CLUT colour, with its STP bit stripped.</summary>
    /// <param name="clut">The 15-bit colour: R in bits 0-4, G in 5-9, B in 10-14; bit 15 is ignored.</param>
    /// <param name="k">The shade table.</param>
    /// <returns>f(R5, k) &lt;&lt; 8 | f(G5, k) &lt;&lt; 4 | f(B5, k).</returns>
    internal static int Pixel12(ushort clut, int k) =>
        (Shade(clut & 31, k) << 8) | (Shade((clut >> 5) & 31, k) << 4) | Shade((clut >> 10) & 31, k);

    /// <summary>The intensity a textured packet carries: its red byte, or 128 for a raw-texture packet.</summary>
    /// <param name="packetRed">The packet colour's R byte; G and B are never read for a textured face.</param>
    /// <param name="raw">Whether the command's raw-texture bit (cmd 0x01) is set.</param>
    /// <returns>The 8-bit intensity I.</returns>
    internal static int Intensity(byte packetRed, bool raw) => raw ? RawIntensity : packetRed;

    /// <summary>The fast path's table for an intensity: GammaRow3[I &gt;&gt; 3] (0x472050, 0x4DC3C8 row 3).</summary>
    /// <param name="intensity">The 8-bit intensity.</param>
    /// <returns>k.</returns>
    internal static int FastK(int intensity) => GammaRow3[intensity >> 3];

    /// <summary>
    ///     The fast path's table at a pixel whose intensity was interpolated: the accumulator with its 0xFF000 bias,
    ///     quantized to I &gt;&gt; 3 (0x4970F8). A span whose ends share I &gt;&gt; 3 is held at that level, which is the
    ///     same level for every pixel between them.
    /// </summary>
    /// <param name="intensity">The interpolated intensity in 8-bit units.</param>
    /// <returns>k.</returns>
    internal static int FastKAt(float intensity) =>
        GammaRow3[Math.Clamp((int)MathF.Floor((intensity + IntensityBias) / 8f), 0, 31)];

    /// <summary>The generic path's linear table: I &gt;&gt; 2 (0x493A14 "(I &amp; 0xFC00000) &gt;&gt; 12", 0x491458).</summary>
    /// <param name="intensity">The 8-bit intensity.</param>
    /// <returns>k, 0 to 63.</returns>
    internal static int GenericK(int intensity) => intensity >> 2;

    /// <summary>An untextured flat colour channel: c8 &gt;&gt; 4, without gamma (0x494E14).</summary>
    /// <param name="c8">The packet channel.</param>
    /// <returns>The 4-bit channel.</returns>
    internal static int Untextured4(int c8) => c8 >> 4;

    /// <summary>
    ///     An untextured channel at a pixel: the 8.20 accumulator started at c * 0x100000 + 0xF0000, read as
    ///     acc &gt;&gt; 24 (0x495378). A flat face's constant channel gives <see cref="Untextured4" />.
    /// </summary>
    /// <param name="c">The interpolated channel in 8-bit units.</param>
    /// <returns>The 4-bit channel.</returns>
    internal static int UntexturedAt(float c) => Math.Clamp((int)MathF.Floor((c + UntexturedBias) / 16f), 0, 15);

    /// <summary>The one display rule the route uses for a 4-bit channel: c4 &lt;&lt; 4, as the game's BMP writer (0x490010).</summary>
    /// <param name="c4">The 4-bit channel.</param>
    /// <returns>The 8-bit display value, 0 to 240.</returns>
    internal static int Display(int c4) => c4 << 4;

    /// <summary>Recovers a 5-bit channel from a decoded 8-bit texel, as the pixel stage does (floor(c / 255 * 31 + 0.5)).</summary>
    /// <param name="channel">The decoded channel, c5 * 255 / 31 by the PS1 texture decoder.</param>
    /// <returns>The 5-bit channel.</returns>
    internal static int Five(byte channel) => (int)MathF.Floor(channel / 255f * 31f + 0.5f);

    /// <summary>The fast path's one transparent CLUT index: the first entry equal to 0x0000 (0x471CC4, 0x471D90).</summary>
    /// <param name="clut">The CLUT as the GPU emulator reads it.</param>
    /// <returns>The index, or minus one when no entry is 0x0000.</returns>
    internal static int FastKeyIndex(ReadOnlySpan<ushort> clut) => clut.IndexOf((ushort)0);

    /// <summary>Whether the fast path skips a texel: only its index matters; a later 0x0000 entry draws black.</summary>
    /// <param name="index">The texel's CLUT index.</param>
    /// <param name="keyIndex">The CLUT's <see cref="FastKeyIndex" />.</param>
    /// <returns>True when the texel is not drawn.</returns>
    internal static bool FastSkips(int index, int keyIndex) => index == keyIndex;

    /// <summary>Whether the generic path skips a texel: its CLUT colour is exactly 0x0000 (0x491574).</summary>
    /// <param name="colour">The texel's CLUT colour, STP bit included.</param>
    /// <returns>True when the texel is not drawn.</returns>
    internal static bool GenericSkips(ushort colour) => colour == 0;

    /// <summary>The texel a coordinate addresses: the accumulator with its start bias, truncated (u &gt;&gt; 20).</summary>
    /// <param name="coordinate">The interpolated coordinate in texels.</param>
    /// <param name="flat">Whether the face takes the flat fast path (bias 0x5F000) rather than gouraud (0x7F000).</param>
    /// <returns>The integer texel coordinate before the texture window or image wrap.</returns>
    internal static int TexelIndex(float coordinate, bool flat) =>
        (int)MathF.Floor(coordinate + (flat ? FlatUvBias : GouraudUvBias));

    /// <summary>A level's frame clear as the port draws it: R, G and B truncated to 4 bits by the fill (0x42E678), shown as c4 &lt;&lt; 4.</summary>
    /// <param name="rgb">The clear as 0xRRGGBB.</param>
    /// <returns>The displayed clear as 0xRRGGBB.</returns>
    internal static uint Backdrop(uint rgb) => ((rgb >> 4) & 0x0F0F0F) << 4;

    /// <summary>The signed area of a screen triangle in pixels with y down: positive when it turns clockwise.</summary>
    /// <param name="a">The first corner.</param>
    /// <param name="b">The second corner.</param>
    /// <param name="c">The third corner.</param>
    /// <returns>(b.x - a.x)(c.y - a.y) - (c.x - a.x)(b.y - a.y), NCLIP's form.</returns>
    internal static float Area(Vector2 a, Vector2 b, Vector2 c) => (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);

    /// <summary>
    ///     The engine's back-face cull (0x4080F4, 0x408504-0x408574): a triangle is drawn when NCLIP &gt; 0, a quad when
    ///     either half is, both negated under the mirror flag. Face bit 0x200 is not tested.
    /// </summary>
    /// <param name="ring">The face's screen corners in the ring order v1, v0, v2 (and v3 for a quad).</param>
    /// <param name="clockwiseFront">
    ///     Whether clockwise screen triangles of the document face front (the host's winding after mirror
    ///     compensation), which stands for the port's mirror flag.
    /// </param>
    /// <returns>True when the face is drawn.</returns>
    /// <remarks>
    ///     The document stores a face as (v0, v2, v1), so its area is -NCLIP(v0, v1, v2). The quad's second NCLIP is on
    ///     the GTE screen FIFO after v3 is transformed, (v1, v2, v3), negated once more: the area of the document's
    ///     second triangle (v1, v2, v3), negated. So the port's NCLIP &gt; 0 is the document's front face.
    /// </remarks>
    internal static bool IsDrawn(ReadOnlySpan<Vector2> ring, bool clockwiseFront)
    {
        if (ring.Length is not (3 or 4))
        {
            throw new ArgumentException("A face has three or four corners.", nameof(ring));
        }

        return Front(Area(ring[1], ring[2], ring[0]), clockwiseFront) ||
               (ring.Length == 4 && Front(Area(ring[0], ring[2], ring[3]), clockwiseFront));

        static bool Front(float area, bool clockwise) => clockwise ? area > 0f : area < 0f;
    }

    /// <summary>
    ///     Interpolates a convex screen polygon as the fast path's edge walker does (0x4970F8, 0x497688): at the pixel's
    ///     row, the values where the ring's left and right edges cross it, then linear across the span.
    /// </summary>
    /// <param name="ring">The corners in ring order: v1, v0, v2 and, for a quad, v3.</param>
    /// <param name="values">One value per corner.</param>
    /// <param name="pixel">The pixel centre.</param>
    /// <returns>The value at the pixel.</returns>
    /// <remarks>
    ///     A quad's attributes are interpolated along its own edges, so where they are not planar on screen this
    ///     differs from its two triangles. A triangle is planar, so this is its affine interpolation. The row is held
    ///     inside the ring and the span position inside the span, so a pixel the rasterizer gives the triangle but
    ///     the ring misses by rounding takes the nearest edge value.
    /// </remarks>
    internal static Vector3 Interpolate(ReadOnlySpan<Vector2> ring, ReadOnlySpan<Vector3> values, Vector2 pixel)
    {
        if (ring.Length is not (3 or 4) || values.Length != ring.Length)
        {
            throw new ArgumentException("A face has three or four corners, each with a value.", nameof(ring));
        }

        var top = ring[0].Y;
        var bottom = ring[0].Y;
        for (var corner = 1; corner < ring.Length; corner++)
        {
            top = MathF.Min(top, ring[corner].Y);
            bottom = MathF.Max(bottom, ring[corner].Y);
        }

        var y = Math.Clamp(pixel.Y, top, bottom);
        var left = float.PositiveInfinity;
        var right = float.NegativeInfinity;
        var leftValue = values[0];
        var rightValue = values[0];
        for (var corner = 0; corner < ring.Length; corner++)
        {
            var next = (corner + 1) % ring.Length;
            var a = ring[corner];
            var b = ring[next];
            if (a.Y == b.Y || y < MathF.Min(a.Y, b.Y) || y > MathF.Max(a.Y, b.Y))
            {
                continue;
            }

            var t = (y - a.Y) / (b.Y - a.Y);
            var x = a.X + (b.X - a.X) * t;
            var value = values[corner] + (values[next] - values[corner]) * t;
            if (x < left)
            {
                left = x;
                leftValue = value;
            }

            if (x > right)
            {
                right = x;
                rightValue = value;
            }
        }

        var s = right > left ? Math.Clamp((pixel.X - left) / (right - left), 0f, 1f) : 0f;
        return leftValue + (rightValue - leftValue) * s;
    }
}
