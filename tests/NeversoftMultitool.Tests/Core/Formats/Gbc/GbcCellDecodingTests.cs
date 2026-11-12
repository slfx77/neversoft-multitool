using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

/// <summary>Checks allocation-free GBC cell decoding with literal hardware bytes and caller-owned pixel storage.</summary>
public sealed class GbcCellDecodingTests
{
    /// <summary>Literal bitplanes retain all four colors and each flip combination without touching adjacent storage or input bytes.</summary>
    /// <param name="flipX">Whether the hardware cell reverses its horizontal pixel order.</param>
    /// <param name="flipY">Whether the hardware cell reverses its vertical pixel order.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void LiteralBitplanesAndFlipsFillOnlyBorrowedCell(bool flipX, bool flipY)
    {
        var tile = CreateTile();
        var palette = CreatePalette();
        var originalTile = tile.ToArray();
        var originalPalette = palette.ToArray();
        var guard = new Rgba32(9, 17, 33, 65);
        var destination = Enumerable.Repeat(guard, 66).ToArray();
        byte[] expectedIndices =
        [
            1, 0, 0, 0, 0, 0, 0, 2,
            0, 1, 2, 0, 0, 0, 0, 0,
            0, 0, 0, 3, 0, 0, 0, 0,
            0, 0, 0, 0, 1, 2, 0, 0,
            0, 0, 0, 0, 0, 0, 1, 1,
            2, 2, 0, 0, 0, 0, 0, 0,
            1, 2, 1, 2, 1, 2, 1, 2,
            3, 3, 3, 3, 3, 3, 3, 3
        ];
        Rgba32[] expectedColors =
        [
            new(132, 0, 0, 255),
            new(255, 0, 0, 255),
            new(0, 255, 0, 255),
            new(0, 0, 255, 255)
        ];

        GbcGraphics.DecodeCell(tile, palette, MemoryMarshal.AsBytes(destination.AsSpan(1, 64)), flipX, flipY,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(guard, destination[0]);
        Assert.Equal(guard, destination[^1]);
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var expectedIndex = expectedIndices[(flipY ? 7 - y : y) * 8 + (flipX ? 7 - x : x)];
                Assert.Equal(expectedColors[expectedIndex], destination[1 + y * 8 + x]);
            }
        }
        Assert.Equal(originalTile, tile);
        Assert.Equal(originalPalette, palette);
    }

    /// <summary>Color zero remains opaque for maps and becomes transparent black only under the existing sprite policy.</summary>
    /// <param name="transparentZero">Whether the caller selects the sprite index-zero rule.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyIndexZeroUsesOptionalTransparency(bool transparentZero)
    {
        var tile = new byte[16];
        tile[0] = 0x80;
        var destination = new Rgba32[64];

        GbcGraphics.DecodeCell(tile, CreatePalette(), MemoryMarshal.AsBytes(destination.AsSpan()), false, false, transparentZero,
            TestContext.Current.CancellationToken);

        Assert.Equal(new Rgba32(255, 0, 0, 255), destination[0]);
        var zero = transparentZero ? default : new Rgba32(132, 0, 0, 255);
        Assert.All(destination.Skip(1), pixel => Assert.Equal(zero, pixel));
    }

    /// <summary>Every incomplete or oversized extent fails before any destination pixel or adjacent guard is written.</summary>
    /// <param name="tileBytes">The supplied bitplane extent.</param>
    /// <param name="paletteBytes">The supplied palette extent.</param>
    /// <param name="destinationPixels">The borrowed destination extent.</param>
    /// <param name="parameter">The invalid caller argument reported by the decoder.</param>
    [Theory]
    [InlineData(15, 8, 64, "tile")]
    [InlineData(17, 8, 64, "tile")]
    [InlineData(16, 7, 64, "palette")]
    [InlineData(16, 9, 64, "palette")]
    [InlineData(16, 8, 63, "pixels")]
    [InlineData(16, 8, 65, "pixels")]
    public void InvalidCellExtentsDoNotWriteBorrowedPixels(int tileBytes, int paletteBytes,
        int destinationPixels, string parameter)
    {
        var guard = new Rgba32(9, 17, 33, 65);
        var destination = Enumerable.Repeat(guard, destinationPixels + 2).ToArray();

        Assert.Throws<ArgumentException>(parameter, () => GbcGraphics.DecodeCell(
            new byte[tileBytes], new byte[paletteBytes], MemoryMarshal.AsBytes(destination.AsSpan(1, destinationPixels)), false, false,
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.All(destination, pixel => Assert.Equal(guard, pixel));
    }

    /// <summary>A canceled request retains its original token and leaves the complete borrowed output unchanged.</summary>
    /// <returns>Completion after cancellation has been observed before decoding or pixel writes.</returns>
    [Fact]
    public async Task PreCancellationLeavesBorrowedCellAndGuardsUnchanged()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var guard = new Rgba32(9, 17, 33, 65);
        var destination = Enumerable.Repeat(guard, 66).ToArray();

        var failure = Assert.ThrowsAny<OperationCanceledException>(() => GbcGraphics.DecodeCell(
            CreateTile(), CreatePalette(), MemoryMarshal.AsBytes(destination.AsSpan(1, 64)), false, false,
            cancellationToken: cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.All(destination, pixel => Assert.Equal(guard, pixel));
    }

    /// <summary>Supplies independent literal bitplanes with asymmetric rows and all four hardware color indices.</summary>
    /// <returns>One complete sixteen-byte hardware cell.</returns>
    private static byte[] CreateTile() => Convert.FromHexString("8001402010100804030000C0AA55FFFF");

    /// <summary>Supplies literal RGB555 words for dark red, red, green and blue without invoking the decoder under test.</summary>
    /// <returns>One four-color little-endian palette.</returns>
    private static byte[] CreatePalette() => Convert.FromHexString("10001F00E003007C");

    /// <summary>Byte-based callers cannot provide partial or oversized RGBA pixels.</summary>
    [Theory]
    [InlineData(255)]
    [InlineData(257)]
    public void PackedCellRejectsNonPixelByteExtentsBeforeWriting(int bytes)
    {
        var destination = Enumerable.Repeat((byte)0xA5, bytes).ToArray();
        Assert.Throws<ArgumentException>("pixels", () => GbcGraphics.DecodeCell(
            CreateTile(), CreatePalette(), destination, false, false));
        Assert.All(destination, value => Assert.Equal((byte)0xA5, value));
    }

}
