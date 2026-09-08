using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3BitmapTextureIntegrationTests(TestPaths paths)
{
    [Fact]
    public void ProbeNamesOnlyTheVerifiedBitmapSubsetAndAcceptsMixedCaseExtension()
    {
        WithSource((root, input, rom) =>
        {
            var probe = FormatProbe.ProbeTexture(input);
            Assert.Equal(FormatProbe.FormatSupport.PartiallySupported, probe.Support);
            Assert.Equal("THPS3 GBC images (12 backgrounds, 3392 sprite frames, 8 font atlases)", probe.FormatName);
            Assert.Contains("other cartridge graphics", probe.UnsupportedReason);
            rom[^1] ^= 1;
            File.WriteAllBytes(input, rom);
            Assert.Equal(FormatProbe.FormatSupport.Unsupported, FormatProbe.ProbeTexture(input).Support);
        });
    }

    [Fact]
    public void Thps2TwoMiBCartridgeIsRecognizedAsItsVerifiedSubset()
    {
        var input = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(input == null, "GBC cartridge not available");
        var result = FormatProbe.ProbeTexture(input!);
        Assert.Equal(FormatProbe.FormatSupport.PartiallySupported, result.Support);
        Assert.Equal("THPS2 GBC images (37 backgrounds, 5275 sprite frames)", result.FormatName);
    }

    [Fact]
    public void MissingAndWrongSizedFilesAreRejected()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".gbc");
        var probe = FormatProbe.ProbeTexture(missing);
        Assert.Equal(FormatProbe.FormatSupport.Unsupported, probe.Support);
        Assert.Equal("Failed to read file header", probe.UnsupportedReason);
        WithSource((root, input, _) =>
        {
            using (var file = File.OpenWrite(input)) file.SetLength(1048577);
            Assert.Equal(FormatProbe.FormatSupport.Unsupported, FormatProbe.ProbeTexture(input).Support);
        });
    }

    [Fact]
    public void PngBatchMatchesAllTwelveIndependentImagesAndPreservesOriginal()
    {
        WithSource((root, input, rom) =>
        {
            var catalog = GbcBitmapCatalog.Load(rom);
            var output = GbcBitmapTextureOutput.GetOutputDirectory(root, "nested/game.gbc", true);
            Assert.Equal(12, GbcBitmapTextureOutput.WritePngs(catalog, output, [input]));
            Assert.Equal(12, Directory.GetFiles(output).Length);
            using var golden =
                JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "GbcThps3Bitmaps.json")));
            for (var index = 0; index < 9; index++)
            {
                using var image = Image.Load<Rgba32>(Path.Combine(output, $"screen_{index:D2}.png"));
                var pixels = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(pixels);
                Assert.Equal(golden.RootElement.GetProperty("bitmaps")[index].GetProperty("rgba_sha256").GetString(),
                    Convert.ToHexStringLower(SHA256.HashData(pixels)));
            }

            using var highColor =
                JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "GbcThps3HighColor.json")));
            for (var index = 0; index < 3; index++)
            {
                using var image = Image.Load<Rgba32>(Path.Combine(output, $"highcolor_{index:D2}.png"));
                var pixels = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(pixels);
                Assert.Equal(highColor.RootElement.GetProperty("bitmaps")[index].GetProperty("rgbaSha256").GetString(),
                    Convert.ToHexStringLower(SHA256.HashData(pixels)));
            }

            Assert.Equal(rom, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void FinalConflictAndFinalProtectedSourceRejectTheWholeBatch()
    {
        WithSource((root, input, rom) =>
        {
            var catalog = GbcBitmapCatalog.Load(rom);
            var output = Path.Combine(root, "conflict");
            Directory.CreateDirectory(Path.Combine(output, "highcolor_02.png"));
            Assert.Throws<InvalidDataException>(() => GbcBitmapTextureOutput.WritePngs(catalog, output, [input]));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            var protectedPath = Path.Combine(root, "highcolor_02.png");
            File.WriteAllBytes(protectedPath, [3, 1, 4]);
            Assert.Throws<InvalidDataException>(() =>
                GbcBitmapTextureOutput.WritePngs(catalog, root, [input, protectedPath]));
            Assert.Equal(2, Directory.GetFiles(root).Length);
            Assert.Equal(new byte[] { 3, 1, 4 }, File.ReadAllBytes(protectedPath));
            Assert.Equal(rom, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void OutputPathsPreserveNestedContainersAndRejectTraversal()
    {
        var root = Path.GetFullPath(Path.Combine("TestOutput", "gbc-path-policy"));
        Assert.Equal(Path.Combine(root, "nested", "game.gbc-bitmaps"),
            GbcBitmapTextureOutput.GetOutputDirectory(root, "nested/game.gbc", true));
        Assert.Equal(Path.Combine(root, "game.gbc-bitmaps"),
            GbcBitmapTextureOutput.GetOutputDirectory(root, "nested/game.gbc", false));
        Assert.Equal(Path.Combine(root, "games.jar", "folder", "game.gbc-bitmaps"),
            GbcBitmapTextureOutput.GetOutputDirectory(root, "C:/inputs/games.jar::folder/game.gbc", true));
        Assert.Throws<InvalidDataException>(() =>
            GbcBitmapTextureOutput.GetOutputDirectory(root, "../game.gbc", true));
    }

    [Fact]
    public void CancellationPrecedesAnyOutputDirectoryCreation()
    {
        WithSource((root, input, rom) =>
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            var output = Path.Combine(root, "cancelled");
            Assert.Throws<OperationCanceledException>(() => GbcBitmapTextureOutput.WritePngs(
                GbcBitmapCatalog.Load(rom), output, [input], cancellation.Token));
            Assert.False(Directory.Exists(output));
        });
    }

    private void WithSource(Action<string, string, byte[]> action)
    {
        var source = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(source == null, "THPS3 GBC cartridge not available");
        var rom = File.ReadAllBytes(source!);
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-texture-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "source.GbC");
            File.WriteAllBytes(input, rom);
            action(root, input, rom);
        }
        finally
        {
            var full = Path.GetFullPath(root);
            if (!string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(full).StartsWith("gbc-texture-test-", StringComparison.Ordinal)
                || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0
                || Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories)
                    .Any(directory => (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidOperationException("Unexpected GBC texture test cleanup path");
            Directory.Delete(full, true);
        }
    }
}