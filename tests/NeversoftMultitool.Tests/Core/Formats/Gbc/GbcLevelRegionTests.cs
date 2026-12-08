using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Rendering.Level2d;
using Slfx77.Multitool.Core.Inspection;
using Slfx77.Multitool.Core.Maps;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

/// <summary>Checks direct regional GBC rendering against one retained independent whole-image golden per game.</summary>
/// <param name="paths">Existing named cartridge and golden roots; no fixture is copied or written.</param>
public sealed class GbcLevelRegionTests(TestPaths paths)
{
    /// <summary>THPS1's smallest authored scrolling level retains native palette pixels, transparent edges and borrowed-output ownership.</summary>
    /// <returns>Completion after bounded regional and admission checks against the retained level-zero golden.</returns>
    [CorpusFact]
    public async Task Thps1RegionKeepsGoldenPixelsPaddingAndBorrowedOwnership()
    {
        var token = TestContext.Current.CancellationToken;
        var rom = await LoadRomAsync("Tony Hawk's Pro Skater (2000-3, GBC - Final)", 1048576, token);
        var catalog = GbcThps1LevelCatalog.Load(rom, token);
        var source = GbcLevel2DSource.LoadLevels(rom, token)[0];
        var art = catalog.RenderBackground(0, token);
        using var whole = GbcRasterOracle.Image(art);
        var expected = GoldenHash("GbcThps1Levels.json", "levels", 0, "rgbaSha256");

        await AssertRegionsAsync(whole, rom, expected,
            (left, top, width, height, destination, cancellation) =>
                catalog.RenderBackgroundRegion(0, left, top, width, height, destination, cancellation),
            [], token);
        await AssertTiledSourceAsync(source, whole, token);
        AssertThumbnails(source, art, token);
    }

    /// <summary>THPS2's smallest authored level retains ordered uploads and palette pixels through independent regional buffers.</summary>
    /// <returns>Completion after unaligned, padded, concurrent-first-request and rejected-output checks.</returns>
    [CorpusFact]
    public async Task Thps2RegionKeepsGoldenPixelsPaddingAndBorrowedOwnership()
    {
        var token = TestContext.Current.CancellationToken;
        var rom = await LoadRomAsync("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)", 2097152, token);
        var catalog = GbcThps2LevelCatalog.Load(rom, token);
        var source = GbcLevel2DSource.LoadLevels(rom, token)[2];
        var art = catalog.RenderBackground(2, token);
        using var whole = GbcRasterOracle.Image(art);
        var expected = GoldenHash("GbcThps2Levels.json", "stages", 2, "rgbaSha256");

        await AssertRegionsAsync(whole, rom, expected,
            (left, top, width, height, destination, cancellation) =>
                catalog.RenderBackgroundRegion(2, left, top, width, height, destination, cancellation),
            [], token);
        await AssertTiledSourceAsync(source, whole, token);
        AssertThumbnails(source, art, token);
    }

    /// <summary>Canada's existing native flip words retain quadrant order and pixel orientation without expanding the logical map for each region.</summary>
    /// <returns>Completion after original flipped metatiles and standard regional ownership checks match the retained golden.</returns>
    [CorpusFact]
    public async Task Thps3RegionKeepsGoldenPixelsMetatileFlipsAndBorrowedOwnership()
    {
        var token = TestContext.Current.CancellationToken;
        var rom = await LoadRomAsync("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)", 1048576, token);
        var catalog = GbcThps3LevelCatalog.Load(rom, token);
        var source = GbcLevel2DSource.LoadLevels(rom, token)[2];
        var level = catalog.Levels[2];
        var art = catalog.RenderBackground(level.Index, token);
        using var whole = GbcRasterOracle.Image(art);
        var expected = GoldenHash("GbcThps3Levels.json", "levels", level.Index, "backgroundRgbaSha256");
        var map = catalog.ReadVisualMap(level.Index);
        var flippedRegions = map.Select((value, index) => (Value: value, Index: index))
            .Where(item => (item.Value & 0x6000) != 0)
            .GroupBy(item => item.Value & 0x6000)
            .Select(group => group.First())
            .Select(item => (Left: item.Index % level.WidthMetatiles * 16 + 3,
                Top: item.Index / level.WidthMetatiles * 16 + 5, Width: 19, Height: 21)).ToArray();
        Assert.NotEmpty(flippedRegions);
        Array.Fill(map, (ushort)0);

        await AssertRegionsAsync(whole, rom, expected,
            (left, top, width, height, destination, cancellation) =>
                catalog.RenderBackgroundRegion(level.Index, left, top, width, height, destination, cancellation),
            flippedRegions, token);
        await AssertTiledSourceAsync(source, whole, token);
        AssertThumbnails(source, art, token);
    }

