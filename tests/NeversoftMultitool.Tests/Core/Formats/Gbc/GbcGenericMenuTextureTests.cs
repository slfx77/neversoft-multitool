using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcGenericMenuTextureTests(TestPaths paths)
{
    [Theory]
    [InlineData(1, 445, 1, 256)]
    [InlineData(2, 5384, 15, 13824)]
    public void NewTemplateAndMenuEntriesRetainSourceContextsGeometryAndIndependentPixels(
        int title, int start, int count, int expectedPixels)
    {
        var game = title == 1 ? "Tony Hawk's Pro Skater (2000-3, GBC - Final)" : "Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)";
        var path = paths.FindGbcRom(game);
        Assert.SkipWhen(path == null, $"THPS{title} GBC cartridge not available");
        var catalog = GbcTextureCatalog.Load(File.ReadAllBytes(path), TestContext.Current.CancellationToken);
        using var golden = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!,
            title == 1 ? "GbcThps1Template2Sprites.json" : "GbcThps2Kind1Menus.json")));
        var frames = golden.RootElement.GetProperty(title == 1 ? "frames" : "records").EnumerateArray().ToArray();
        var rasters = golden.RootElement.GetProperty("rasters").EnumerateArray().ToDictionary(row => row.GetProperty("frameIndex").GetInt32());
        Assert.Equal(start + count, catalog.Entries.Count);
        Assert.Equal(title == 1 ? 391 : 5362, catalog.SpriteFrameCount);
        Assert.Equal(title == 1 ? 55 : 37, catalog.BitmapCount);
        if (title == 1)
        {
            Assert.NotNull(catalog.Thps1Template2Sprites);
            Assert.Null(catalog.Thps2Kind1Menus);
            Assert.Equal(new int?[] { 7, 8, 9, 10 }, catalog.Entries.Skip(441).Take(4).Select(entry => entry.SourceFrameIndex));
            Assert.Equal(new int?[] { 6, 7, 8 }, catalog.Entries.Skip(438).Take(3).Select(entry => entry.SourceMapIndex));
        }
        else
        {
            Assert.NotNull(catalog.Thps2Kind1Menus);
            Assert.Null(catalog.Thps1Template2Sprites);
            Assert.Equal(new int?[] { 40, 39 }, catalog.Entries.Skip(5382).Take(2).Select(entry => entry.SourceFrameIndex));
            Assert.Equal(13, catalog.Entries.Count(entry => entry.SourceKind == "source-bound-empty-generic-sprite"));
        }
        var pixels = 0;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        for (var ordinal = 0; ordinal < count; ordinal++)
        {
            var frame = frames[ordinal];
            var index = frame.GetProperty("frameIndex").GetInt32();
            var options = title == 2 && index < 38;
            var entry = catalog.Entries[start + ordinal];
            var bounds = frame.GetProperty("sourceBounds");
            var left = bounds.GetProperty("left").GetInt32();
            var top = bounds.GetProperty("top").GetInt32();
            Assert.Equal(index, entry.FrameIndex);
            Assert.Equal(index, entry.SourceFrameIndex);
            Assert.Equal(title == 1 ? 8 : options ? 67 : 68, entry.ContextIndex);
            Assert.Null(entry.ClothingIndex);
            Assert.Null(entry.BitmapIndex);
            Assert.Null(entry.SourceMapIndex);
            Assert.Equal(title == 1 ? "source-bound-group0-sprite" : "source-bound-kind1-menu", entry.SourceKind);
            Assert.Equal(title == 1 ? "sprites/generic/group_0/template_02/frame_006"
                : $"sprites/generic/group_1/{(options ? "options" : "progress")}/frame_{index:D3}", entry.Name);
            Assert.Equal(left, entry.MinimumOamOffsetX);
            Assert.Equal(top, entry.MinimumOamOffsetY);
            Assert.Equal(left - 8, entry.PixelOriginOffsetX);
            Assert.Equal(top - 16, entry.PixelOriginOffsetY);
            Assert.Equal(8 - left, entry.ObjectAnchorX);
            Assert.Equal(16 - top, entry.ObjectAnchorY);
            Assert.Contains("original OAM object anchor", entry.CoordinatePolicy);
            using var image = GbcRasterOracle.Image(catalog.Render(entry.Index, TestContext.Current.CancellationToken));
            Assert.Equal(entry.Width, image.Width);
            Assert.Equal(entry.Height, image.Height);
            Assert.Equal(bounds.GetProperty("width").GetInt32(), image.Width);
            Assert.Equal(bounds.GetProperty("height").GetInt32(), image.Height);
            var rgba = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(rgba);
            Assert.Equal(rasters[index].GetProperty("rgbaSha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(rgba)));
            pixels += image.Width * image.Height;
            Assert.Throws<OperationCanceledException>(() => catalog.Render(entry.Index, cancelled.Token));
        }
        Assert.Equal(expectedPixels, pixels);
    }
}
