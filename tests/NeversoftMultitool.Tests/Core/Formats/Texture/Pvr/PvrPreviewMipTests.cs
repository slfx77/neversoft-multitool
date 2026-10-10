using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture.Pvr;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Pvr;

/// <summary>Checks authored standalone PVR preview levels against literal pixels and unchanged base decoding.</summary>
public sealed class PvrPreviewMipTests
{
    private static readonly byte[] Red = [255, 0, 0, 255];
    private static readonly byte[] Green = [0, 255, 0, 255];
    private static readonly byte[] Blue = [0, 0, 255, 255];
    private static readonly byte[] RectanglePixels =
    [
        255, 0, 0, 255, 0, 255, 0, 255,
        0, 0, 255, 255, 255, 255, 255, 255
    ];

    /// <summary>Twiddled authored levels retain their distinct pixels, largest-first identities and original input.</summary>
    /// <param name="gbix">Whether the same PVRT is preceded by its optional GBIX chunk.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwiddledLevelsRetainLiteralPixelsAndBase(bool gbix)
    {
        var data = BuildTwiddled(gbix);
        var original = data.ToArray();

        var images = PvrFileDecoder.DecodePreviewImages(data, TestContext.Current.CancellationToken);

        Assert.NotNull(images);
        Assert.Equal(3, images.Count);
        AssertSolid(images[0], 4, Red);
        AssertSolid(images[1], 2, Green);
        AssertSolid(images[2], 1, Blue);
        AssertBaseMatchesLegacy(data, images[0]);
        Assert.Equal(original, data);
    }

    /// <summary>VQ exposes its real 4x4 and 2x2 levels without fabricating a 1x1 surface from the sentinel.</summary>
    [Fact]
    public void VqLevelsRetainAuthoredMinimumAndBase()
    {
        var payload = new byte[0x806];
        WriteWords(payload, 0, 4, 0xF800);
        WriteWords(payload, 8, 4, 0x07E0);
        payload[0x800] = 0xFF; // Sentinel, not a color or an authored 1x1 level.
        payload[0x801] = 1; // 2x2 green codebook entry; main indices remain red entry zero.
        var data = Container(payload, 4, 4, 4);

        var images = PvrFileDecoder.DecodePreviewImages(data, TestContext.Current.CancellationToken);

        Assert.NotNull(images);
        Assert.Equal(2, images.Count);
        AssertSolid(images[0], 4, Red);
        AssertSolid(images[1], 2, Green);
        AssertBaseMatchesLegacy(data, images[0]);
    }

    /// <summary>A non-mipmapped rectangle retains its exact row order and a single selectable base surface.</summary>
    [Fact]
    public void RectangleKeepsBaseOnlyPixels()
    {
        var payload = new byte[8];
        WriteWords(payload, 0, 1, 0xF800);
        WriteWords(payload, 2, 1, 0x07E0);
        WriteWords(payload, 4, 1, 0x001F);
        WriteWords(payload, 6, 1, 0xFFFF);
        var data = Container(payload, 9, 2, 2);

        var images = PvrFileDecoder.DecodePreviewImages(data, TestContext.Current.CancellationToken);

        Assert.NotNull(images);
        var image = Assert.Single(images);
        Assert.Equal(2, image.Width);
        Assert.Equal(2, image.Height);
        Assert.True(image.Pixels.Span.SequenceEqual(RectanglePixels));
        AssertBaseMatchesLegacy(data, image);
    }