    private static void AssertThumbnails(GbcLevel2DSource source, DecodedImage art, CancellationToken token)
    {
        foreach (var size in new[] { 1, 129 })
        {
            var expected = ImageThumbnailFitter.Fit(art, size, token);
            var actual = GbcLevelThumbnail.Render(source, size, token);
            Assert.Equal(expected.Width, actual.Width);
            Assert.Equal(expected.Height, actual.Height);
            Assert.True(expected.Pixels.Span.SequenceEqual(actual.Pixels.Span),
                $"The fitted thumbnail for {source.DisplayName} differs at {size} pixels.");
        }

        Assert.ThrowsAny<OperationCanceledException>(() =>
            GbcLevelThumbnail.Render(source, 129, new CancellationToken(canceled: true)));
    }

    /// <summary>Checks the actual source binding, lazy map descriptor and one borrowed edge tile against golden-qualified pixels.</summary>
    /// <param name="source">The real source produced by the existing game-specific LoadLevels route.</param>
    /// <param name="whole">The selected level's independent-golden-qualified whole-image reference.</param>
    /// <param name="token">The original request and source lifetime token.</param>
    /// <returns>Completion after native map binding, tile output and producer disposal.</returns>
    private static async Task AssertTiledSourceAsync(GbcLevel2DSource source, Image<Rgba32> whole,
        CancellationToken token)
    {
        var regional = Assert.IsAssignableFrom<ILevel2DRegionSource>(source);
        Assert.True(regional.TryGetLayerSize(Level2DLayer.Art, out var width, out var height));
        Assert.Equal(whole.Width, width);
        Assert.Equal(whole.Height, height);
        Assert.False(regional.TryGetLayerSize(Level2DLayer.CollisionDiagnostic,
            out var diagnosticWidth, out var diagnosticHeight));
        Assert.Equal(0, diagnosticWidth);
        Assert.Equal(0, diagnosticHeight);
        Assert.Throws<ArgumentException>("layer", () => regional.RenderRegion(
            Level2DLayer.CollisionDiagnostic, 0, 0, 1, 1, new byte[4], token));

        // Each request borrows this immutable catalog's already-owned ROM; no external resource needs retirement.
        await using var tiles = new RegionalMapRasterTileSource(width, height, 7,
            (left, top, tileWidth, tileHeight, destination, cancellation) => regional.RenderRegion(
                Level2DLayer.Art, left, top, tileWidth, tileHeight, destination, cancellation),
            static () => new MediaInputOwner(), token);
        var domain = new InspectionDomain(source, 7, source, tiles, typeof(Level2DMapAdapter), 0);
        var occurrence = $"original.gbc::levels/{source.EntryName}#occurrence=7";
        var document = Level2DMapAdapter.CreateTiledDocument(domain, occurrence, source.Layers,
            Level2DLayer.Art, tiles, width, height);

        Assert.Same(domain, document.Domain);
        Assert.Equal(occurrence, document.Coordinates.WorldId);
        Assert.Equal(Level2DMapAdapter.GetLayerId(Level2DLayer.Art), document.Coordinates.CellId);
        Assert.Equal("Pixel", document.Coordinates.Units);
        Assert.False(document.Coordinates.HasWorldMapping);
        Assert.Equal(new MapRectangle(0, 0, width, height), document.Bounds);
        Assert.Equal(source.Layers.Select(Level2DMapAdapter.GetLayerId),
            document.Layers.Select(layer => layer.Id));
        var selected = Assert.Single(document.Layers, layer => layer.Visible);
        Assert.Same(tiles, selected.TileSource);
        Assert.All(document.Layers, layer =>
        {
            Assert.Empty(layer.Rasters);
            if (!ReferenceEquals(layer, selected))
            {
                Assert.Null(layer.TileSource);
            }
        });
        Assert.Equal(7, tiles.Generation);
        var level = Assert.Single(tiles.Levels);
        var key = new MapTileKey(0, (width - 1) / 256, (height - 1) / 256);

        var raster = await tiles.LoadTileAsync(key, token);

        Assert.NotNull(raster);
        Assert.Equal(256, raster.Image.Width);
        Assert.Equal(256, raster.Image.Height);
        Assert.Equal(level.GetTileBounds(key.Column, key.Row), raster.Bounds);
        Assert.Equal(MapRasterAlpha.Straight, raster.Alpha);
        var expected = ExpectedRegion(whole, key.Column * 256, key.Row * 256, 256, 256, token);
        await tiles.DisposeAsync();
        Assert.True(expected.AsSpan().SequenceEqual(raster.Image.Pixels.Span),
            "The actual source-bound tile differs from golden-qualified pixels or transparent edge padding.");
    }

