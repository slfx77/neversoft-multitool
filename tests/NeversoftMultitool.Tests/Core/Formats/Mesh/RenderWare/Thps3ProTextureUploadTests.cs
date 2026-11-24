using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

public sealed class Thps3ProTextureUploadTests
{
    // Two palette entries: (7, 8, 255, 127) and (248, 127, 128, 128), selected in order.
    // PAL4 packs indices 0 and 1 into one byte. PAL8 stores one index per byte.
    private const string Pal4 = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABBAMAAAAGDGK5AAAABlBMVEUHCP/4f4Co3wA2AAAAAnRSTlN/gDOMKyEAAAAKSURBVHicY2AEAAADAAJL9d3qAAAAAElFTkSuQmCC";
    private const string Pal8 = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAMAAADD/I+4AAAABlBMVEUHCP/4f4Co3wA2AAAAAnRSTlN/gDOMKyEAAAALSURBVHicY2BgBAAABAACv3o/SgAAAABJRU5ErkJggg==";

    [Theory]
    [InlineData(4, Pal4)]
    [InlineData(8, Pal8)]
    public void UploadWritesRgb5A1ComponentsAndRetainsDestinationRasterDeclarations(int depth, string encoded)
    {
        var original = Raster(depth);
        Assert.True(Thps3ProTextureUpload.TryApply(original, Convert.FromBase64String(encoded), out var updated,
            out var reason, TestContext.Current.CancellationToken), reason);
        Assert.Equal(new byte[] { 0, 1, 31, 0, 31, 15, 16, 1 }, updated.Pixels.ToArray());
        Assert.Equal(new byte[8], original.Pixels.ToArray());
        Assert.Equal(original with { Pixels = updated.Pixels }, updated);
    }

    [Theory]
    [InlineData(4, 0x4504, Pal4)]
    [InlineData(8, 0x2504, Pal8)]
    public void Rgba8PalettesKeepRgbAndUseTheGsAlphaRange(int depth, int format, string encoded)
    {
        var original = Raster(depth) with { RasterFormat = (ushort)format, ComponentEncoding = RwPs2TextureComponentEncoding.Rgba8 };
        Assert.True(Thps3ProTextureUpload.TryApply(original, Convert.FromBase64String(encoded), out var updated,
            out var reason, TestContext.Current.CancellationToken), reason);
        Assert.Equal(new byte[] { 7, 8, 255, 63, 248, 127, 128, 64 }, updated.Pixels.ToArray());
    }

    [Fact]
    public void IncompatibleDimensionsDepthAndPaletteStorageDeclineTheNativeUpload()
    {
        var original = Raster(4);
        var data = Convert.FromBase64String(Pal4);
        foreach (var incompatible in new[] { original with { Width = 1 }, Raster(8),
                     original with { RasterFormat = 0x4104, ComponentEncoding = RwPs2TextureComponentEncoding.Rgba8 } })
        {
            Assert.False(Thps3ProTextureUpload.TryApply(incompatible, data, out var result, out var reason,
                TestContext.Current.CancellationToken));
            Assert.Null(result);
            Assert.NotEmpty(reason!);
        }
    }

    private static RwPs2NativeTexture Raster(int depth) =>
        new("shirt.png", "shirt.png", 2, 1, depth, (ushort)(depth == 4 ? 0x4104 : 0x2104), 0,
            0x1102, 1, 2, 3, 4, 5, 6, 7, RwPs2TextureComponentEncoding.Rgb5A1, new byte[8]);
}
