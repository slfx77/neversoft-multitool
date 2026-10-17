using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Rendering.Level2d;
using Slfx77.Multitool.Core.Maps;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Rendering.Level2d;

/// <summary>Checks direct THPS2 regional art against literal tile composition and the existing full renderer.</summary>
/// <param name="paths">The existing source for one explicitly selected Hangar corpus case.</param>
public sealed class GbaLevelRegionTests(TestPaths paths)
{
    private const int RecordOffset = 0x100;

    /// <summary>Preserves painter order, tile zero and palette-index zero without constructing full regional output internally.</summary>
    [Fact]
    public void LiteralPlanesMatchExistingSurfaceAndRetainTransparentPaletteKeys()
    {
        var (rom, level) = CreateFixture();
        var original = GbaLevelImages.RenderColourSurface(rom, level);
        Assert.NotNull(original);
        var regions = GbaLevelImages.PrepareColourRegions(rom, level, TestContext.Current.CancellationToken);
        Assert.NotNull(regions);
        var pixels = new byte[64 * 64 * 4];

        regions.RenderRegion(0, 0, 64, 64, pixels, TestContext.Current.CancellationToken);

        Assert.Equal(original.Value.Rgba, pixels);
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, pixels.AsSpan((14 * 64 + 14) * 4, 4).ToArray());
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, pixels.AsSpan((16 * 64 + 16) * 4, 4).ToArray());
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, pixels.AsSpan((17 * 64 + 16) * 4, 4).ToArray());
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, pixels.AsSpan((40 * 64 + 40) * 4, 4).ToArray());
        var source = CreateSource(rom);
        Assert.True(source.TryGetLayerSize(Level2DLayer.Art, out var width, out var height));
        Assert.Equal((64, 64), (width, height));
        foreach (var layer in new[] { Level2DLayer.CollisionHeightfield, Level2DLayer.CollisionOverArt })
        {
            Assert.False(source.TryGetLayerSize(layer, out width, out height));
            Assert.Equal((0, 0), (width, height));
        }
    }

    /// <summary>Renders an unaligned edge region at its requested stride and clears every wholly outside pixel.</summary>
    [Fact]
    public void EdgeRegionsPreserveNativeBackgroundAndTransparentPadding()
    {
        var (rom, level) = CreateFixture();
        var source = CreateSource(rom);
        var original = GbaLevelImages.RenderColourSurface(rom, level);
        Assert.NotNull(original);
        var pixels = Enumerable.Repeat((byte)0xCC, 16 * 16 * 4).ToArray();

        source.RenderRegion(Level2DLayer.Art, 60, 60, 16, 16, pixels, TestContext.Current.CancellationToken);

        AssertRegion(original.Value, (60, 60, 16, 16), pixels);
        source.RenderRegion(Level2DLayer.Art, 64, 65, 16, 16, pixels, TestContext.Current.CancellationToken);
        Assert.All(pixels, value => Assert.Equal(0, value));
        var unaligned = new byte[20 * 20 * 4];
        source.RenderRegion(Level2DLayer.Art, 14, 14, 20, 20, unaligned, TestContext.Current.CancellationToken);
        AssertRegion(original.Value, (14, 14, 20, 20), unaligned);
    }

    /// <summary>Rejects invalid coordinates, extents and packed destination lengths before writing borrowed output.</summary>
    /// <param name="left">Requested pixel X.</param>
    /// <param name="top">Requested pixel Y.</param>
    /// <param name="width">Requested packed stride.</param>
    /// <param name="height">Requested height.</param>
    /// <param name="parameter">The deliberately preserved invalid argument identity.</param>
    [Theory]
    [InlineData(-1, 0, 1, 1, "left")]
    [InlineData(0, -1, 1, 1, "top")]
    [InlineData(0, 0, 0, 1, "width")]
    [InlineData(0, 0, 1, 0, "height")]
    [InlineData(int.MaxValue, 0, 1, 1, "width")]
    [InlineData(0, int.MaxValue, 1, 1, "height")]
    [InlineData(0, 0, 2, 1, "destination")]
    [InlineData(0, 0, 65536, 65536, "destination")]
    public void InvalidRectanglesDoNotTouchBorrowedDestination(int left, int top, int width, int height, string parameter)
    {
        var (rom, _) = CreateFixture();
        var source = CreateSource(rom);
        byte[] pixels = [0xCC, 0xCC, 0xCC, 0xCC];

        var failure = Assert.ThrowsAny<ArgumentException>(() =>
            source.RenderRegion(Level2DLayer.Art, left, top, width, height, pixels, TestContext.Current.CancellationToken));

        Assert.Equal(parameter, failure.ParamName);
        Assert.All(pixels, value => Assert.Equal(0xCC, value));
    }

    /// <summary>Propagates original pre-cancellation before preparing metadata or clearing the final destination.</summary>
    /// <returns>Completion after the source remains usable by a later independent request.</returns>
    [Fact]
    public async Task PreCancellationDoesNotPrepareOrWrite()
    {
        var (rom, _) = CreateFixture();
        var source = CreateSource(rom);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await canceled.CancelAsync();
        byte[] pixels = [0xCC, 0xCC, 0xCC, 0xCC];

        var failure = Assert.Throws<OperationCanceledException>(() =>
            source.RenderRegion(Level2DLayer.Art, 0, 0, 1, 1, pixels, canceled.Token));

        Assert.Equal(canceled.Token, failure.CancellationToken);
        Assert.All(pixels, value => Assert.Equal(0xCC, value));
        source.RenderRegion(Level2DLayer.Art, 0, 0, 1, 1, pixels, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, pixels);
    }

    /// <summary>Rejects a required malformed metatile table without publishing initialized or partial regional pixels.</summary>
    [Fact]
    public void MalformedMetatableDoesNotPublishRegionalPixels()
    {
        var (rom, level) = CreateFixture();
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(RecordOffset + 0x2A, 2), 5);
        var source = CreateSource(rom);
        byte[] pixels = [0xCC, 0xCC, 0xCC, 0xCC];
        Assert.Null(GbaLevelImages.RenderColourSurface(rom, level));
        source.RenderRegion(Level2DLayer.Art, 64, 64, 1, 1, pixels, TestContext.Current.CancellationToken);
        Assert.All(pixels, value => Assert.Equal(0, value));
        pixels.AsSpan().Fill(0xCC);

        Assert.Throws<InvalidDataException>(() =>
            source.RenderRegion(Level2DLayer.Art, 0, 0, 1, 1, pixels, TestContext.Current.CancellationToken));

        Assert.All(pixels, value => Assert.Equal(0xCC, value));
    }

    /// <summary>Rejects a malformed scan-relative address whose old signed field additions could wrap into an apparent range.</summary>
    [Fact]
    public void MalformedRecordOffsetDeclinesRegionalMetadataWithoutThrowing()
    {
        var (rom, level) = CreateFixture();
        var malformed = level with { RecordAddress = 0x8800010E };

        Assert.False(GbaLevelImages.TryGetColourSurfaceSize(rom, malformed, out var width, out var height));

        Assert.Equal((0, 0), (width, height));
        Assert.Null(GbaLevelImages.PrepareColourRegions(rom, malformed, TestContext.Current.CancellationToken));
        Assert.Null(GbaLevelImages.RenderColourSurface(rom, malformed));
    }

    /// <summary>Compares original Hangar art with unaligned/edge regions and an actual Shared padded native-density tile.</summary>
    /// <returns>Completion after the shared producer drains its existing source lease.</returns>
    [CorpusFact]
    public async Task HangarRegionsAndSharedTilesMatchExistingArt()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)",
            "Tony Hawk's Pro Skater 2 (USA, Europe).gba");
        Assert.SkipWhen(path is null, "Existing THPS2 GBA fixture unavailable.");
        var rom = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        var carved = GbaLevelCarver.Carve(rom);
        var source = GbaLevel2DSource.TryCreate(carved[0].Data, rom, Path.GetFileName(carved[0].Path));
        Assert.NotNull(source);
        var original = source.Render(Level2DLayer.Art);
        Assert.NotNull(original);
        Assert.Equal((2064, 1344), (original.Value.Width, original.Value.Height));
        Assert.True(source.TryGetLayerSize(Level2DLayer.Art, out var width, out var height));
        Assert.Equal((2064, 1344), (width, height));
        foreach (var region in new[] { (Left: 0, Top: 0, Width: 256, Height: 256),
                     (Left: 2060, Top: 1340, Width: 256, Height: 256),
                     (Left: 17, Top: 21, Width: 31, Height: 29) })
        {
            var pixels = new byte[region.Width * region.Height * 4];
            source.RenderRegion(Level2DLayer.Art, region.Left, region.Top, region.Width, region.Height, pixels,
                TestContext.Current.CancellationToken);
            AssertRegion(new GbaLevelImages.GbaLevelRender(width, height, original.Value.Rgba), region, pixels);
        }
        await using var tiles = new RegionalMapRasterTileSource(width, height, 7,
            (left, top, regionWidth, regionHeight, destination, token) =>
                source.RenderRegion(Level2DLayer.Art, left, top, regionWidth, regionHeight, destination, token),
            static () => new MediaInputOwner());

        var raster = await tiles.LoadTileAsync(new MapTileKey(0, 8, 5), TestContext.Current.CancellationToken);

        Assert.NotNull(raster);
        Assert.Equal(new MapRectangle(2048, 1280, 256, 256), raster.Bounds);
        Assert.Equal(MapRasterAlpha.Straight, raster.Alpha);
        AssertRegion(new GbaLevelImages.GbaLevelRender(width, height, original.Value.Rgba), (2048, 1280, 256, 256),
            raster.Image.Pixels.Span);
    }

    /// <summary>Builds a small actual legacy art layout with two literal LZ77 maps and three palette-colored 8bpp tiles.</summary>
    /// <returns>Original ROM bytes and their existing scan-relative level identity.</returns>
    private static (byte[] Rom, GbaLevelImages.GbaLevel Level) CreateFixture()
    {
        var rom = new byte[0xA00];
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(RecordOffset + 0x24, 2), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(RecordOffset + 0x26, 2), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(RecordOffset + 0x28, 2), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(RecordOffset + 0x2A, 2), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(RecordOffset + 0x2C, 4), 0x08000300);
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(RecordOffset + 0x30, 4), 0x08000400);
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(RecordOffset + 0x34, 4), 0x08000500);
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(RecordOffset + 0x38, 4), 0x08000600);
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(RecordOffset + 0x3C, 4), 0x08000700);
        rom.AsSpan(0x340, 64).Fill(1);
        rom.AsSpan(0x380, 64).Fill(2);
        rom.AsSpan(0x3C0, 64).Fill(3);
        rom.AsSpan(0x3C0, 8).Clear();
        var metatiles = new byte[32];
        for (var tile = 1; tile < 4; tile++)
        {
            for (var quad = 0; quad < 4; quad++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(metatiles.AsSpan(tile * 8 + quad * 2, 2), (ushort)tile);
            }
        }
        WriteLiteralStream(rom, 0x400, metatiles);
        var floor = new byte[32];
        for (var cell = 0; cell < 16; cell++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(floor.AsSpan(cell * 2, 2), 1);
        }
        WriteLiteralStream(rom, 0x500, floor);
        var overlay = new byte[32];
        BinaryPrimitives.WriteUInt16LittleEndian(overlay.AsSpan(0, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(overlay.AsSpan(10, 2), 3);
        WriteLiteralStream(rom, 0x600, overlay);
        var palette = new byte[512];
        BinaryPrimitives.WriteUInt16LittleEndian(palette.AsSpan(0, 2), 0x03E0);
        BinaryPrimitives.WriteUInt16LittleEndian(palette.AsSpan(2, 2), 0x001F);
        BinaryPrimitives.WriteUInt16LittleEndian(palette.AsSpan(4, 2), 0x03E0);
        BinaryPrimitives.WriteUInt16LittleEndian(palette.AsSpan(6, 2), 0x7C00);
        WriteLiteralStream(rom, 0x700, palette);
        return (rom, new GbaLevelImages.GbaLevel(0x08000000 + RecordOffset + 0x144, 0, 0, 0));
    }

    /// <summary>Binds the literal record through the production source identity route.</summary>
    /// <param name="rom">The original complete literal fixture.</param>
    /// <returns>The source retaining that exact unchanged ROM.</returns>
    private static GbaLevel2DSource CreateSource(byte[] rom) => Assert.IsType<GbaLevel2DSource>(
        GbaLevel2DSource.TryCreate(rom.AsSpan(RecordOffset, GbaLevelCarver.LevelRecordSize).ToArray(), rom, "literal.lvl.gba"));

    /// <summary>Writes a literal-only BIOS LZ77 stream at a fixed fixture offset.</summary>
    /// <param name="rom">Fixture storage with sufficient reserved capacity.</param>
    /// <param name="offset">First stream-header byte.</param>
    /// <param name="payload">The small decoded bytes, all emitted as original literal tokens.</param>
    private static void WriteLiteralStream(byte[] rom, int offset, ReadOnlySpan<byte> payload)
    {
        rom[offset++] = 0x10;
        rom[offset++] = (byte)payload.Length;
        rom[offset++] = (byte)(payload.Length >> 8);
        rom[offset++] = (byte)(payload.Length >> 16);
        for (var index = 0; index < payload.Length; index += 8)
        {
            rom[offset++] = 0;
            var length = Math.Min(8, payload.Length - index);
            payload.Slice(index, length).CopyTo(rom.AsSpan(offset, length));
            offset += length;
        }
    }

    /// <summary>Builds the expected packed intersection from the unchanged full-render oracle while keeping outside pixels transparent.</summary>
    /// <param name="original">The original complete renderer output.</param>
    /// <param name="region">The requested full packed stride and coordinates.</param>
    /// <param name="actual">The exact direct regional pixels to compare.</param>
    private static void AssertRegion(GbaLevelImages.GbaLevelRender original,
        (int Left, int Top, int Width, int Height) region, ReadOnlySpan<byte> actual)
    {
        var expected = new byte[region.Width * region.Height * 4];
        var copyWidth = Math.Max(0, Math.Min(region.Width, original.Width - region.Left));
        var copyHeight = Math.Max(0, Math.Min(region.Height, original.Height - region.Top));
        for (var y = 0; y < copyHeight; y++)
        {
            original.Rgba.AsSpan(((region.Top + y) * original.Width + region.Left) * 4, copyWidth * 4)
                .CopyTo(expected.AsSpan(y * region.Width * 4, copyWidth * 4));
        }
        Assert.Equal(expected, actual.ToArray());
    }
}
