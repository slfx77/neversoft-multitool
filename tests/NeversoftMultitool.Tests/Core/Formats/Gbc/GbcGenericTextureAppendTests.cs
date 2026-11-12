using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcGenericTextureAppendTests(TestPaths paths)
{
    [Theory]
    [InlineData(1, 441, 4, 7, 1280)]
    [InlineData(2, 5382, 2, 66, 384)]
    public void AppendedFixedPaletteFamiliesPreserveNativeFramesAndOriginalAnchors(
        int title, int start, int count, int context, int expectedPixels)
    {
        var game = title == 1 ? "Tony Hawk's Pro Skater (2000-3, GBC - Final)" : "Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)";
        var path = paths.FindGbcRom(game);
        Assert.SkipWhen(path == null, $"THPS{title} GBC cartridge not available");
        var rom = File.ReadAllBytes(path);
        var catalog = GbcTextureCatalog.Load(rom, TestContext.Current.CancellationToken);
        var fixtureName = title == 1 ? "GbcThps1GenericSprites.json" : "GbcThps2Kind1Widgets.json";
        using var fixture = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, fixtureName)));
        var frames = fixture.RootElement.GetProperty(title == 1 ? "frames" : "records").EnumerateArray().ToArray();
        var rasters = fixture.RootElement.GetProperty("rasters").EnumerateArray().ToArray();
        int[] expectedFrames = title == 1 ? [7, 8, 9, 10] : [40, 39];
        Assert.Equal(title == 1 ? 446 : 5399, catalog.Entries.Count);
        Assert.Equal(catalog.FormatLabel, GbcTextureCatalog.Describe(rom));
        Assert.Equal(expectedFrames, catalog.Entries.Skip(start).Take(count).Select(entry => entry.FrameIndex!.Value));
        if (title == 1)
        {
            Assert.NotNull(catalog.Thps1GenericSprites);
            Assert.Null(catalog.Thps2Kind1Widgets);
            Assert.Equal(55, catalog.BitmapCount);
            Assert.Equal(391, catalog.SpriteFrameCount);
            Assert.Equal(new int?[] { 6, 7, 8 }, catalog.Entries.Skip(438).Take(3).Select(entry => entry.SourceMapIndex));
            Assert.All(catalog.Entries.Skip(438).Take(3), entry => Assert.Equal("extra-scrolling", entry.SourceKind));
        }
        else
        {
            Assert.NotNull(catalog.Thps2Kind1Widgets);
            Assert.Null(catalog.Thps1GenericSprites);
            Assert.Equal(37, catalog.BitmapCount);
            Assert.Equal(5362, catalog.SpriteFrameCount);
            Assert.Equal(11, catalog.Entries[5381].SourceFrameIndex);
            Assert.Equal(65, catalog.Entries[5381].ContextIndex);
        }

        Array.Clear(rom);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var pixels = 0;
        for (var ordinal = 0; ordinal < count; ordinal++)
        {
            var frameIndex = expectedFrames[ordinal];
            var frame = frames[ordinal];
            var bounds = frame.GetProperty(title == 1 ? "sourceBounds" : "bounds");
            var left = bounds.GetProperty("left").GetInt32();
            var top = bounds.GetProperty("top").GetInt32();
            var entry = catalog.Entries[start + ordinal];
            var raster = Assert.Single(rasters.Where(row => row.GetProperty("frameIndex").GetInt32() == frameIndex));
            Assert.Equal(frameIndex, frame.GetProperty("frameIndex").GetInt32());
            Assert.Equal(start + ordinal, entry.Index);
            Assert.Equal("sprite", entry.Kind);
            Assert.Equal(title == 1 ? "source-bound-group0-sprite" : "source-bound-kind1-widget", entry.SourceKind);
            Assert.Equal(frameIndex, entry.FrameIndex);
            Assert.Equal(frameIndex, entry.SourceFrameIndex);
            Assert.Equal(context, entry.ContextIndex);
            Assert.Null(entry.ClothingIndex);
            Assert.Null(entry.BitmapIndex);
            Assert.Null(entry.SourceMapIndex);
            Assert.Null(entry.FontSheetIndex);
            Assert.Null(entry.PaletteStyleIndex);
            Assert.Equal(title == 1 ? $"sprites/generic/group_0/template_04/frame_{frameIndex:D3}"
                : $"sprites/generic/group_1/frame_{frameIndex:D3}", entry.Name);
            Assert.Equal(entry.Name + ".png", entry.RelativePngPath);
            Assert.Equal(left, entry.MinimumOamOffsetX);
            Assert.Equal(top, entry.MinimumOamOffsetY);
            Assert.Equal(left - 8, entry.PixelOriginOffsetX);
            Assert.Equal(top - 16, entry.PixelOriginOffsetY);
            Assert.Equal(8 - left, entry.ObjectAnchorX);
            Assert.Equal(16 - top, entry.ObjectAnchorY);
            Assert.Contains("original OAM object anchor", entry.CoordinatePolicy);
            using var image = GbcRasterOracle.Image(catalog.Render(entry.Index, TestContext.Current.CancellationToken));
            Assert.Equal(bounds.GetProperty("width").GetInt32(), image.Width);
            Assert.Equal(bounds.GetProperty("height").GetInt32(), image.Height);
            Assert.Equal(entry.Width, image.Width);
            Assert.Equal(entry.Height, image.Height);
            var rgba = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(rgba);
            Assert.Equal(raster.GetProperty("rgbaSha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(rgba)));
            pixels += image.Width * image.Height;
            Assert.Throws<OperationCanceledException>(() => catalog.Render(entry.Index, cancelled.Token));
        }

        Assert.Equal(expectedPixels, pixels);
    }
}
