using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcBitmapCatalogTests(TestPaths paths)
{
    [Fact]
    public void Thps1SelectionsKeepNativeMapIndicesAndRectangleOrigins()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater (2000-3, GBC - Final)");
        Assert.SkipWhen(path == null, "THPS1 GBC cartridge not available");
        var rom = File.ReadAllBytes(path);
        var catalog = GbcBitmapCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden =
            JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "GbcThps1Screens.json")));
        var expected = golden.RootElement.GetProperty("screens").EnumerateArray()
            .ToDictionary(screen => screen.GetProperty("mapIndex").GetInt32());
        Assert.Equal(expected.Count + 3, catalog.Entries.Count);
        Assert.NotNull(catalog.Thps1);
        Assert.Null(catalog.Thps3);
        var probe = FormatProbe.ProbeTexture(path);
        Assert.Equal(FormatProbe.FormatSupport.PartiallySupported, probe.Support);
        // Texture probing intentionally includes verified sprites; this test
        // still checks every bitmap-only catalog image against its old golden.
        Assert.Equal(GbcTextureCatalog.Describe(rom), probe.FormatName);
        foreach (var entry in catalog.Entries.Where(entry => entry.SourceKind == "static-map"))
        {
            var map = catalog.Thps1.Maps[entry.SourceIndex];
            Assert.Equal(map.XTiles, entry.TilemapX);
            Assert.Equal(map.YTiles, entry.TilemapY);
            using var image = GbcRasterOracle.Image(catalog.Render(entry.Index, TestContext.Current.CancellationToken));
            Assert.Equal(entry.Width, image.Width);
            Assert.Equal(entry.Height, image.Height);
            var rgba = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(rgba);
            Assert.Equal(expected[entry.SourceIndex].GetProperty("rgbaSha256").GetString(),
                Convert.ToHexStringLower(SHA256.HashData(rgba)));
        }

        Assert.DoesNotContain(catalog.Entries, entry => entry.SourceKind == "static-map" && entry.SourceIndex == 2);
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.Render(catalog.Entries.Count, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Thps1ScrollingBackgroundsKeepNativeMapIdsAndAppendAfterExistingImageIndices()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater (2000-3, GBC - Final)");
        Assert.SkipWhen(path is null, "THPS1 GBC cartridge not available");
        var textures = GbcTextureCatalog.Load(File.ReadAllBytes(path), TestContext.Current.CancellationToken);
        using var golden = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps1ExtraScrolling.json")));
        var bitmaps = textures.Bitmaps;
        var added = bitmaps.Entries.Where(entry => entry.SourceKind == "extra-scrolling").ToArray();
        Assert.Equal(new[] { 52, 53, 54 }, added.Select(entry => entry.Index));
        Assert.Equal(new[] { 6, 7, 8 }, added.Select(entry => entry.SourceIndex));
        Assert.All(textures.Entries.Skip(52).Take(386), entry => Assert.Equal("sprite", entry.Kind));
        foreach (var bitmap in added)
        {
            var index = bitmap.Index - 52;
            var texture = textures.Entries[438 + index];
            Assert.Equal(bitmap.Index, texture.BitmapIndex);
            Assert.Equal(bitmap.SourceIndex, texture.SourceMapIndex);
            Assert.Equal("extra-scrolling", texture.SourceKind);
            using var direct = GbcRasterOracle.Image(bitmaps.Render(bitmap.Index, TestContext.Current.CancellationToken));
            using var combined = GbcRasterOracle.Image(textures.Render(texture.Index, TestContext.Current.CancellationToken));
            var rgba = new byte[512 * 512 * 4];
            var actual = new byte[rgba.Length];
            direct.CopyPixelDataTo(rgba);
            combined.CopyPixelDataTo(actual);
            Assert.Equal(rgba, actual);
            Assert.Equal(golden.RootElement.GetProperty("contexts")[index].GetProperty("rgbaSha256").GetString(),
                Convert.ToHexStringLower(SHA256.HashData(rgba)));
        }
    }

    [Fact]
    public void Thps2SelectionsRenderIndependentOrdinaryLayersAndPreserveNativeOrigins()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)");
        Assert.SkipWhen(path == null, "THPS2 GBC cartridge not available");
        var catalog = GbcBitmapCatalog.Load(File.ReadAllBytes(path), TestContext.Current.CancellationToken);
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps2Screens.json")));
        var expected = golden.RootElement.GetProperty("screens").EnumerateArray()
            .ToDictionary(screen => screen.GetProperty("mapIndex").GetInt32());
        Assert.Equal(expected.Count + 1, catalog.Entries.Count);
        Assert.NotNull(catalog.Thps2);
        Assert.Null(catalog.Thps1);
        Assert.Null(catalog.Thps3);
        Assert.Equal("thps2-gbc", catalog.TitleId);
        foreach (var entry in catalog.Entries.Where(entry => entry.SourceKind == "static-map"))
        {
            var map = catalog.Thps2.Maps[entry.SourceIndex];
            Assert.Equal(map.XTiles, entry.TilemapX);
            Assert.Equal(map.YTiles, entry.TilemapY);
            using var image = GbcRasterOracle.Image(catalog.Render(entry.Index, TestContext.Current.CancellationToken));
            var rgba = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(rgba);
            Assert.Equal(expected[entry.SourceIndex].GetProperty("rgbaSha256").GetString(),
                Convert.ToHexStringLower(SHA256.HashData(rgba)));
            Assert.Equal(entry.Width, image.Width);
            Assert.Equal(entry.Height, image.Height);
        }

        Assert.DoesNotContain(catalog.Entries, entry => entry.SourceIndex == 1);
        var highColor = Assert.Single(catalog.Entries, entry => entry.SourceKind == "high-color");
        Assert.Equal(0, highColor.SourceIndex);
        Assert.Equal("highcolor_title", highColor.Name);
        using var highImage = GbcRasterOracle.Image(catalog.Render(highColor.Index, TestContext.Current.CancellationToken));
        var highRgba = new byte[highImage.Width * highImage.Height * 4];
        highImage.CopyPixelDataTo(highRgba);
        // Independent source/native framebuffer hash, recorded before Core promotion.
        Assert.Equal("d39db4fdd86c2c6b762c5758b74e7be7550088339a5d465fd0af25f4c0d0d11a",
            Convert.ToHexStringLower(SHA256.HashData(highRgba)));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.Render(catalog.Entries.Count, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void UnknownIdentityAndCancellationCannotConstructImages()
    {
        Assert.False(GbcBitmapCatalog.IsSupported([]));
        Assert.Throws<InvalidDataException>(() => GbcBitmapCatalog.Load([], TestContext.Current.CancellationToken));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => GbcBitmapCatalog.Load([], cancellation.Token));
    }
}
