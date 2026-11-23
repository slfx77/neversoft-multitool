using NeversoftMultitool.Core.Formats.Texture.Ps2;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Ps2;

public sealed class Ps2GsWordStoreTests
{
    // At (0,0) with base zero, CT32/24 select block 0 and Z32/24 select block 24
    // (Sony GS User's Manual v6.0, p. 164). Inspect physical words before any pixel reader.
    [Theory]
    [InlineData(Ps2GsVram.PSMCT32, 0u, 0xAE3A_C3F7u)]
    [InlineData(Ps2GsVram.PSMCT24, 0u, 0xA53A_C3F7u)]
    [InlineData(Ps2GsVram.PSMZ32, 24u, 0xAE3A_C3F7u)]
    [InlineData(Ps2GsVram.PSMZ24, 24u, 0xA53A_C3F7u)]
    public void DrawingUpdatesOnlyTheUnmaskedBitsOwnedByThatPixel(uint format, uint block, uint expected)
    {
        var vram = new Ps2GsVram();
        vram.WriteRawBytes(block, [0x3C, 0xC3, 0x5A, 0xA5, 0xEF, 0xBE, 0xAD, 0xDE]);

        // All of R, none of G, upper half of B, and lower half of A are writable.
        vram.WritePixel(0, 1, format, 0, 0, 0xF7, 0x84, 0x3D, 0x7E, 0xF00F_FF00u);
        vram.WritePixel(0, 1, format, 0, 0, 0, 0, 0, 0, uint.MaxValue);

        Assert.Equal(new[] { expected, 0xDEAD_BEEFu }, vram.ReadRawBlockWords(block, 2));
    }

    [Theory]
    [InlineData(Ps2GsVram.PSMCT32, 0u, 0x7856_3412u)]
    [InlineData(Ps2GsVram.PSMCT24, 0u, 0xA556_3412u)]
    [InlineData(Ps2GsVram.PSMZ32, 24u, 0x7856_3412u)]
    [InlineData(Ps2GsVram.PSMZ24, 24u, 0x7856_3412u)]
    public void CapturedWordTransfersKeepTheirOriginalStorageWidth(uint format, uint block, uint expected)
    {
        var vram = new Ps2GsVram();
        vram.WriteRawBytes(block, [0x3C, 0xC3, 0x5A, 0xA5]);
        // NMT's rectangle API receives four bytes for these formats, including its Z24 captures.
        vram.WriteRect(0, 1, format, 1, 1, [0x12, 0x34, 0x56, 0x78]);
        Assert.Equal(expected, Assert.Single(vram.ReadRawBlockWords(block, 1)));
    }
}
