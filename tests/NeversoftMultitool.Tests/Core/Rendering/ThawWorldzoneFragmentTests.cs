using System.Buffers.Binary;
using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class ThawWorldzoneFragmentTests
{
    private const ulong DepthAlways = 0x3_0000;
    private const ulong DecalRgba = 3UL << 34;
    private const uint Source = 0x9A56_3412;
    private const uint Background = 0x1144_5566;

    [Fact]
    public void TextureUploadPreservesOriginalMipDimensionsAndCompleteTexels()
    {
        var texture = new GsTexture(3, 1, [1, 2, 3, 4, 0xff, 0xff, 0xff])
        {
            Mipmaps = [new GsTexture(1, 1, [5, 6, 7, 8])]
        };
        var upload = ThawWorldzoneTextureUpload.Pack(texture, TestContext.Current.CancellationToken);

        uint[] header = [2, 3, 1, 1, 36, 1, 1, 1, 40];
        for (var index = 0; index < header.Length; index++)
        {
            Assert.Equal(header[index], BinaryPrimitives.ReadUInt32LittleEndian(upload.AsSpan(index * sizeof(uint))));
        }
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, upload[36..]);
    }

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
    public void Frame24ReadsDestinationAlphaAsUnityForBlending()
    {
        var draw = Make(frame: 1UL << 24, alpha: 0x54, blend: true, test: DepthAlways);
        uint colour = 0x1255_5555, z = 0;
        Assert.Equal(WorldzoneWrites.Rgb | WorldzoneWrites.Depth,
            draw.Shade(0, 0, Source, 4, ref colour, ref z));
        Assert.Equal(0x1256_3412u, colour);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Frame24RejectsColorAndDepthWhenDateIsEnabled(int datm)
    {
        var draw = Make(frame: 1UL << 24, test: DepthAlways | (1UL << 14) | ((ulong)datm << 15));
        uint colour = Background, z = 20;
        Assert.Equal(WorldzoneWrites.None, draw.Shade(0, 0, Source, 70, ref colour, ref z));
        Assert.Equal(Background, colour);
        Assert.Equal(20u, z);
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

    [Theory]
    [InlineData(0, 0, 0x0000_0000u)] // -4
    [InlineData(1, 0, 0x0008_0808u)] // +2
    [InlineData(3, 2, 0x0008_0808u)] // +2, upper register word
    [InlineData(5, 4, 0x0008_0808u)] // DIMX repeats every four pixels.
    public void DitherUsesFoundryMatrixCoordinatesAndPreservesSourceAlpha(int x, int y, uint expected)
    {
        var draw = new ThawWorldzoneFragment(0, 0, 0, 0, DepthAlways, 0xAUL << 24, false, true, null,
            dthe: 1, dimx: 0x6071243571603524UL);
        uint colour = 0, z = 0;
        draw.Shade(0, 0, 0x7F07_0707, 9, ref colour, ref z, pixelX: x, pixelY: y);
        Assert.Equal(expected, colour);
        Assert.Equal(9u, z);
    }

    [Fact]
    public void DitherFollowsSubtractiveBlendingAndOnlyAffects16BitTargets()
    {
        const ulong subtract = (64UL << 32) | 0x62;
        var draw = new ThawWorldzoneFragment(0, 0, 0, subtract, DepthAlways, 2UL << 24, true, true, null,
            dthe: 1, dimx: 3);
        uint colour = 0x0018_1818, z = 0;
        // 24 + floor(-17 * 64/128) + 3 = 18, stored as 16 in each channel.
        draw.Shade(0, 0, 0x4011_1111, 9, ref colour, ref z);
        Assert.Equal(0x0010_1010u, colour);

        var draw32 = new ThawWorldzoneFragment(0, 0, 0, 0, DepthAlways, 0, false, true, null, dthe: 1, dimx: 3);
        draw32.Shade(0, 0, Source, 9, ref colour, ref z);
        Assert.Equal(Source, colour);
    }

    [Fact]
    public void ForcedAlphaIsAppliedOnlyAfterSourceAlphaTestAndRespectsWriteMask()
    {
        const ulong greaterThanZero = 0xD;
        var draw = new ThawWorldzoneFragment(0, 0, 0, 0, DepthAlways | greaterThanZero, 2UL << 24,
            false, true, null, fba: 1);
        uint colour = 0, z = 0;
        Assert.Equal(WorldzoneWrites.None, draw.Shade(0, 0, 0x0010_1010, 9, ref colour, ref z));
        Assert.Equal(0u, colour);
        Assert.Equal(0u, z);
        draw.Shade(0, 0, 0x0110_1010, 9, ref colour, ref z);
        Assert.Equal(0x8010_1010u, colour);

        var masked = new ThawWorldzoneFragment(0, 0, 0, 0, DepthAlways, 0x8000_0000UL << 32,
            false, true, null, fba: 1);
        colour = 0;
        Assert.Equal(WorldzoneWrites.Rgb | WorldzoneWrites.Alpha | WorldzoneWrites.Depth,
            masked.Shade(0, 0, 0x0510_1010, 9, ref colour, ref z));
        Assert.Equal(0x0510_1010u, colour);
    }

    [Fact]
    public void NativeDrawRecordMatchesFramebufferAndShadingShaderOffsets()
    {
        Assert.Equal(24, Marshal.SizeOf<ThawWorldzoneFramebufferState>());
        Assert.Equal(56, Marshal.SizeOf<ThawWorldzoneGpuDraw>());
        var state = ThawWorldzoneFramebufferState.FromRegisters(0x44, 0x5800D, 0xAUL << 24, true, true,
            fba: 1, dthe: 1, dimx: 0x6071243571603524UL);
        var draw = new ThawWorldzoneGpuDraw(state, 71, 83, 0, 0, 89, 0, 0, 93);
        var words = MemoryMarshal.Cast<ThawWorldzoneGpuDraw, uint>(MemoryMarshal.CreateReadOnlySpan(ref draw, 1));
        Assert.Equal(0xF0Au, words[2]);
        Assert.Equal(0x7160_3524u, words[4]);
        Assert.Equal(0x6071_2435u, words[5]);
        Assert.Equal(71u, words[6]);
        Assert.Equal(89u, words[10]);
        Assert.Equal(93u, words[13]);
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