    /// <summary>Checks an independent golden before comparing direct regions, output admission and concurrent cache initialization.</summary>
    /// <param name="whole">The single existing whole-image path retained only as the regional pixel reference.</param>
    /// <param name="sourceCopy">The caller-owned ROM copy, overwritten after catalog creation to check source independence.</param>
    /// <param name="goldenHash">The existing independently recorded whole-image RGBA hash.</param>
    /// <param name="render">The actual catalog region method bound to its one original level.</param>
    /// <param name="additional">At most three source-authored flipped-metatile regions for THPS3.</param>
    /// <param name="token">The original test token forwarded to all uncanceled rendering.</param>
    /// <returns>Completion after every requested output and borrowed-buffer check.</returns>
    private static async Task AssertRegionsAsync(Image<Rgba32> whole, byte[] sourceCopy, string goldenHash,
        Action<int, int, int, int, Memory<byte>, CancellationToken> render,
        IReadOnlyList<(int Left, int Top, int Width, int Height)> additional, CancellationToken token)
    {
        Assert.Equal(goldenHash, HashImage(whole, token));
        Array.Fill(sourceCopy, (byte)0);

        var rejected = Enumerable.Repeat((byte)0xA5, 4 * 13 * 11 + 16).ToArray();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        await cancellation.CancelAsync();
        var failure = Assert.ThrowsAny<OperationCanceledException>(() =>
            render(3, 5, 13, 11, rejected.AsMemory(8, 4 * 13 * 11), cancellation.Token));
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.All(rejected, value => Assert.Equal((byte)0xA5, value));
        Assert.Throws<ArgumentException>("destination", () =>
            render(3, 5, 13, 11, rejected.AsMemory(8, 4 * 13 * 11 - 1), token));
        Assert.All(rejected, value => Assert.Equal((byte)0xA5, value));

        // No public preparation counter exists; this checks outside output without claiming a measured cache count.
        AssertRegion(whole, render, whole.Width + 3, whole.Height + 5, 17, 13, token);
        var first = Enumerable.Repeat((byte)0xA5, 19 * 21 * 4 + 16).ToArray();
        var second = Enumerable.Repeat((byte)0xA5, 17 * 13 * 4 + 16).ToArray();
        await Task.WhenAll(
            Task.Run(() => render(3, 5, 19, 21, first.AsMemory(8, 19 * 21 * 4), token), token),
            Task.Run(() => render(7, 11, 17, 13, second.AsMemory(8, 17 * 13 * 4), token), token));
        Assert.Equal(AssertRegion(whole, render, 3, 5, 19, 21, token), first);
        Assert.Equal(AssertRegion(whole, render, 7, 11, 17, 13, token), second);
        Array.Fill(first, (byte)0xCC);
        AssertRegion(whole, render, 3, 5, 19, 21, token);
        AssertRegion(whole, render, whole.Width - 7, whole.Height - 5, 256, 256, token);
        foreach (var region in additional)
        {
            token.ThrowIfCancellationRequested();
            AssertRegion(whole, render, region.Left, region.Top, region.Width, region.Height, token);
        }
    }

