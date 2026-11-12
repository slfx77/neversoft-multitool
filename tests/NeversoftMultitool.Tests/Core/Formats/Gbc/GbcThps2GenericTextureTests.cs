using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps2GenericTextureTests(TestPaths paths)
{
    [Fact]
    public void AppendedMenuAndDefaultHudPreviewsKeepIndependentPixelsAndExplicitGeometry()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)");
        Assert.SkipWhen(path == null, "THPS2 GBC cartridge not available");
        var rom = File.ReadAllBytes(path);
        var catalog = GbcTextureCatalog.Load(rom, TestContext.Current.CancellationToken);
        Assert.NotNull(catalog.Thps2GenericSprites);
        Assert.Equal(5399, catalog.Entries.Count);
        Assert.Equal(5362, catalog.SpriteFrameCount);
        Assert.Equal(37, catalog.BitmapCount);
        Assert.Equal(catalog.FormatLabel, GbcTextureCatalog.Describe(rom));
        Assert.All(catalog.Entries.Take(37), entry => Assert.Equal("bitmap", entry.Kind));
        Assert.All(catalog.Entries.Skip(37).Take(5275), entry => Assert.Equal("source-bound-sprite", entry.SourceKind));
        using var fixture = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps2GenericSprites.json")));
        var frames = fixture.RootElement.GetProperty("frames").EnumerateArray()
            .ToDictionary(frame => frame.GetProperty("frameIndex").GetInt32());
        var rasters = fixture.RootElement.GetProperty("rasters").EnumerateArray().ToArray();
        int[] menuFrames = [3, 4, 6, 7, 8];
        int[] hudFrames = [0, 1, 9, 10, 11];
        var empty = 0;
        long pixels = 0;
        // The immutable catalog must keep its source snapshot after the caller's buffer changes.
        Array.Clear(rom);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        for (var ordinal = 0; ordinal < 70; ordinal++)
        {
            var menu = ordinal < 5;
            var character = menu ? 0 : (ordinal - 5) / 5;
            var frameIndex = menu ? menuFrames[ordinal] : hudFrames[(ordinal - 5) % 5];
            var entry = catalog.Entries[5312 + ordinal];
            var frame = frames[frameIndex];
            var isEmpty = frame.GetProperty("isEmpty").GetBoolean();
            var raster = Assert.Single(rasters.Where(row => row.GetProperty("frameIndex").GetInt32() == frameIndex
                && (menu ? row.GetProperty("character").ValueKind == JsonValueKind.Null
                    : row.GetProperty("character").ValueKind == JsonValueKind.Number
                      && row.GetProperty("character").GetInt32() == character
                      && row.GetProperty("clothing").GetInt32() == 0)));
            Assert.Equal(5312 + ordinal, entry.Index);
            Assert.Equal("sprite", entry.Kind);
            Assert.Equal(frameIndex, entry.FrameIndex);
            Assert.Equal(frameIndex, entry.SourceFrameIndex);
            Assert.Equal(menu ? 52 : 53 + character, entry.ContextIndex);
            Assert.Equal(menu ? (int?)null : 0, entry.ClothingIndex);
            Assert.Equal(menu ? $"sprites/generic/menu/frame_{frameIndex:D3}"
                : $"sprites/generic/hud/character_{character:D2}/clothing_0/frame_{frameIndex:D3}", entry.Name);
            Assert.Equal(entry.Name + ".png", entry.RelativePngPath);
            Assert.Null(entry.BitmapIndex);
            Assert.Null(entry.SourceMapIndex);
            Assert.Null(entry.FontSheetIndex);
            Assert.Null(entry.PaletteStyleIndex);
            if (isEmpty)
            {
                empty++;
                Assert.Equal("source-bound-empty-generic-sprite", entry.SourceKind);
                Assert.Null(entry.MinimumOamOffsetX);
                Assert.Null(entry.MinimumOamOffsetY);
                Assert.Null(entry.PixelOriginOffsetX);
                Assert.Null(entry.PixelOriginOffsetY);
                Assert.Null(entry.ObjectAnchorX);
                Assert.Null(entry.ObjectAnchorY);
                Assert.Contains("Empty source geometry", entry.CoordinatePolicy);
                Assert.Contains("artificial transparent 1x1", entry.CoordinatePolicy);
                Assert.Equal(0, frame.GetProperty("sourceBounds").GetProperty("width").GetInt32());
                Assert.Equal(0, frame.GetProperty("sourceBounds").GetProperty("height").GetInt32());
            }
            else
            {
                var bounds = frame.GetProperty("sourceBounds");
                var left = bounds.GetProperty("left").GetInt32();
                var top = bounds.GetProperty("top").GetInt32();
                Assert.Equal("source-bound-generic-sprite", entry.SourceKind);
                Assert.Equal(left, entry.MinimumOamOffsetX);
                Assert.Equal(top, entry.MinimumOamOffsetY);
                Assert.Equal(left - 8, entry.PixelOriginOffsetX);
                Assert.Equal(top - 16, entry.PixelOriginOffsetY);
                Assert.Equal(8 - left, entry.ObjectAnchorX);
                Assert.Equal(16 - top, entry.ObjectAnchorY);
                Assert.Equal(frame.GetProperty("sourceAnchor").GetProperty("x").GetInt32() + 8, entry.ObjectAnchorX);
                Assert.Equal(frame.GetProperty("sourceAnchor").GetProperty("y").GetInt32() + 16, entry.ObjectAnchorY);
                Assert.Contains("original OAM object anchor", entry.CoordinatePolicy);
            }

            using var image = GbcRasterOracle.Image(catalog.Render(entry.Index, TestContext.Current.CancellationToken));
            Assert.Equal(raster.GetProperty("width").GetInt32(), image.Width);
            Assert.Equal(raster.GetProperty("height").GetInt32(), image.Height);
            Assert.Equal(entry.Width, image.Width);
            Assert.Equal(entry.Height, image.Height);
            var rgba = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(rgba);
            Assert.Equal(raster.GetProperty("rgbaSha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(rgba)));
            if (isEmpty) Assert.Equal(new byte[4], rgba);
            pixels += (long)image.Width * image.Height;
            Assert.Throws<OperationCanceledException>(() => catalog.Render(entry.Index, cancelled.Token));
        }

        Assert.Equal(13, empty);
        Assert.Equal(18189, pixels);
    }
}
