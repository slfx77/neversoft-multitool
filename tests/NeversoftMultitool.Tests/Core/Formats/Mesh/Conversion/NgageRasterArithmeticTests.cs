// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class NgageRasterArithmeticTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(31, 63, 15)]
    [InlineData(16, 32, 8)]
    [InlineData(16, 41, 11)]
    [InlineData(31, 41, 15)]
    [InlineData(10, 41, 7)]
    [InlineData(20, 20, 6)]
    [InlineData(5, 63, 5)]
    [InlineData(31, 0, 0)]
    [InlineData(1, 1, 0)]
    public void ShadeTablesFollowTheStartRoutine(int c5, int k, int expected)
    {
        Assert.Equal(expected, NgageRasterArithmetic.Shade(c5, k));
    }

    [Fact]
    public void FullIntensityTakesGammaRowThreeAndShadesEachChannel()
    {
        Assert.Equal(32, NgageRasterArithmetic.GammaRow3.Length);
        Assert.Equal(41, NgageRasterArithmetic.FastK(128));
        Assert.Equal(0, NgageRasterArithmetic.FastK(7));
        Assert.Equal(63, NgageRasterArithmetic.FastK(255));
        const ushort clut = 5 | (16 << 5) | (31 << 10);
        Assert.Equal(0x3BF, NgageRasterArithmetic.Pixel12(clut, 41));
        // The STP bit is stripped.
        Assert.Equal(0x3BF, NgageRasterArithmetic.Pixel12(clut | 0x8000, 41));
        // The generic path's table is linear, and a raw texture is lit at 128.
        Assert.Equal(32, NgageRasterArithmetic.GenericK(128));
        Assert.Equal(128, NgageRasterArithmetic.Intensity(200, raw: true));
        Assert.Equal(200, NgageRasterArithmetic.Intensity(200, raw: false));
    }

    [Fact]
    public void DecodedChannelsGiveBackTheirFiveBits()
    {
        for (var c5 = 0; c5 < 32; c5++)
        {
            // Both expansions NMT's decoders use: c * 255 / 31 and bit replication.
            Assert.Equal(c5, NgageRasterArithmetic.Five((byte)(c5 * 255 / 31)));
            Assert.Equal(c5, NgageRasterArithmetic.Five((byte)((c5 << 3) | (c5 >> 2))));
        }
    }

    [Fact]
    public void AccumulatorBiasesDecideLevelsTexelsAndChannels()
    {
        // The 0xFF000 intensity bias: 7 stays at level 0, just past 7 reaches level 1.
        Assert.Equal(0, NgageRasterArithmetic.FastKAt(7f));
        Assert.Equal(6, NgageRasterArithmetic.FastKAt(7.004f));
        for (var intensity = 0; intensity < 256; intensity++)
        {
            Assert.Equal(NgageRasterArithmetic.FastK(intensity), NgageRasterArithmetic.FastKAt(intensity));
        }

        // 0x5F000 on the flat fast path, 0x7F000 otherwise.
        Assert.Equal(3, NgageRasterArithmetic.TexelIndex(3.62f, flat: true));
        Assert.Equal(4, NgageRasterArithmetic.TexelIndex(3.62f, flat: false));
        // The untextured accumulator's 0xF0000.
        Assert.Equal(0, NgageRasterArithmetic.UntexturedAt(15.06f));
        Assert.Equal(1, NgageRasterArithmetic.UntexturedAt(15.07f));
        for (var c8 = 0; c8 < 256; c8++)
        {
            Assert.Equal(NgageRasterArithmetic.Untextured4(c8), NgageRasterArithmetic.UntexturedAt(c8));
        }
    }

    [Fact]
    public void FourBitChannelsAndTheClearShowAsC4ShiftedFour()
    {
        Assert.Equal(15, NgageRasterArithmetic.Untextured4(255));
        Assert.Equal(240, NgageRasterArithmetic.Display(15));
        Assert.Equal(0u, NgageRasterArithmetic.Backdrop(0x0F0F0F));
        Assert.Equal(0x102030u, NgageRasterArithmetic.Backdrop(0x1F2E3D));
    }

    [Fact]
    public void FastPathKeysOnlyTheFirstZeroEntryAndTheGenericPathKeysEvery()
    {
        ReadOnlySpan<ushort> clut = [0x1234, 0x0000, 0x7FFF, 0x0000, 0x8000];
        var key = NgageRasterArithmetic.FastKeyIndex(clut);
        Assert.Equal(1, key);
        Assert.True(NgageRasterArithmetic.FastSkips(1, key));
        Assert.False(NgageRasterArithmetic.FastSkips(3, key));
        Assert.True(NgageRasterArithmetic.GenericSkips(clut[3]));
        Assert.False(NgageRasterArithmetic.GenericSkips(clut[4]));
        Assert.Equal(-1, NgageRasterArithmetic.FastKeyIndex([0x1234, 0x8000]));
    }

    [Fact]
    public void WholeFaceCullDrawsAQuadWhenEitherHalfFacesFront()
    {
        // The ring v1, v0, v2 (, v3) in pixels with y down; the document's triangle (v0, v2, v1) turns anticlockwise.
        Vector2[] triangle = [new(10, 0), new(0, 0), new(0, 10)];
        Assert.True(NgageRasterArithmetic.IsDrawn(triangle, clockwiseFront: false));
        Assert.False(NgageRasterArithmetic.IsDrawn(triangle, clockwiseFront: true));

        Vector2[] square = [new(10, 0), new(0, 0), new(0, 10), new(10, 10)];
        Assert.True(NgageRasterArithmetic.IsDrawn(square, clockwiseFront: false));
        Assert.False(NgageRasterArithmetic.IsDrawn(square, clockwiseFront: true));

        // v3 folded back across v1-v2: the first half faces one way, the second the other, so both windings draw it.
        Vector2[] folded = [new(10, 0), new(0, 0), new(0, 10), new(1, 1)];
        Assert.True(NgageRasterArithmetic.IsDrawn(folded, clockwiseFront: false));
        Assert.True(NgageRasterArithmetic.IsDrawn(folded, clockwiseFront: true));
    }

    [Fact]
    public void QuadInterpolatesAlongItsRingNotAsTwoTriangles()
    {
        Vector2[] ring = [new(10, 0), new(0, 0), new(0, 10), new(10, 10)];
        Vector3[] values = [Vector3.Zero, Vector3.Zero, Vector3.Zero, new(80)];
        var pixel = new Vector2(5, 5);
        // One polygon: at y = 5 the left edge v0-v2 carries 0 and the right edge v3-v1 carries 40.
        Assert.Equal(20f, NgageRasterArithmetic.Interpolate(ring, values, pixel).X, 4);
        // The generic split puts the pixel on the shared edge v1-v2, which carries 0 in both halves.
        Assert.Equal(0f, NgageRasterArithmetic.Interpolate(ring.AsSpan(0, 3), values.AsSpan(0, 3), pixel).X, 4);
        Assert.Equal(0f, NgageRasterArithmetic.Interpolate([ring[0], ring[2], ring[3]],
            [values[0], values[2], values[3]], pixel).X, 4);
    }

    [Fact]
    public void TriangleInterpolationIsAffineAndHeldInsideTheRing()
    {
        Vector2[] ring = [new(0, 0), new(8, 0), new(0, 8)];
        Vector3[] values = [Vector3.Zero, new(80), new(40)];
        // The plane 10x + 5y.
        Assert.Equal(42.5f, NgageRasterArithmetic.Interpolate(ring, values, new Vector2(2.5f, 3.5f)).X, 4);
        // A pixel the rasterizer gives the face but its ring misses takes the nearest edge value.
        Assert.Equal(40f, NgageRasterArithmetic.Interpolate(ring, values, new Vector2(-0.4f, 8.3f)).X, 4);
    }
}