    /// <summary>Compares exact regional bytes with cropped golden-qualified pixels and transparent out-of-image padding.</summary>
    /// <param name="whole">The independently qualified whole-image reference.</param>
    /// <param name="render">The real selected-level regional producer.</param>
    /// <param name="left">The requested source-space left edge.</param>
    /// <param name="top">The requested source-space top edge.</param>
    /// <param name="width">The full requested pixel width and destination stride.</param>
    /// <param name="height">The full requested pixel height.</param>
    /// <param name="token">The original render token.</param>
    /// <returns>The caller-owned guarded buffer, available for an ownership-mutation check.</returns>
    private static byte[] AssertRegion(Image<Rgba32> whole,
        Action<int, int, int, int, Memory<byte>, CancellationToken> render,
        int left, int top, int width, int height, CancellationToken token)
    {
        var bytes = checked(width * height * 4);
        var destination = Enumerable.Repeat((byte)0xA5, bytes + 16).ToArray();
        var expected = ExpectedRegion(whole, left, top, width, height, token);

        render(left, top, width, height, destination.AsMemory(8, bytes), token);

        Assert.True(expected.AsSpan().SequenceEqual(destination.AsSpan(8, bytes)),
            $"Region ({left},{top},{width},{height}) differs from golden-qualified pixels or transparent padding.");
        Assert.All(destination.Take(8), value => Assert.Equal((byte)0xA5, value));
        Assert.All(destination.Skip(bytes + 8), value => Assert.Equal((byte)0xA5, value));
        return destination;
    }

    /// <summary>Copies only requested golden-qualified reference rows and leaves out-of-image padding transparent.</summary>
    /// <param name="whole">The original whole-image reference.</param>
    /// <param name="left">The nonnegative requested source-space left edge.</param>
    /// <param name="top">The nonnegative requested source-space top edge.</param>
    /// <param name="width">The full requested width and destination stride.</param>
    /// <param name="height">The full requested height.</param>
    /// <param name="token">Cancels reference copying between rows.</param>
    /// <returns>Expected packed RGBA bytes used only by the test oracle.</returns>
    private static byte[] ExpectedRegion(Image<Rgba32> whole, int left, int top, int width, int height,
        CancellationToken token)
    {
        var expected = new byte[checked(width * height * 4)];
        if (left < whole.Width && top < whole.Height)
        {
            var copyPixels = Math.Min(width, whole.Width - left);
            var copyRows = Math.Min(height, whole.Height - top);
            whole.ProcessPixelRows(accessor =>
            {
                for (var row = 0; row < copyRows; row++)
                {
                    token.ThrowIfCancellationRequested();
                    MemoryMarshal.AsBytes(accessor.GetRowSpan(top + row).Slice(left, copyPixels))
                        .CopyTo(expected.AsSpan(row * width * 4, copyPixels * 4));
                }
            });
        }
        return expected;
    }

    /// <summary>Hashes existing whole-image row bytes incrementally without allocating another full RGBA image.</summary>
    /// <param name="image">The original whole-image render whose independent golden is retained.</param>
    /// <param name="token">Cancels between image rows.</param>
    /// <returns>The lowercase SHA256 of row-major RGBA bytes.</returns>
    private static string HashImage(Image<Rgba32> image, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        image.ProcessPixelRows(accessor =>
        {
            for (var row = 0; row < accessor.Height; row++)
            {
                token.ThrowIfCancellationRequested();
                hash.AppendData(MemoryMarshal.AsBytes(accessor.GetRowSpan(row)));
            }
        });
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>Reads one existing named cartridge through the established fixture resolver without copying it to disk.</summary>
    /// <param name="build">The existing game-specific build label.</param>
    /// <param name="expectedBytes">The exact original cartridge extent.</param>
    /// <param name="token">The original asynchronous read token.</param>
    /// <returns>A caller-owned bounded ROM copy used to create the immutable catalog.</returns>
    private async Task<byte[]> LoadRomAsync(string build, long expectedBytes, CancellationToken token)
    {
        var path = paths.FindGbcRom(build);
        Assert.SkipWhen(path is null, "Existing named GBC cartridge unavailable.");
        Assert.Equal(expectedBytes, new FileInfo(path).Length);
        return await File.ReadAllBytesAsync(path, token);
    }

    /// <summary>Reads one existing level's independently saved raster hash without regenerating or changing the golden.</summary>
    /// <param name="fileName">The original catalog golden filename.</param>
    /// <param name="arrayName">The original level-array property.</param>
    /// <param name="index">The one selected existing level.</param>
    /// <param name="hashName">The original row-major RGBA hash property.</param>
    /// <returns>The retained independent expected hash.</returns>
    private string GoldenHash(string fileName, string arrayName, int index, string hashName)
    {
        var directory = paths.GoldenFilesDir;
        Assert.SkipWhen(directory is null, "Existing GBC golden directory unavailable.");
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, fileName)));
        var hash = document.RootElement.GetProperty(arrayName)[index].GetProperty(hashName).GetString();
        Assert.NotNull(hash);
        return hash;
    }
}