    /// <summary>The existing rectangular mip-tagged base remains available without treating it as a square chain.</summary>
    [Fact]
    public void NonSquareMipTagKeepsExistingBaseOnlyFallback()
    {
        var data = BuildTwiddled(false);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), 2);

        var images = PvrFileDecoder.DecodePreviewImages(data, TestContext.Current.CancellationToken);

        Assert.NotNull(images);
        var image = Assert.Single(images);
        Assert.Equal(4, image.Width);
        Assert.Equal(2, image.Height);
        AssertBaseMatchesLegacy(data, image);
    }

    /// <summary>Trailing bytes cannot admit optional mip levels outside the declared PVRT payload.</summary>
    /// <remarks>The legacy base reader's historical suffix behavior is intentionally retained, not tightened here.</remarks>
    [Fact]
    public void IncompleteDeclaredMipExtentRetainsOnlyOriginalBase()
    {
        var data = BuildTwiddled(false);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 20); // Metadata plus only 12 declared payload bytes.

        var images = PvrFileDecoder.DecodePreviewImages(data, TestContext.Current.CancellationToken);

        Assert.NotNull(images);
        var image = Assert.Single(images);
        AssertSolid(image, 4, Red);
        AssertBaseMatchesLegacy(data, image);
    }

    /// <summary>Invalid PVRT extents retain the existing null admission rather than publishing partial options.</summary>
    /// <param name="pastEnd">Whether the declared chunk exceeds the original input instead of being below its header size.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MalformedContainerRetainsNullAdmission(bool pastEnd)
    {
        var data = BuildTwiddled(false);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), pastEnd ? (uint)data.Length : 7);

        Assert.Null(PvrFileDecoder.DecodeToRgba(data));
        Assert.Null(PvrFileDecoder.DecodePreviewImages(data, TestContext.Current.CancellationToken));
    }

    /// <summary>An unsupported stored layout remains unavailable rather than becoming a fabricated mip chain.</summary>
    [Fact]
    public void UnsupportedLayoutRemainsUnavailable()
    {
        var data = BuildTwiddled(false);
        data[9] = 7;

        Assert.Null(PvrFileDecoder.DecodeToRgba(data));
        Assert.Null(PvrFileDecoder.DecodePreviewImages(data, TestContext.Current.CancellationToken));
    }

    /// <summary>A physically short base preserves the original failure type before any optional levels are returned.</summary>
    [Fact]
    public void TruncatedBasePreservesOriginalFailure()
    {
        var data = BuildTwiddled(false)[..^1];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)data.Length - 8);

        Assert.Throws<EndOfStreamException>(() => PvrFileDecoder.DecodeToRgba(data));
        Assert.Throws<EndOfStreamException>(() =>
            PvrFileDecoder.DecodePreviewImages(data, TestContext.Current.CancellationToken));
    }

    /// <summary>Pre-cancellation propagates the original token without mutating or decoding the input.</summary>
    [Fact]
    public void PreCancellationRetainsTokenAndInput()
    {
        var data = BuildTwiddled(false);
        var original = data.ToArray();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var error = Assert.Throws<OperationCanceledException>(() =>
            PvrFileDecoder.DecodePreviewImages(data, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(original, data);
    }

    /// <summary>Authors a four-pixel-square chain with literal blue 1x1, green 2x2 and red 4x4 surfaces.</summary>
    /// <param name="gbix">Whether to prepend the optional eight-byte GBIX metadata payload.</param>
    /// <returns>A complete independent RGB565 twiddled-mipmap container.</returns>
    private static byte[] BuildTwiddled(bool gbix)
    {
        var payload = new byte[44];
        WriteWords(payload, 0, 1, 0xFFFF); // Encoded sentinel, not a displayed level.
        WriteWords(payload, 2, 1, 0x001F);
        WriteWords(payload, 4, 4, 0x07E0);
        WriteWords(payload, 12, 16, 0xF800);
        return Container(payload, 2, 4, 4, gbix);
    }

    /// <summary>Writes only independently specified PVRT/optional GBIX headers around an authored pixel payload.</summary>
    /// <param name="payload">The exact encoded texture bytes.</param>
    /// <param name="dataType">The literal Dreamcast storage-layout byte.</param>
    /// <param name="width">The authored base width.</param>
    /// <param name="height">The authored base height.</param>
    /// <param name="gbix">Whether to include the optional GBIX prefix.</param>
    /// <returns>A new complete container with RGB565 color encoding.</returns>
    private static byte[] Container(byte[] payload, byte dataType, ushort width, ushort height, bool gbix = false)
    {
        var offset = gbix ? 16 : 0;
        var data = new byte[offset + 16 + payload.Length];
        if (gbix)
        {
            "GBIX"u8.CopyTo(data);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 8);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 0x12345678);
        }
        "PVRT"u8.CopyTo(data.AsSpan(offset));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset + 4), (uint)payload.Length + 8);
        data[offset + 8] = 1;
        data[offset + 9] = dataType;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 12), width);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 14), height);
        payload.CopyTo(data, offset + 16);
        return data;
    }

    /// <summary>Fills an authored fixture range with an independently chosen little-endian 16-bit color.</summary>
    /// <param name="payload">The fixture's encoded payload.</param>
    /// <param name="offset">The exact byte position of the first color.</param>
    /// <param name="count">The number of repeated color words.</param>
    /// <param name="color">The literal RGB565 word.</param>
    private static void WriteWords(byte[] payload, int offset, int count, ushort color)
    {
        for (var index = 0; index < count; index++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset + index * 2), color);
        }
    }

    /// <summary>Checks every returned pixel against one independently supplied literal color.</summary>
    /// <param name="image">The actual preview level.</param>
    /// <param name="dimension">The independently expected square dimension.</param>
    /// <param name="pixel">The literal expected RGBA pixel.</param>
    private static void AssertSolid(DecodedImage image, int dimension, byte[] pixel)
    {
        Assert.Equal(dimension, image.Width);
        Assert.Equal(dimension, image.Height);
        Assert.Equal(dimension * dimension * 4, image.Pixels.Length);
        for (var offset = 0; offset < image.Pixels.Length; offset += 4)
        {
            Assert.True(image.Pixels.Span.Slice(offset, 4).SequenceEqual(pixel));
        }
    }

    /// <summary>Checks that exposing authored levels cannot replace the original base used by exports and thumbnails.</summary>
    /// <param name="data">The exact original container bytes.</param>
    /// <param name="image">The returned base preview.</param>
    private static void AssertBaseMatchesLegacy(byte[] data, DecodedImage image)
    {
        var legacy = PvrFileDecoder.DecodeToRgba(data);
        Assert.True(legacy.HasValue);
        var expected = legacy.GetValueOrDefault();
        Assert.Equal(expected.Width, image.Width);
        Assert.Equal(expected.Height, image.Height);
        Assert.True(image.Pixels.Span.SequenceEqual(expected.Rgba));
    }
}
