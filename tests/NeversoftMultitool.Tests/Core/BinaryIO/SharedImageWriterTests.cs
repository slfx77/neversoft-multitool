using NeversoftMultitool.Core.BinaryIO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.BinaryIO;

/// <summary>Checks the public memory encoder's pixel contract independently of its PNG implementation.</summary>
public sealed class SharedImageWriterTests
{
    /// <summary>Rows, straight alpha and RGB under zero alpha survive encoding into an independently owned result.</summary>
    [Fact]
    public void EncodingPreservesRowOrderAndStraightAlphaWithoutChangingInput()
    {
        byte[] pixels =
        [
            11, 22, 33, 0, 44, 55, 66, 127,
            77, 88, 99, 255, 101, 102, 103, 1
        ];
        var original = pixels.ToArray();

        var png = ImageWriter.WritePngToMemory(2, 2, pixels);

        Assert.Equal(original, pixels);
        Array.Clear(pixels); // The completed PNG must no longer depend on the caller's pixels.
        using var image = Image.Load<Rgba32>(png);
        Assert.Equal((2, 2), (image.Width, image.Height));
        Assert.Equal(new Rgba32(11, 22, 33, 0), image[0, 0]);
        Assert.Equal(new Rgba32(44, 55, 66, 127), image[1, 0]);
        Assert.Equal(new Rgba32(77, 88, 99, 255), image[0, 1]);
        Assert.Equal(new Rgba32(101, 102, 103, 1), image[1, 1]);
    }

    /// <summary>Unused bytes after the requested image are accepted and remain untouched.</summary>
    [Fact]
    public void EncodingAcceptsTrailingBytesWithoutChangingTheBuffer()
    {
        byte[] pixels = [9, 18, 27, 36, 45, 54, 63, 72, 201, 202, 203];
        var original = pixels.ToArray();

        var png = ImageWriter.WritePngToMemory(1, 2, pixels);

        Assert.Equal(original, pixels);
        using var image = Image.Load<Rgba32>(png);
        Assert.Equal((1, 2), (image.Width, image.Height));
        Assert.Equal(new Rgba32(9, 18, 27, 36), image[0, 0]);
        Assert.Equal(new Rgba32(45, 54, 63, 72), image[0, 1]);
    }

    /// <summary>An incomplete final pixel rejects the request through the existing argument-exception family.</summary>
    [Fact]
    public void UndersizedInputIsRejectedWithoutMutation()
    {
        byte[] pixels = [1, 2, 3, 4, 5, 6, 7];
        var original = pixels.ToArray();

        Assert.ThrowsAny<ArgumentException>(() => ImageWriter.WritePngToMemory(1, 2, pixels));

        Assert.Equal(original, pixels);
    }

    /// <summary>Neither dimension may be zero or negative, even when a pixel buffer is available.</summary>
    /// <param name="width">The supplied image width.</param>
    /// <param name="height">The supplied image height.</param>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(1, 0)]
    [InlineData(1, -1)]
    public void NonPositiveDimensionsRemainArgumentFailures(int width, int height)
    {
        byte[] pixels = [1, 2, 3, 4];
        var original = pixels.ToArray();

        Assert.ThrowsAny<ArgumentException>(() => ImageWriter.WritePngToMemory(width, height, pixels));

        Assert.Equal(original, pixels);
    }

    /// <summary>A missing pixel buffer is rejected rather than interpreted as an empty image.</summary>
    [Fact]
    public void NullInputRemainsAnArgumentFailure()
    {
        Assert.ThrowsAny<ArgumentException>(() => ImageWriter.WritePngToMemory(1, 1, null!));
    }
}
