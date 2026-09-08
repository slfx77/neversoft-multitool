using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Rendering.Level2d;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Rendering.Level2d;

public sealed class GbcLevel2dSourceTests(TestPaths paths)
{
    [Fact]
    public void EverySourceBoundRowMatchesIndependentBackgroundAndDiagnosticPixels()
    {
        var levels = GbcLevel2dSource.LoadLevels(LoadRom());
        using var golden = LoadGolden();
        Assert.Equal(9, levels.Count);
        Assert.Equal(9, levels.Select(level => level.EntryName).Distinct().Count());
        foreach (var level in levels)
        {
            var expected = golden.RootElement.GetProperty("levels")[level.LevelIndex];
            Assert.Equal(expected.GetProperty("name").GetString(), level.DisplayName);
            Assert.True(Level2dViewPolicy.DefaultsToTwoDimensional(level.EntryName));
            Assert.Equal([Level2dLayer.Art, Level2dLayer.CollisionDiagnostic], level.Layers);
            foreach (var layer in level.Layers)
            {
                var rendered = level.Render(layer);
                Assert.NotNull(rendered);
                CheckPixels(expected, layer, rendered.Value);
            }

            Assert.Null(level.Render(Level2dLayer.CollisionHeightfield));
            Assert.Null(level.Render(Level2dLayer.CollisionOverArt));
        }

        Assert.Equal("Collision diagnostic", Level2dViewPolicy.LayerLabel(Level2dLayer.CollisionDiagnostic));
        Assert.Equal("_collision-diagnostic", Level2dViewPolicy.LayerStemSuffix(Level2dLayer.CollisionDiagnostic));
        Assert.False(GbcLevel2dSource.Supports("game.gbc"));
        var facts = default(MeshLevelFacts) with { IsGbcLevel = true };
        Assert.True(MeshScanSlicing.Includes(MeshScanSlice.Levels, facts));
        Assert.False(MeshScanSlicing.Includes(MeshScanSlice.Models, facts));
    }

    [Fact]
    public void CartridgeIdentityCancellationAndImmutableSnapshotsGateTheSources()
    {
        var rom = LoadRom();
        var level = GbcLevel2dSource.LoadLevels(rom)[1];
        var baseline = level.Render(Level2dLayer.Art)!.Value;
        var expectedHash = Hash(baseline.Rgba);
        rom[^1] ^= 1;
        Assert.False(GbcLevel2dSource.IsSupported(rom));
        Assert.Throws<InvalidDataException>(() => GbcLevel2dSource.LoadLevels(rom));
        Assert.Throws<InvalidDataException>(() => GbcLevel2dSource.LoadLevels(new byte[48]));
        baseline.Rgba.AsSpan().Fill(255);
        Assert.Equal(expectedHash, Hash(level.Render(Level2dLayer.Art)!.Value.Rgba));
        Assert.Throws<OperationCanceledException>(() =>
            GbcLevel2dSource.LoadLevels(rom, new CancellationToken(true)));
        Assert.Throws<NotSupportedException>(() =>
            ((IList<Level2dLayer>)level.Layers)[0] = Level2dLayer.CollisionOverArt);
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
            var level = GbcLevel2dSource.LoadLevels(rom)[1];
            using var golden = LoadGolden();
            var expected = golden.RootElement.GetProperty("levels")[1];
            foreach (var layer in level.Layers)
            {
                var target = Path.Combine(root, "export",
                    level.DisplayName + Level2dViewPolicy.LayerStemSuffix(layer) + ".png");
                level.WritePng(layer, target, [input]);
                using var image = Image.Load<Rgba32>(target);
                var pixels = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(pixels);
                CheckPixels(expected, layer, new Level2dRender(image.Width, image.Height, pixels));
            }

            Assert.Throws<InvalidDataException>(() => level.WritePng(Level2dLayer.Art, input, [input]));
            Assert.Throws<InvalidDataException>(() => level.WritePng(Level2dLayer.Art, copy, [input]));
            var cancelled = Path.Combine(root, "cancelled", "image.png");
            Assert.Throws<OperationCanceledException>(() =>
                level.WritePng(Level2dLayer.Art, cancelled, [input], new CancellationToken(true)));
            Assert.False(Directory.Exists(Path.GetDirectoryName(cancelled)));
            var invalid = Path.Combine(root, "invalid", "image.png");
            Assert.Throws<ArgumentException>(() => level.WritePng(Level2dLayer.CollisionOverArt, invalid, [input]));
            Assert.False(Directory.Exists(Path.GetDirectoryName(invalid)));
            Assert.Equal(rom, File.ReadAllBytes(input));
            Assert.Equal(rom, File.ReadAllBytes(copy));
        }
        finally
        {
            var full = Path.GetFullPath(root);
            if (!string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(full).StartsWith("gbc-level2d-test-", StringComparison.Ordinal)
                || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0
                || Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories)
                    .Any(directory => (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidOperationException("Unexpected GBC level test cleanup path");
            Directory.Delete(full, true);
        }
    }

    private static void CheckPixels(JsonElement expected, Level2dLayer layer, Level2dRender render)
    {
        Assert.Equal(expected.GetProperty("pixelWidth").GetInt32(), render.Width);
        Assert.Equal(expected.GetProperty("pixelHeight").GetInt32(), render.Height);
        Assert.Equal(expected.GetProperty(layer == Level2dLayer.Art
            ? "backgroundRgbaSha256"
            : "diagnosticRgbaSha256").GetString(), Hash(render.Rgba));
    }

    private JsonDocument LoadGolden()
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3Levels.json")));
    }

    private byte[] LoadRom()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path == null, "THPS3 GBC cartridge not available");
        return File.ReadAllBytes(path!);
    }

    private static string Hash(byte[] data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }
}