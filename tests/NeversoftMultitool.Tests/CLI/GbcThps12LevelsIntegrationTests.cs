using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Rendering.Level2d;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcThps12LevelsIntegrationTests(TestPaths paths)
{
    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 7)]
    public void CliAndTwoDimensionalSourcesMatchEveryIndependentScrollingRaster(int title, int count)
    {
        WithSource(title, (root, input, rom) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcLevelsCommand.Execute(input, output));
            using var manifest =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-levels-manifest.json")));
            using var golden =
                JsonDocument.Parse(
                    File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, $"GbcThps{title}Levels.json")));
            var expected = golden.RootElement.GetProperty(title == 1 ? "levels" : "stages");
            var rasters = manifest.RootElement.GetProperty("rasters");
            Assert.Equal(count, rasters.GetArrayLength());
            Assert.Equal(count, manifest.RootElement.GetProperty("catalog").GetProperty("levels").GetArrayLength());
            Assert.Equal(Hash(rom), manifest.RootElement.GetProperty("sourceSha256").GetString());
            Assert.Equal(title == 1 ? "thps-gbc" : "thps2-gbc",
                manifest.RootElement.GetProperty("titleId").GetString());
            var sources = GbcLevel2DSource.LoadLevels(rom);
            Assert.Equal(count, sources.Count);
            foreach (var raster in rasters.EnumerateArray())
            {
                var index = raster.GetProperty("levelIndex").GetInt32();
                var reference = expected[index];
                var expectedHash = reference.GetProperty("rgbaSha256").GetString();
                using var image = Image.Load<Rgba32>(Path.Combine(output, raster.GetProperty("path").GetString()!));
                var rgba = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(rgba);
                Assert.Equal(reference.GetProperty("width").GetInt32(), image.Width);
                Assert.Equal(reference.GetProperty("height").GetInt32(), image.Height);
                Assert.Equal(expectedHash, Hash(rgba));
                Assert.Equal(expectedHash, raster.GetProperty("rgbaSha256").GetString());
                Assert.Equal("initialBackground", raster.GetProperty("kind").GetString());
                var source = sources[index];
                Assert.Equal($"THPS{title}", source.TitleLabel);
                Assert.Equal([Level2dLayer.Art], source.Layers);
                Assert.Null(source.Render(Level2dLayer.CollisionDiagnostic));
                Assert.Equal(expectedHash, Hash(source.Render(Level2dLayer.Art)!.Value.Rgba));
            }

            var artifacts = manifest.RootElement.GetProperty("artifacts");
            Assert.Equal(artifacts.GetArrayLength() + 1,
                Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            foreach (var artifact in artifacts.EnumerateArray())
            {
                var bytes = File.ReadAllBytes(Path.Combine(output, artifact.GetProperty("path").GetString()!));
                Assert.Equal(artifact.GetProperty("bytes").GetInt32(), bytes.Length);
                Assert.Equal(artifact.GetProperty("sha256").GetString(), Hash(bytes));
            }

            Assert.Equal(rom, File.ReadAllBytes(input));
        });
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 7)]
    public void CompletePlanProtectsFinalDestinationAndAdjacentOriginalBeforeAnyPublication(int title, int count)
    {
        WithSource(title, (root, input, rom) =>
        {
            var output = Path.Combine(root, "export");
            Directory.CreateDirectory(Path.Combine(output, $"level_{count - 1:D2}", "background.png"));
            Assert.Equal(1, GbcLevelsCommand.Execute(input, output));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            var adjacent = Path.Combine(root, "gbc-levels-manifest.json");
            File.WriteAllBytes(adjacent, [2, 7, 1, 8]);
            Assert.Equal(1, GbcLevelsCommand.Execute(input, root));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(new byte[] { 2, 7, 1, 8 }, File.ReadAllBytes(adjacent));
            Assert.Equal(rom, File.ReadAllBytes(input));
        });
    }

    private void WithSource(int title, Action<string, string, byte[]> action)
    {
        var sample = paths.FindSampleFile($"Tony Hawk's Pro Skater{(title == 1 ? "" : " 2")} (GBC - Variants)",
            "game.gbc");
        Assert.SkipWhen(sample == null, $"THPS{title} GBC cartridge not available");
        var rom = File.ReadAllBytes(sample!);
        var parent = Path.GetFullPath(Path.Combine(paths.SampleBuildsDir!, "..", "..", "TestOutput"));
        var root = Path.Combine(parent, "gbc-scrolling-cli-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "source.gbc");
            File.WriteAllBytes(input, rom);
            action(root, input, rom);
        }
        finally
        {
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(root)), parent,
                    StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(root).StartsWith("gbc-scrolling-cli-test-", StringComparison.Ordinal)
                || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0
                || Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                    .Any(directory => (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidOperationException("Unexpected GBC scrolling test cleanup path");
            Directory.Delete(root, true);
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}