using NeversoftMultitool.Tests.Helpers;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Rendering.Level2d;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Rendering.Level2d;

public sealed class GbcLevel2DSourceTests(TestPaths paths)
{
    [Fact]
    public void EverySourceBoundRowMatchesIndependentBackgroundAndDiagnosticPixels()
    {
        var levels = GbcLevel2DSource.LoadLevels(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        Assert.Equal(9, levels.Count);
        Assert.Equal(9, levels.Select(level => level.EntryName).Distinct().Count());
        foreach (var level in levels)
        {
            var expected = golden.RootElement.GetProperty("levels")[level.LevelIndex];
            Assert.Equal(expected.GetProperty("name").GetString(), level.DisplayName);
            Assert.True(Level2DViewPolicy.DefaultsToTwoDimensional(level.EntryName));
            Assert.Equal([Level2DLayer.Art, Level2DLayer.CollisionDiagnostic], level.Layers);
            foreach (var layer in level.Layers)
            {
                var rendered = level.Render(layer);
                Assert.NotNull(rendered);
                CheckPixels(expected, layer, rendered.Value);
            }

            Assert.Null(level.Render(Level2DLayer.CollisionHeightfield));
            Assert.Null(level.Render(Level2DLayer.CollisionOverArt));
        }

        Assert.Equal("Collision diagnostic", Level2DViewPolicy.LayerLabel(Level2DLayer.CollisionDiagnostic));
        Assert.Equal("_collision-diagnostic", Level2DViewPolicy.LayerStemSuffix(Level2DLayer.CollisionDiagnostic));
        Assert.False(GbcLevel2DSource.Supports("game.gbc"));
        var facts = default(MeshLevelFacts) with { IsGbcLevel = true };
        Assert.True(MeshScanSlicing.Includes(MeshScanSlice.Levels, facts));
        Assert.False(MeshScanSlicing.Includes(MeshScanSlice.Models, facts));
    }

    [Fact]
    public void CartridgeIdentityCancellationAndImmutableSnapshotsGateTheSources()
    {
        var rom = LoadRom();
        var level = GbcLevel2DSource.LoadLevels(rom, TestContext.Current.CancellationToken)[1];
        var baseline = level.Render(Level2DLayer.Art)!.Value;
        var expectedHash = Hash(baseline.Rgba);
        rom[^1] ^= 1;
        Assert.False(GbcLevel2DSource.IsSupported(rom));
        Assert.Throws<InvalidDataException>(() => GbcLevel2DSource.LoadLevels(rom, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcLevel2DSource.LoadLevels(new byte[48], TestContext.Current.CancellationToken));
        baseline.Rgba.AsSpan().Fill(255);
        Assert.Equal(expectedHash, Hash(level.Render(Level2DLayer.Art)!.Value.Rgba));
        Assert.Throws<OperationCanceledException>(() =>
            GbcLevel2DSource.LoadLevels(rom, new CancellationToken(true)));
        Assert.Throws<NotSupportedException>(() =>
            ((IList<Level2DLayer>)level.Layers)[0] = Level2DLayer.CollisionOverArt);
    }

    [Fact]
    public void NativeResolutionPngsMatchGoldenAndProtectInputsBeforePublication()
    {
        var rom = LoadRom();
        var parent = Path.GetFullPath(Path.Combine(paths.SampleBuildsDir!, "..", "..", "TestOutput"));
        var root = Path.Combine(parent, "gbc-level2d-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "source.gbc");
            var copy = Path.Combine(root, "same-bytes.png");
            File.WriteAllBytes(input, rom);
            File.WriteAllBytes(copy, rom);
            var level = GbcLevel2DSource.LoadLevels(rom, TestContext.Current.CancellationToken)[1];
            using var golden = LoadGolden();
            var expected = golden.RootElement.GetProperty("levels")[1];
            foreach (var layer in level.Layers)
            {
                var target = Path.Combine(root, "export",
                    level.DisplayName + Level2DViewPolicy.LayerStemSuffix(layer) + ".png");
                level.WritePng(layer, target, [input], TestContext.Current.CancellationToken);
                using var image = Image.Load<Rgba32>(target);
                var pixels = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(pixels);
                CheckPixels(expected, layer, new Level2DRender(image.Width, image.Height, pixels));
            }

            Assert.Throws<InvalidDataException>(() => level.WritePng(Level2DLayer.Art, input, [input], TestContext.Current.CancellationToken));
            Assert.Throws<InvalidDataException>(() => level.WritePng(Level2DLayer.Art, copy, [input], TestContext.Current.CancellationToken));
            var cancelled = Path.Combine(root, "cancelled", "image.png");
            Assert.Throws<OperationCanceledException>(() =>
                level.WritePng(Level2DLayer.Art, cancelled, [input], new CancellationToken(true)));
            Assert.False(Directory.Exists(Path.GetDirectoryName(cancelled)));
            var invalid = Path.Combine(root, "invalid", "image.png");
            Assert.Throws<ArgumentException>(() => level.WritePng(Level2DLayer.CollisionOverArt, invalid, [input], TestContext.Current.CancellationToken));
            Assert.False(Directory.Exists(Path.GetDirectoryName(invalid)));
            Assert.Equal(rom, File.ReadAllBytes(input));
            Assert.Equal(rom, File.ReadAllBytes(copy));
        }
        finally
        {
            TestDirectoryCleanup.Delete(root, parent, "gbc-level2d-test-");
        }
    }

    [Fact]
    public void Thps1DiagnosticExportReturnsThePngSizeInsteadOfTheBackgroundSize()
    {
        var input = paths.FindGbcRom("Tony Hawk's Pro Skater (2000-3, GBC - Final)");
        Assert.SkipWhen(input is null, "THPS1 GBC cartridge not available.");
        var token = TestContext.Current.CancellationToken;
        var level = GbcLevel2DSource.LoadLevels(File.ReadAllBytes(input!), token)[0];
        var parent = Path.GetFullPath(Path.Combine(paths.SampleBuildsDir!, "..", "..", "TestOutput"));
        var root = Path.Combine(parent, "gbc-level2d-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var target = Path.Combine(root, "terrain.png");
            var dimensions = level.WritePngWithDimensions(Level2DLayer.CollisionDiagnostic, target, [input], token);
            using var image = Image.Load<Rgba32>(target);
            Assert.Equal((level.Width / 8, level.Height / 8), dimensions);
            Assert.Equal((image.Width, image.Height), dimensions);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root, parent, "gbc-level2d-test-");
        }
    }

    private static void CheckPixels(JsonElement expected, Level2DLayer layer, Level2DRender render)
    {
        Assert.Equal(expected.GetProperty("pixelWidth").GetInt32(), render.Width);
        Assert.Equal(expected.GetProperty("pixelHeight").GetInt32(), render.Height);
        Assert.Equal(expected.GetProperty(layer == Level2DLayer.Art
            ? "backgroundRgbaSha256"
            : "diagnosticRgbaSha256").GetString(), Hash(render.Rgba));
    }

    private JsonDocument LoadGolden()
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3Levels.json")));
    }

    private byte[] LoadRom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)");
        Assert.SkipWhen(path == null, "THPS3 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private static string Hash(byte[] data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }
}
