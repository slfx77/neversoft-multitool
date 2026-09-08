using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcLevelsCommandTests(TestPaths paths)
{
    [Fact]
    public void ExportsEveryInitialBackgroundAndNativeSourceWithIndependentGoldenHashes()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcLevelsCommand.Execute(input, output));
            Assert.Equal(228, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            using var manifest =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-levels-manifest.json")));
            using var golden =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3Levels.json")));
            var record = manifest.RootElement;
            Assert.Equal(GbcThps3LevelCatalog.SupportedSha256, record.GetProperty("sourceSha256").GetString());
            Assert.Equal(9, record.GetProperty("levels").GetArrayLength());
            Assert.Equal(18, record.GetProperty("rasters").GetArrayLength());
            Assert.Equal(227, record.GetProperty("artifacts").GetArrayLength());
            Assert.Contains("initial", record.GetProperty("scope").GetString());
            Assert.Contains("not a collision simulation", record.GetProperty("collisionPolicy").GetString());
            foreach (var artifact in record.GetProperty("artifacts").EnumerateArray())
            {
                var bytes = File.ReadAllBytes(Path.Combine(output, artifact.GetProperty("path").GetString()!));
                Assert.Equal(artifact.GetProperty("bytes").GetInt32(), bytes.Length);
                Assert.Equal(artifact.GetProperty("sha256").GetString(), Hash(bytes));
            }

            foreach (var raster in record.GetProperty("rasters").EnumerateArray())
            {
                var expected = golden.RootElement.GetProperty("levels")[raster.GetProperty("levelIndex").GetInt32()];
                var collision = raster.GetProperty("kind").GetString() == "nativeCollisionDiagnostic";
                var relative = raster.GetProperty("path").GetString()!;
                Assert.EndsWith(collision ? "collision-diagnostic.png" : "background.png", relative);
                var bytes = File.ReadAllBytes(Path.Combine(output, relative));
                using var image = Image.Load<Rgba32>(bytes);
                var rgba = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(rgba);
                Assert.Equal(
                    expected.GetProperty(collision ? "diagnosticRgbaSha256" : "backgroundRgbaSha256").GetString(),
                    Hash(rgba));
                Assert.Equal(raster.GetProperty("rgbaSha256").GetString(), Hash(rgba));
                Assert.Equal(raster.GetProperty("pngSha256").GetString(), Hash(bytes));
                Assert.Equal(expected.GetProperty("pixelWidth").GetInt32(), image.Width);
                Assert.Equal(expected.GetProperty("pixelHeight").GetInt32(), image.Height);
            }

            foreach (var level in record.GetProperty("levels").EnumerateArray())
            {
                var index = level.GetProperty("index").GetInt32();
                var expected = golden.RootElement.GetProperty("levels")[index];
                var folder = Path.Combine(output, $"level_{index:D2}");
                Assert.Equal(expected.GetProperty("visualMapSha256").GetString(),
                    Hash(File.ReadAllBytes(Path.Combine(folder, "visual-map-u16le.bin"))));
                Assert.Equal(expected.GetProperty("collisionMapSha256").GetString(),
                    Hash(File.ReadAllBytes(Path.Combine(folder, "collision-map-u8.bin"))));
                Assert.Equal(expected.GetProperty("visualDictionary").GetProperty("sha256").GetString(),
                    Hash(File.ReadAllBytes(Path.Combine(folder, "visual-dictionary-prefix.bin"))));
                Assert.Equal(expected.GetProperty("collisionDictionary").GetProperty("sha256").GetString(),
                    Hash(File.ReadAllBytes(Path.Combine(folder, "collision-dictionary-prefix.bin"))));
                Assert.Equal(expected.GetProperty("descriptorHex").GetString(),
                    Convert.ToHexStringLower(File.ReadAllBytes(Path.Combine(folder, "descriptor.bin"))));
                var setup = level.GetProperty("setup");
                Assert.Equal(
                    original.AsSpan(setup.GetProperty("romOffset").GetInt32(), setup.GetProperty("bytes").GetInt32())
                        .ToArray(),
                    File.ReadAllBytes(Path.Combine(folder, "setup.bin")));
                foreach (var stream in level.GetProperty("streams").EnumerateArray())
                {
                    var slot = stream.GetProperty("slot").GetInt32();
                    var reference = expected.GetProperty("streams")[slot];
                    Assert.Equal(reference.GetProperty("sha256").GetString(),
                        Hash(File.ReadAllBytes(Path.Combine(folder, $"stream_{slot}.stored.bin"))));
                    Assert.Equal(reference.GetProperty("decodedSha256").GetString(),
                        Hash(File.ReadAllBytes(Path.Combine(folder, $"stream_{slot}.decoded.bin"))));
                }
            }

            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void LastDestinationConflictPreventsAllEarlierPublication()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Directory.CreateDirectory(Path.Combine(output, "gbc-levels-manifest.json"));
            Assert.Equal(1, GbcLevelsCommand.Execute(input, output));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void AdjacentOriginalAtManifestPathIsProtectedBeforePublication()
    {
        WithSource((root, input, original) =>
        {
            var adjacent = Path.Combine(root, "gbc-levels-manifest.json");
            File.WriteAllBytes(adjacent, [2, 7, 1, 8]);
            Assert.Equal(1, GbcLevelsCommand.Execute(input, root));
            Assert.Equal(new byte[] { 2, 7, 1, 8 }, File.ReadAllBytes(adjacent));
            Assert.Equal(original, File.ReadAllBytes(input));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
        });
    }

    [Fact]
    public void UnknownCartridgeCreatesNoExport()
    {
        WithSource((root, input, original) =>
        {
            original[^1] ^= 1;
            File.WriteAllBytes(input, original);
            var output = Path.Combine(root, "export");
            Assert.Equal(1, GbcLevelsCommand.Execute(input, output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void CancellationPrecedesInputAccess()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            GbcLevelsCommand.Execute("absent.gbc", null, cancellation.Token));
    }

    private void WithSource(Action<string, string, byte[]> action)
    {
        var source = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(source == null, "THPS3 GBC cartridge not available");
        var original = File.ReadAllBytes(source!);
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-levels-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "source.gbc");
            File.WriteAllBytes(input, original);
            action(root, input, original);
        }
        finally
        {
            var full = Path.GetFullPath(root);
            if (!string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(full).StartsWith("gbc-levels-test-", StringComparison.Ordinal)
                || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0
                || Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories)
                    .Any(directory => (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidOperationException("Unexpected GBC level test cleanup path");
            Directory.Delete(full, true);
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}