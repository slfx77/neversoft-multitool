// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     The wibble clock against M3d_PreprocessWibblyTextures as the THPS2 prototype runs it (0x80097858): the scroll
///     and base phase from the low 32 bits of XblanksNow times the item's values, uWibble and vWibble from the table
///     built from rcossin_tbl, the tile wrap and the whole-texel store.
/// </summary>
public sealed class PsxTextureWibbleClockTests
{
    /// <summary>A quad with mixed amplitudes and phases, both scrolls and a 64 by 32 texture window.</summary>
    private static readonly PsxTextureWibbleFace Mixed = Face(300, -200, 700, [10, 40, 40, 10], [5, 5, 35, 35],
        [0x53, 0x61, 0x7F, 0x00], [0x24, 0x00, 0x9A, 0x31], 64, 32);

    /// <summary>A quad at the right edge of the page that scrolls one texel per vertical blank over an 8-texel window.</summary>
    private static readonly PsxTextureWibbleFace Straddling = Face(4096, 0, 0, [250, 255, 255, 250], [0, 0, 8, 8],
        [0, 0, 0, 0], [0, 0, 0, 0], 8, 8);

    /// <summary>Pinned texels of the routine at XblanksNow 0, 1, 60 and 1000.</summary>
    /// <param name="xblanks">The latched counter.</param>
    /// <param name="u">The four U texels.</param>
    /// <param name="v">The four V texels.</param>
    [Theory]
    [InlineData(0u, new[] { 14, 42, 37, 10 }, new[] { 7, 5, 28, 36 })]
    [InlineData(1u, new[] { 14, 42, 37, 10 }, new[] { 6, 4, 28, 36 })]
    [InlineData(60u, new[] { 9, 38, 41, 14 }, new[] { 0, 2, 41, 29 })]
    [InlineData(1000u, new[] { 79, 107, 108, 83 }, new[] { 211, 212, 250, 239 })]
    public void TexelsAreTheRoutinesAtEachXblank(uint xblanks, int[] u, int[] v)
    {
        var (actualU, actualV) = Evaluate(Mixed, xblanks, true);

        Assert.Equal(u, actualU);
        Assert.Equal(v, actualV);
        AssertSame(Routine(Mixed, xblanks, true), (actualU, actualV));
    }

    /// <summary>A face that crosses the page edge is moved back by its window until its corners agree, capped or not.</summary>
    /// <param name="xblanks">The latched counter.</param>
    /// <param name="u">The four U texels.</param>
    [Theory]
    [InlineData(0u, new[] { 250, 255, 255, 250 })]
    [InlineData(1u, new[] { 3, 8, 8, 3 })]
    [InlineData(60u, new[] { 54, 59, 59, 54 })]
    [InlineData(1000u, new[] { 226, 231, 231, 226 })]
    public void AFaceAcrossThePageEdgeWrapsByItsWindow(uint xblanks, int[] u)
    {
        Assert.Equal(u, Evaluate(Straddling, xblanks, true).U);
        Assert.Equal(u, Evaluate(Straddling, xblanks, false).U);
        AssertSame(Routine(Straddling, xblanks, false), Evaluate(Straddling, xblanks, false));
    }

    /// <summary>
    ///     With a 256-texel window the tile is 0: the capped routine gives up after 16 additions, and without the cap
    ///     the game would never leave the loop, which the clock reports.
    /// </summary>
    [Fact]
    public void AFaceThatNeverSettlesIsReportedOnlyWithoutTheCap()
    {
        var wide = Straddling with { TileWidth = 0 };
        Span<int> u = stackalloc int[4];
        Span<int> v = stackalloc int[4];

        Assert.True(PsxTextureWibbleClock.Evaluate(wide, 1, true, u, v));
        Assert.Equal(new[] { 251, 0, 0, 251 }, u.ToArray());
        Assert.False(PsxTextureWibbleClock.Evaluate(wide, 1, false, u, v));
    }

    /// <summary>
    ///     A face may hang an uncapped build only on an axis whose tile is 0 and whose corners scroll or carry a sine;
    ///     an axis that does neither stays on its base texels.
    /// </summary>
    [Fact]
    public void OnlyAMovingAxisWithoutATileMayNeverSettle()
    {
        var still = Face(0, 0, 700, [250, 255, 255, 250], [0, 0, 8, 8], [0x0F, 0x03, 0, 0], [0, 0, 0, 0], 0, 0);

        Assert.False(PsxTextureWibbleClock.MayNeverSettle(still));
        Assert.True(PsxTextureWibbleClock.MayNeverSettle(still with { UVelocity = 1 }));
        Assert.True(PsxTextureWibbleClock.MayNeverSettle(still with { VWaves = 0x00001000 }));
        Assert.False(PsxTextureWibbleClock.MayNeverSettle(still with { UVelocity = 1, TileWidth = 8 }));
        Assert.False(PsxTextureWibbleClock.MayNeverSettle(Straddling));
        Assert.True(PsxTextureWibbleClock.MayNeverSettle(Straddling with { TileWidth = 0 }));
    }

