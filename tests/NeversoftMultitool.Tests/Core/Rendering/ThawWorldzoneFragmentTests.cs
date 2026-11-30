using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class ThawWorldzoneFragmentTests
{
    private const ulong DepthAlways = 0x3_0000;
    private const ulong DecalRgba = 3UL << 34;
    private const uint Source = 0x9A56_3412;
    private const uint Background = 0x1144_5566;

    [Theory]
    [InlineData(0, 0, Background, 50u)]
    [InlineData(1, 3, Source, 50u)]
    [InlineData(2, 4, Background, 70u)]
    [InlineData(3, 1, 0x1156_3412u, 50u)]
    public void FailedSourceAlphaIndependentlyControlsWrites(int afail, int expectedFlags, uint expectedColour,
        uint expectedZ)
    {
        var shader = Make(test: DepthAlways | 1 | ((ulong)afail << 12));
        uint colour = Background, z = 50;
        var result = shader.Shade(0, 0, Source, 70, ref colour, ref z);
        Assert.Equal((WorldzoneWrites)expectedFlags, result);
        Assert.Equal(expectedColour, colour);
        Assert.Equal(expectedZ, z);
    }

    [Fact]
    public void MaskWriterFeedsNextDateAndDestinationAlphaBlend()
    {
        var alphaOnly = Make(frame: 0x00FF_FFFFUL << 32, depthWrite: false);
        var draw = Make(alpha: 0x54, blend: true, test: DepthAlways | (3UL << 14));
        uint colour = 0x0020_2020, z = 0;
        Assert.Equal(WorldzoneWrites.None, draw.Shade(0, 0, Source, 70, ref colour, ref z));
        Assert.Equal(WorldzoneWrites.Alpha, alphaOnly.Shade(0, 0, 0xC000_0000, 70, ref colour, ref z));
        Assert.Equal(0xC020_2020u, colour);
        Assert.Equal(0u, z);
        // (64 - 32) * 192/128 + 32 = 80. The visible pass stores its own raw alpha.
        Assert.Equal(WorldzoneWrites.Rgb | WorldzoneWrites.Alpha | WorldzoneWrites.Depth,
            draw.Shade(0, 0, 0x1040_4040, 70, ref colour, ref z));
        Assert.Equal(0x1050_5050u, colour);
        Assert.Equal(70u, z);
    }

    [Fact]
    public void ExactUnsignedDepthAndFramebufferOnlyFailCannotSelectAHiddenFragment()
    {
        // Source alpha always fails, with FB_ONLY. The later Z test must still suppress colour.
        var greater = Make(test: 0x7_1001);
        uint colour = Background, z = 0xFFFF_FF00;
        Assert.Equal(WorldzoneWrites.None, greater.Shade(0, 0, Source, z, ref colour, ref z));
        Assert.Equal(WorldzoneWrites.Rgb | WorldzoneWrites.Alpha,
            greater.Shade(0, 0, Source, 0xFFFF_FF01, ref colour, ref z));
        Assert.Equal(0xFFFF_FF00u, z);
    }

    [Fact]
    public void Frame24PassesDateAndReadsDestinationAlphaAsUnity()
    {
        var draw = Make(frame: 1UL << 24, alpha: 0x54, blend: true, test: DepthAlways | (3UL << 14));
        uint colour = 0x1255_5555, z = 0;
        Assert.Equal(WorldzoneWrites.Rgb | WorldzoneWrites.Depth,
            draw.Shade(0, 0, Source, 4, ref colour, ref z));
        Assert.Equal(0x1256_3412u, colour);
    }

    [Fact]
    public void Frame16ConvertsMaskInRgba32SpaceAndOnlyStoresSourceAlphaMsb()
    {
        // Preserve the top five bits of R and the alpha bit, leave B/G writable.
        var draw = Make(frame: (0x8000_00F8UL << 32) | (2UL << 24));
        uint colour = 0x8000_00A8, z = 0;
        Assert.Equal(WorldzoneWrites.Rgb | WorldzoneWrites.Depth,
            draw.Shade(0, 0, 0x127F_FF07, 9, ref colour, ref z));
        Assert.Equal(0x8078_F8A8u, colour);
    }

    [Fact]
    public void TextureAppliesClampRegionRepeatAndRawAlphaModulation()
    {
        var texture = new GsTexture(2, 1, [13, 4, 90, 0, 88, 60, 200, 192]);
        // Region repeat (integer U & 0) | 1 selects the second texel, even at negative U.
        var draw = Make(tex0: 1UL << 34, clamp: 3 | (1UL << 14), texture: texture);
        uint colour = 0, z = 0;
        draw.Shade(-6, 0, 0x4040_8040, 0, ref colour, ref z);
        Assert.Equal(0x6064_3C2Cu, colour);
    }

    [Theory]
    [InlineData(0x0000_0F80_0000_0100UL, 0x8080_8080u)] // Retail point MMAG, linear MMIN.
    [InlineData(32UL, 0x4040_4040u)] // Linear MMAG, point MMIN.
    public void DeclaredMaxLevelZeroUsesMagnificationFilterAtEveryFootprint(ulong tex1, uint expected)
    {
        var texture = new GsTexture(2, 1, [0, 0, 0, 0, 128, 128, 128, 128])
        {
            Mipmaps = [new GsTexture(1, 1, [42, 42, 42, 42])]
        };
        var draw = Make(tex0: DecalRgba, tex1: tex1, clamp: 5, texture: texture);
        uint colour = 0, z = 0;
        draw.Shade(0.52f, 0, 0, 0, ref colour, ref z);
        Assert.Equal(expected, colour);
        draw.Shade(0.52f, 0, 0, 0, ref colour, ref z, minifying: true, textureQ: 1f / 1024);
        Assert.Equal(expected, colour);

        // The dump's GS coordinates already have four fractional texel bits.
        var replay = GsTextureSampler.Sample(texture,
            new GsDrawingContext { Tex0 = DecalRgba, Tex1 = tex1, Clamp = 5 }, 0.5f, 0);
        var expectedChannel = (float)(expected & 0xFF);
        Assert.Equal((expectedChannel, expectedChannel, expectedChannel, expectedChannel), replay);
    }

    [Fact]
    public void MissingDeclaredMipUsesBaseImageWithSelectedFilterAndFourBitSubtexel()
    {
        var texture = new GsTexture(2, 1, [0, 0, 0, 0, 128, 128, 128, 128]);
        const ulong tex1 = (1UL << 2) | (1UL << 5) | (2UL << 6); // MXL=1, linear MMAG, point MMIN.
        var draw = Make(tex0: DecalRgba, tex1: tex1, clamp: 5, texture: texture);
        uint colour = 0, z = 0;
        draw.Shade(0.52f, 0, 0, 0, ref colour, ref z);
        Assert.Equal(0x4040_4040u, colour);
        draw.Shade(0.52f, 0, 0, 0, ref colour, ref z, minifying: true, textureQ: 0.25f);
        Assert.Equal(0x8080_8080u, colour);
    }

    [Theory]
    [InlineData(3, 24, 144)] // LOD 1.5 interpolates the original 96 and 192.
    [InlineData(2, 22, 96)]  // Nearest mip rounds 1.375 down.
    [InlineData(4, 26, 192)] // Nearest mip rounds 1.625 up.
    [InlineData(0, 31, 12)]  // MMIN point always samples level zero.
    public void FixedKSelectsOriginalMipImages(int filter, int k, int expected)
    {
        var texture = new GsTexture(4, 1, Enumerable.Repeat((byte)12, 16).ToArray())
        {
            Mipmaps = [new GsTexture(2, 1, Enumerable.Repeat((byte)96, 8).ToArray()),
                new GsTexture(1, 1, [192, 192, 192, 192])]
        };
        ulong tex1 = 1 | (2UL << 2) | ((ulong)filter << 6) | ((ulong)k << 32);
        var draw = Make(tex0: DecalRgba, tex1: tex1, clamp: 5, texture: texture);
        uint colour = 0, z = 0;
        draw.Shade(0.5f, 0, 0, 0, ref colour, ref z, textureQ: 0.01f);
        Assert.Equal(expected, (int)(byte)colour);
    }

    [Fact]
    public void DynamicQWithNegativeBiasSelectsOriginalMipAndScalesClampBounds()
    {
        var texture = new GsTexture(4, 1, new byte[16])
        {
            Mipmaps = [new GsTexture(2, 1, [26, 26, 26, 26, 88, 88, 88, 88])]
        };
        const ulong tex1 = (1UL << 2) | (2UL << 6) | (0xFF0UL << 32); // K = -1
        const ulong clamp = 2 | (1UL << 4) | (1UL << 14); // Both endpoints shift from 1 to 0 at level 1.
        var draw = Make(tex0: DecalRgba, tex1: tex1, clamp: clamp, texture: texture);
        uint colour = 0, z = 0;
        draw.Shade(0.9f, 0, 0, 0, ref colour, ref z, textureQ: 0.25f);
        Assert.Equal(0x1A1A_1A1Au, colour);
    }

    private static ThawWorldzoneFragment Make(ulong tex0 = 0, ulong tex1 = 0, ulong clamp = 0, ulong alpha = 0,
        ulong test = DepthAlways, ulong frame = 0, bool blend = false, bool depthWrite = true, GsTexture? texture = null)
    {
        return new ThawWorldzoneFragment(tex0, tex1, clamp, alpha, test, frame, blend, depthWrite, texture);
    }
}
