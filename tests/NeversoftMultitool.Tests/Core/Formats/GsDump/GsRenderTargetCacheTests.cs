using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Texture.Ps2;

namespace NeversoftMultitool.Tests.Core.Formats.GsDump;

public sealed class GsRenderTargetCacheTests
{
    [Theory]
    [InlineData(Ps2TexPixelDecoder.PSMCT16)]
    [InlineData(Ps2GsVram.PSMCT16S)]
    public void TryComposeSample_Psmct16Family_Uses64PixelPageRows(uint psm)
    {
        const uint sampleTbp = 0;
        const uint fbw = 2;
        const uint surfaceFbp = 64; // Page 2: row 1 at FBW=2.
        const int surfaceX = 3;
        const int surfaceY = 4;

        // Use the GS VRAM addressor as the placement oracle. In a two-page-wide
        // PSMCT16/16S buffer, FBP=64 maps local (3,4) to sample (3,68): each
        // 8 KiB page is 64x64, not the 64x32 geometry used by PSMCT32/24.
        var vram = new Ps2GsVram();
        vram.WritePixel(surfaceFbp, fbw, psm, surfaceX, surfaceY,
            0xE8, 0x78, 0x28, 0xFF);
        var expected = vram.ReadPixelRgba(sampleTbp, fbw, psm, 3, 68);
        Assert.NotEqual((0, 0, 0, 0), expected);

        var cache = new GsFramebufferStore();
        cache.WritePixel(surfaceFbp, fbw, psm, surfaceX, surfaceY,
            expected.R, expected.G, expected.B, expected.A);

        var composed = Assert.IsType<byte[]>(cache.TryComposeSample(
            sampleTbp, fbw, 128, 128, psm));

        Assert.Equal(expected, ReadPixel(composed, 128, 3, 68));
        Assert.Equal((0, 0, 0, 0), ReadPixel(composed, 128, 3, 36));
    }

    [Theory]
    [InlineData(Ps2TexPixelDecoder.PSMCT16, Ps2GsVram.PSMCT16S)]
    [InlineData(Ps2GsVram.PSMCT16S, Ps2TexPixelDecoder.PSMCT16)]
    public void TryComposeSample_Psmct16Family_DoesNotCrossDistinctBlockLayouts(
        uint texturePsm, uint surfacePsm)
    {
        var cache = new GsFramebufferStore();
        cache.WritePixel(0, 1, surfacePsm, 2, 3, 0xF8, 0x40, 0x20, 0xFF);

        Assert.Null(cache.TryComposeSample(0, 1, 64, 64, texturePsm));
    }

    [Theory]
    [InlineData(Ps2TexPixelDecoder.PSMCT16)]
    [InlineData(Ps2GsVram.PSMCT16S)]
    public void TryComposeSample_Psmct16Family_PrefersMatchingFbwSurface(uint psm)
    {
        var cache = new GsFramebufferStore();
        cache.WritePixel(0, 1, psm, 5, 6, 0x20, 0xE0, 0x40, 0xFF);
        cache.WritePixel(0, 2, psm, 5, 6, 0xE0, 0x20, 0x40, 0xFF);

        var composed = Assert.IsType<byte[]>(cache.TryComposeSample(
            0, 2, 128, 64, psm));

        Assert.Equal((0xE0, 0x20, 0x40, 0xFF), ReadPixel(composed, 128, 5, 6));
    }