    /// <summary>The scroll takes the low 32 bits of the product as a signed value, as <c>mult</c>/<c>mflo</c> do.</summary>
    [Fact]
    public void ScrollUsesTheLowThirtyTwoBitsOfTheProduct()
    {
        var fast = Face(-32768, 32767, 0x7FFFFFFF, [0, 0, 0, 0], [0, 0, 0, 0], [0, 0, 0, 0], [0x10, 0x10, 0x10, 0x10],
            0, 0);
        foreach (var xblanks in new uint[] { 0, 1, 60, 1000, 0x00FFFFFF, 0xFFFFFFFF })
        {
            AssertSame(Routine(fast, xblanks, true), Evaluate(fast, xblanks, true));
        }
    }

    private static PsxTextureWibbleFace Face(short uVelocity, short vVelocity, int frequency, byte[] uBases, byte[] vBases,
        byte[] uWaves, byte[] vWaves, int tileWidth, int tileHeight) =>
        new(uVelocity, vVelocity, frequency, PsxTextureWibbleFace.Pack(uBases), PsxTextureWibbleFace.Pack(vBases),
            PsxTextureWibbleFace.Pack(uWaves), PsxTextureWibbleFace.Pack(vWaves), tileWidth, tileHeight);

    private static void AssertSame((int[] U, int[] V) expected, (int[] U, int[] V) actual)
    {
        Assert.Equal(expected.U, actual.U);
        Assert.Equal(expected.V, actual.V);
    }

    private static (int[] U, int[] V) Evaluate(PsxTextureWibbleFace face, uint xblanks, bool capped)
    {
        var u = new int[4];
        var v = new int[4];
        Assert.True(PsxTextureWibbleClock.Evaluate(face, xblanks, capped, u, v));
        return (u, v);
    }

    /// <summary>
    ///     The routine for one face, written from the decomp: the table <c>T[A * 64 + k] = (S[k] * A) &gt;&gt; 4</c>
    ///     from the 64 rcossin samples, the corners in 1/256 texel, both wrap loops, then <c>(x &amp; 0xFF00) &gt;&gt; 8</c>.
    /// </summary>
    private static (int[] U, int[] V) Routine(PsxTextureWibbleFace face, uint xblanks, bool capped)
    {
        int[] quarter = [0, 401, 799, 1189, 1567, 1931, 2276, 2598, 2896, 3166, 3406, 3612, 3784, 3920, 4017, 4076];
        var sine = new int[64];
        for (var k = 0; k < 64; k++)
        {
            var q = k % 32;
            var magnitude = q == 16 ? 4096 : quarter[q < 16 ? q : 32 - q];
            sine[k] = k < 32 ? magnitude : -magnitude;
        }

        var table = new int[16 * 64];
        for (var amplitude = 0; amplitude < 16; amplitude++)
        {
            for (var k = 0; k < 64; k++)
            {
                table[amplitude * 64 + k] = (sine[k] * amplitude) >> 4;
            }
        }

        var uScroll = unchecked((int)(xblanks * (uint)face.UVelocity)) >> 4;
        var vScroll = unchecked((int)(xblanks * (uint)face.VVelocity)) >> 4;
        var basePhase = unchecked((int)(xblanks * (uint)face.Frequency)) >> 10;
        int Wibble(uint waves, int corner)
        {
            var b = PsxTextureWibbleFace.Corner(waves, corner);
            return b >> 4 == 0 ? 0 : table[(b >> 4) * 64 + ((basePhase + (b & 15) * 4) & 63)];
        }

        var u = new int[4];
        var v = new int[4];
        for (var corner = 0; corner < 4; corner++)
        {
            u[corner] = (PsxTextureWibbleFace.Corner(face.UBases, corner) << 8) + uScroll + Wibble(face.UWaves, corner);
            v[corner] = (PsxTextureWibbleFace.Corner(face.VBases, corner) << 8) + vScroll + Wibble(face.VWaves, corner);
        }

        Wrap(u, face.TileWidth << 8);
        Wrap(v, face.TileHeight << 8);
        return (u.Select(static x => (x & 0xFF00) >> 8).ToArray(), v.Select(static x => (x & 0xFF00) >> 8).ToArray());

        void Wrap(int[] corners, int tile)
        {
            var count = 0;
            while ((((corners[0] & corners[1] & corners[2] & corners[3]) ^ (corners[0] | corners[1] | corners[2] | corners[3]))
                    & 0x10000) != 0 && (!capped || count < 16))
            {
                for (var corner = 0; corner < 4; corner++)
                {
                    corners[corner] += tile;
                }

                count++;
            }
        }
    }
}
