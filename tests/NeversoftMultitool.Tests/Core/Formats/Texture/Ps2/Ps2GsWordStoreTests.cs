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

    // A last group of fewer than four raw bytes replaces its whole word: the bytes given, then zero.
    [Fact]
    public void RawBytesCompleteALastPartialWordWithZero()
    {
        var vram = new Ps2GsVram();
        vram.WriteRawBytes(0, [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
        vram.WriteRawBytes(0, [0x11, 0x22, 0x33, 0x44, 0x55]);
        Assert.Equal(new[] { 0x4433_2211u, 0x0000_0055u }, vram.ReadRawBlockWords(0, 2));
    }

    // A rectangle whose source ends early writes the pixels it has and leaves the rest as they were.
    [Fact]
    public void ARectangleStopsWhereItsSourceEnds()
    {
        var vram = new Ps2GsVram();
        vram.WriteRawBytes(0, [0xEE, 0xEE, 0xEE, 0xEE, 0xEE, 0xEE, 0xEE, 0xEE]);
        vram.WriteRect(0, 1, Ps2GsVram.PSMCT32, 2, 1, [1, 2, 3, 4, 5, 6]);
        Assert.Equal(new[] { 0x0403_0201u, 0xEEEE_EEEEu }, vram.ReadRawBlockWords(0, 2));
    }

    // (0, 0) of a 16-bit buffer is the low half of word 0. The low 16 mask bits protect its stored bits as
    // they are stored, and the pixel in the other half of the word is untouched.
    [Fact]
    public void SixteenBitDrawingKeepsItsMaskedBitsAndTheOtherHalfWord()
    {
        var vram = new Ps2GsVram();
        vram.WriteRawBytes(0, [0x34, 0x12, 0x78, 0x56]);
        vram.WritePixel(0, 1, Ps2GsVram.PSMCT16, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFFE0u);
        Assert.Equal(0x5678_123Fu, Assert.Single(vram.ReadRawBlockWords(0, 1)));
    }
}