    [Theory]
    [InlineData(Ps2TexPixelDecoder.PSMCT16)]
    [InlineData(Ps2GsVram.PSMCT16S)]
    public void TryComposeSample_Psmct16Family_ComposesPartialPageWithZeroTbw(uint psm)
    {
        var cache = new GsFramebufferStore();
        cache.WritePixel(0, 1, psm, 7, 8, 0xD0, 0x60, 0x28, 0xFF);

        var composed = Assert.IsType<byte[]>(cache.TryComposeSample(
            0, 0, 32, 32, psm));

        Assert.Equal((0xD0, 0x60, 0x28, 0xFF), ReadPixel(composed, 32, 7, 8));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    public void TryComposeSample_Psmct32_ComposesPartialPage(uint tbw)
    {
        var cache = new GsFramebufferStore();
        cache.WritePixel(0, 1, Ps2TexPixelDecoder.PSMCT32,
            7, 8, 0x28, 0x60, 0xD0, 0xFF);

        var composed = Assert.IsType<byte[]>(cache.TryComposeSample(
            0, tbw, 16, 16, Ps2TexPixelDecoder.PSMCT32));

        var expected = new byte[16 * 16 * 4];
        expected[(8 * 16 + 7) * 4] = 0x28;
        expected[(8 * 16 + 7) * 4 + 1] = 0x60;
        expected[(8 * 16 + 7) * 4 + 2] = 0xD0;
        expected[(8 * 16 + 7) * 4 + 3] = 0xFF;
        Assert.Equal(expected, composed);
    }

    [Fact]
    public void TryComposeSample_MatchingStrideSuppressesFallbackOnlyAfterAVisibleWrite()
    {
        const uint psm = Ps2TexPixelDecoder.PSMCT32;
        var cache = new GsFramebufferStore();
        cache.WritePixel(0, 2, psm, 70, 0, 32, 64, 96, 128);
        cache.WritePixel(0, 1, psm, 7, 0, 32, 64, 96, 128);

        var fallback = Assert.IsType<byte[]>(cache.TryComposeSample(0, 2, 16, 1, psm));
        Assert.Equal((32, 64, 96, 128), ReadPixel(fallback, 16, 7, 0));

        cache.WritePixel(0, 2, psm, 0, 0, 0, 0, 0, 0);

        var matched = Assert.IsType<byte[]>(cache.TryComposeSample(0, 2, 16, 1, psm));
        Assert.Equal(new byte[16 * 4], matched);
    }

    [Fact]
    public void TryComposeSample_OverlaysWrittenRunsInRegistrationOrder()
    {
        const uint color32 = Ps2TexPixelDecoder.PSMCT32;
        const uint color24 = Ps2TexPixelDecoder.PSMCT24;
        var cache = new GsFramebufferStore();
        cache.WritePixel(0, 1, color32, 0, 0, 32, 0, 0, 128);
        cache.WritePixel(0, 1, color32, 1, 0, 48, 0, 0, 128);
        cache.WritePixel(0, 1, color24, 0, 0, 0, 0, 64, 128);
        cache.WritePixel(0, 1, color24, 2, 0, 0, 0, 96, 128);
        cache.WritePixel(0, 1, color32, 0, 0, 0, 64, 0, 128);

        var sample = Assert.IsType<byte[]>(cache.TryComposeSample(0, 1, 4, 1, color32));
        Assert.Equal((0, 0, 64, 128), ReadPixel(sample, 4, 0, 0));
        Assert.Equal((48, 0, 0, 128), ReadPixel(sample, 4, 1, 0));
        Assert.Equal((0, 0, 96, 128), ReadPixel(sample, 4, 2, 0));
        Assert.Equal((0, 0, 0, 0), ReadPixel(sample, 4, 3, 0));
        Assert.True(cache.TryReadScreenSpacePixel(0, 1, color32, 0, 0, out var original));
        Assert.Equal((0, 64, 0, 128), original);
    }

    [Fact]
    public void TryComposeSample_ClipsEachRowOfAnOffsetSurfaceWithTheSameWidth()
    {
        const uint psm = Ps2TexPixelDecoder.PSMCT32;
        var cache = new GsFramebufferStore();
        cache.WritePixel(32, 2, psm, 0, 0, 32, 0, 0, 128);
        cache.WritePixel(32, 2, psm, 64, 0, 64, 0, 0, 128);
        cache.WritePixel(32, 2, psm, 0, 1, 96, 0, 0, 128);

        var sample = Assert.IsType<byte[]>(cache.TryComposeSample(0, 2, 128, 2, psm));

        Assert.Equal((32, 0, 0, 128), ReadPixel(sample, 128, 64, 0));
        Assert.Equal((96, 0, 0, 128), ReadPixel(sample, 128, 64, 1));
        Assert.Equal((0, 0, 0, 0), ReadPixel(sample, 128, 0, 1));
    }

    [Theory]
    [InlineData(Ps2TexPixelDecoder.PSMCT16)]
    [InlineData(Ps2GsVram.PSMCT16S)]
    public void TryGetDisplaySurface_SeparatesStoredBitFromTextureAlpha(uint psm)
    {
        var cache = new GsFramebufferStore();
        cache.WritePixel(0, 1, psm, 1, 0, 132, 0, 0, 64, storedAlphaBit: false);
        cache.WritePixel(0, 1, psm, 2, 0, 132, 0, 0, 64, storedAlphaBit: true);

        Assert.True(cache.TryGetDisplaySurface(0, 1, psm, out var display, out var width, out var height));
        Assert.Equal(64, width);
        Assert.Equal(1, height);
        Assert.Equal((132, 0, 0, 0), ReadPixel(display, width, 1, 0));
        Assert.Equal((132, 0, 0, 128), ReadPixel(display, width, 2, 0));
        Assert.Equal((0, 0, 0, 0), ReadPixel(display, width, 0, 0));

        Assert.True(cache.TryGetSurface(0, 1, psm, out var texture, out _, out _));
        Assert.Equal((132, 0, 0, 64), ReadPixel(texture, width, 1, 0));
        Assert.Equal((132, 0, 0, 64), ReadPixel(texture, width, 2, 0));
        var sample = Assert.IsType<byte[]>(cache.TryComposeSample(0, 1, 64, 1, psm));
        Assert.Equal((132, 0, 0, 64), ReadPixel(sample, width, 2, 0));
    }

    [Theory]
    [InlineData(Ps2TexPixelDecoder.PSMCT16)]
    [InlineData(Ps2GsVram.PSMCT16S)]
    public void TryGetDisplaySurface_RetainsFbwIdentityAcrossGrowthAndOverwrite(uint psm)
    {
        var cache = new GsFramebufferStore();
        cache.WritePixel(0, 1, psm, 1, 0, 132, 0, 0, 64, storedAlphaBit: true);
        cache.WritePixel(0, 2, psm, 1, 0, 0, 132, 0, 64, storedAlphaBit: true);
        cache.WritePixel(0, 1, psm, 1, 40, 0, 0, 132, 64, storedAlphaBit: true);
        cache.WritePixel(0, 1, psm, 1, 0, 132, 0, 0, 64, storedAlphaBit: false);

        Assert.True(cache.TryGetDisplaySurface(0, 1, psm, out var first, out var firstWidth, out var firstHeight));
        Assert.Equal(41, firstHeight);
        Assert.Equal((132, 0, 0, 0), ReadPixel(first, firstWidth, 1, 0));
        Assert.Equal((0, 0, 132, 128), ReadPixel(first, firstWidth, 1, 40));
        Assert.Equal((0, 0, 0, 0), ReadPixel(first, firstWidth, 1, 39));
        Assert.True(cache.TryGetDisplaySurface(0, 2, psm, out var second, out var secondWidth, out var secondHeight));
        Assert.Equal(128, secondWidth);
        Assert.Equal(1, secondHeight);
        Assert.Equal((0, 132, 0, 128), ReadPixel(second, secondWidth, 1, 0));

        // Snapshot ownership: later writes change the surface, not either returned image.
        cache.WritePixel(0, 1, psm, 1, 0, 0, 0, 132, 64, storedAlphaBit: true);
        Assert.Equal((132, 0, 0, 0), ReadPixel(first, firstWidth, 1, 0));
    }

    [Theory]
    [InlineData(Ps2TexPixelDecoder.PSMCT32)]
    [InlineData(Ps2TexPixelDecoder.PSMCT24)]
    public void TryGetDisplaySurface_OtherFormatsPreserveTheirStoredRgba(uint psm)
    {
        var cache = new GsFramebufferStore();
        cache.WritePixel(0, 1, psm, 1, 0, 32, 64, 96, 71);

        Assert.True(cache.TryGetDisplaySurface(0, 1, psm, out var display, out var width, out _));
        Assert.Equal((32, 64, 96, 71), ReadPixel(display, width, 1, 0));
    }

    [Theory]
    [InlineData(Ps2TexPixelDecoder.PSMCT16)]
    [InlineData(Ps2GsVram.PSMCT16S)]
    public void TryGetDisplaySurface_RefusesUnknownWrittenAlphaWithoutLosingTextureData(uint psm)
    {
        var cache = new GsFramebufferStore();
        Assert.False(cache.TryGetDisplaySurface(0, 1, psm, out _, out _, out _));
        cache.WritePixel(0, 1, psm, 1, 0, 132, 0, 0, 64, storedAlphaBit: true);
        cache.WritePixel(0, 1, psm, 1, 0, 132, 0, 0, 64);

        Assert.Throws<InvalidOperationException>(() =>
            cache.TryGetDisplaySurface(0, 1, psm, out _, out _, out _));
        Assert.True(cache.TryGetSurface(0, 1, psm, out var texture, out var width, out _));
        Assert.Equal((132, 0, 0, 64), ReadPixel(texture, width, 1, 0));
    }

    private static (byte R, byte G, byte B, byte A) ReadPixel(byte[] rgba, int width, int x, int y)
    {
        var offset = (y * width + x) * 4;
        return (rgba[offset], rgba[offset + 1], rgba[offset + 2], rgba[offset + 3]);
    }
}
