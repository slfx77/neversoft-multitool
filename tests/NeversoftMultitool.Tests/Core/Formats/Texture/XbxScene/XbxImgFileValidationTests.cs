using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.XbxScene;

public sealed class XbxImgFileValidationTests
{
    [Fact]
    public void Parse_PaletteSizeLargerThanRemainingData_FailsWithoutTextures()
    {
        var data = CreateSinglePixelImg(uint.MaxValue);

        var result = XbxImgFile.Parse(data);

        Assert.False(result.Success);
        Assert.Equal("Truncated palette", result.ErrorMessage);
        Assert.Empty(result.Textures);
    }

    [Fact]
    public void Parse_PaletteSizeNotDivisibleByBgraEntrySize_FailsWithoutTextures()
    {
        var data = CreateSinglePixelImg(1, 34);

        var result = XbxImgFile.Parse(data);

        Assert.False(result.Success);
        Assert.Equal("Invalid palette size 1 (BGRA entries require 4 bytes)", result.ErrorMessage);
        Assert.Empty(result.Textures);
    }

    [Fact]
    public void Parse_ZeroPaletteSize_DecodesBgraPixelAsRgba()
    {
        var data = CreateSinglePixelImg(0);
        data[32] = 0x10;
        data[33] = 0x20;
        data[34] = 0x30;
        data[35] = 0xFF;

        var result = XbxImgFile.Parse(data);

        Assert.True(result.Success, result.ErrorMessage);
        var texture = Assert.Single(result.Textures);
        Assert.Equal(1, texture.Width);
        Assert.Equal(1, texture.Height);
        Assert.Equal(new byte[] { 0x30, 0x20, 0x10, 0xFF }, texture.Pixels);
    }

    [Fact]
    public void Parse_ReadsTheShownRowsOfAPictureWithASizeInPowersOfTwo()
    {
        // 2x3 shown of 2x4 stored. The first stored row is not shown, and the last one is the top.
        var data = CreateSinglePixelImg(16, 32 + 16 + 8);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 0xCCCCCCCC);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(24), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), 3);
        for (var colour = 0; colour < 4; colour++)
        {
            data[32 + colour * 4 + 2] = (byte)(colour * 10);
        }

        new byte[] { 0, 0, 1, 1, 2, 2, 3, 3 }.CopyTo(data.AsSpan(48));

        var texture = Assert.Single(XbxImgFile.Parse(data).Textures);

        Assert.Equal((2, 3), (texture.Width, texture.Height));
        Assert.Equal(new byte[] { 30, 30, 20, 20, 10, 10 }, texture.Pixels!.Where(static (_, at) => at % 4 == 0));
    }

    private static byte[] CreateSinglePixelImg(uint clutSize, int length = 36)
    {
        var data = new byte[length];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 2);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(28), clutSize);
        return data;
    }
}