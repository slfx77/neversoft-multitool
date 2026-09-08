using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcGraphicsTests
{
    [Fact]
    public void DecodesDocumentedPlaneOrderAndLeftmostBit()
    {
        var source = Convert.FromHexString("3C7E4242424242427E5E7E0A7C56387C");
        var pixels = new byte[64];
        GbcGraphics.DecodeTile(source, pixels);
        Assert.Equal(new byte[] { 0, 2, 3, 3, 3, 3, 2, 0 }, pixels[..8]);
        Assert.Equal(new byte[] { 0, 2, 3, 3, 3, 2, 0, 0 }, pixels[56..]);
    }

    [Fact]
    public void ExpandsRgbAndIgnoresUnusedHighBit()
    {
        Assert.Equal(new Rgba32(255, 0, 0, 255), GbcGraphics.DecodeColor(0x001F));
        Assert.Equal(new Rgba32(0, 255, 0, 255), GbcGraphics.DecodeColor(0x03E0));
        Assert.Equal(new Rgba32(0, 0, 255, 255), GbcGraphics.DecodeColor(0x7C00));
        Assert.Equal(new Rgba32(132, 132, 132, 255), GbcGraphics.DecodeColor(0x4210));
        Assert.Equal(GbcGraphics.DecodeColor(0x4210), GbcGraphics.DecodeColor(0xC210));
    }

    [Fact]
    public void AttributeBankPaletteAndFlipsApplyPerMapCell()
    {
        var vram = new byte[16384];
        var palette = new byte[64];
        vram[8192 + 7 * 16] = 0x80;
        palette[3 * 8 + 2] = 31;
        using var normal = GbcGraphics.RenderTilemap(vram, [7], [0x0B], palette, 1, 1);
        using var flipped = GbcGraphics.RenderTilemap(vram, [7], [0xEB], palette, 1, 1);
        Assert.Equal(new Rgba32(255, 0, 0, 255), normal[0, 0]);
        Assert.Equal(normal[0, 0], flipped[7, 7]);
        Assert.Equal(new Rgba32(0, 0, 0, 255), flipped[0, 0]);
    }

    [Fact]
    public void SignedTileModeUses9000ForZeroAnd8800For128()
    {
        var vram = new byte[16384];
        var palette = new byte[64];
        vram[4096] = 0x80;
        vram[2048 + 1] = 0x80;
        palette[2] = 31;
        palette[4] = 0xE0;
        palette[5] = 3;
        using var image = GbcGraphics.RenderTilemap(vram, [0, 128], [0, 0], palette, 2, 1, false);
        Assert.Equal(new Rgba32(255, 0, 0, 255), image[0, 0]);
        Assert.Equal(new Rgba32(0, 255, 0, 255), image[8, 0]);
    }

    [Fact]
    public void TallSpriteMasksOddTileAndFlipsBothHalvesWithTransparency()
    {
        var vram = new byte[16384];
        var palette = new byte[64];
        vram[8192 + 2 * 16] = 0x80;
        vram[8192 + 3 * 16 + 1] = 0x80;
        palette[2] = 31;
        palette[4] = 0xE0;
        palette[5] = 3;
        using var sprite = GbcGraphics.RenderSprite(vram, palette, 3, 0x68, true);
        Assert.Equal(new Rgba32(255, 0, 0, 255), sprite[7, 15]);
        Assert.Equal(new Rgba32(0, 255, 0, 255), sprite[7, 7]);
        Assert.Equal(default, sprite[0, 0]);
    }

    [Fact]
    public void TallScrollingMapsRetainTheirNativeRowsWithinTheTotalPixelBound()
    {
        var vram = new byte[16384];
        var palette = new byte[64];
        var map = new byte[1280];
        map[^1] = 1;
        vram[16] = 128;
        palette[2] = 31;
        using var image = GbcGraphics.RenderTilemap(vram, map, new byte[1280], palette, 1, 1280);
        Assert.Equal(10240, image.Height);
        Assert.Equal(new Rgba32(255, 0, 0, 255), image[0, 10232]);
        Assert.Equal(new Rgba32(0, 0, 0, 255), image[0, 0]);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            GbcGraphics.RenderTilemap(vram, [], [], palette, 1024, 1280));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            GbcGraphics.RenderTilemap(vram, [], [], palette, 1, 2049));
    }

    [Fact]
    public void RejectsIncompleteMemoryAndUnboundedMap()
    {
        Assert.Throws<ArgumentException>(() => GbcGraphics.DecodeTile(new byte[15], new byte[64]));
        Assert.Throws<InvalidDataException>(() => GbcGraphics.RenderSprite(new byte[8192], new byte[64], 0, 0, false));
        Assert.Throws<InvalidDataException>(() =>
            GbcGraphics.RenderTilemap(new byte[16384], [0], [], new byte[64], 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            GbcGraphics.RenderTilemap(new byte[16384], [], [], new byte[64], 1024, 1024));
    }
}