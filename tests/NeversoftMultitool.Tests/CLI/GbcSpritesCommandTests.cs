using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcSpritesCommandTests(TestPaths paths)
{
    [Fact]
    public void SelectedThps2FrameKeepsEverySourceOwnerAndMatchesIndependentGolden()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcSpritesCommand.Execute(input, output, 1, 0, 2));
            using var manifest =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-sprites-manifest.json")));
            using var golden =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps2Sprites.json")));
            var record = manifest.RootElement;
            Assert.Equal("thps2-gbc", record.GetProperty("titleId").GetString());
            Assert.Equal(GbcThps2SpriteCatalog.SupportedSha256, record.GetProperty("sourceSha256").GetString());
            Assert.Equal(52, record.GetProperty("sourceContextCount").GetInt32());
            Assert.Equal(5275, record.GetProperty("sourceBoundFrameCount").GetInt32());
            Assert.Equal(1, record.GetProperty("selectedRasterCount").GetInt32());
            Assert.Equal(128 * 1024 * 1024, record.GetProperty("maximumOutputBytes").GetInt32());
            Assert.Contains("regardless of selection", record.GetProperty("scope").GetString());
            Assert.Contains("not simulated", record.GetProperty("timelinePolicy").GetString());
            var catalog = record.GetProperty("catalog");
            Assert.Equal(52, catalog.GetProperty("contexts").GetArrayLength());
            Assert.Equal(5275,
                catalog.GetProperty("contexts").EnumerateArray()
                    .Sum(context => context.GetProperty("frames").GetArrayLength()));
            Assert.Equal(34, catalog.GetProperty("artTables").GetArrayLength());
            Assert.Equal(132, catalog.GetProperty("templates").GetArrayLength());
            Assert.Equal(248, catalog.GetProperty("scriptRoots").GetArrayLength());
            Assert.Equal(2191, catalog.GetProperty("scriptCommands").GetArrayLength());
            Assert.Equal(JsonValueKind.Null,
                catalog.GetProperty("templateTables")[0].GetProperty("references")[12].GetProperty("templateAddress")
                    .ValueKind);
            Assert.Equal(56, catalog.GetProperty("contexts")[15].GetProperty("frames").GetArrayLength());
            Assert.Equal(57, catalog.GetProperty("templateTables")[8].GetProperty("references").GetArrayLength());

            var raw = record.GetProperty("rawSources").EnumerateArray().ToArray();
            Assert.Equal(11875, raw.Length); // Independently enumerated ROM/Python source owners.
            Assert.Equal(raw.Length,
                raw.Select(source =>
                        (source.GetProperty("romOffset").GetInt32(), source.GetProperty("bytes").GetInt32())).Distinct()
                    .Count());
            foreach (var source in raw)
            {
                var offset = source.GetProperty("romOffset").GetInt32();
                var length = source.GetProperty("bytes").GetInt32();
                var relative = $"raw/rom_{offset:x6}_{length:x4}.bin";
                Assert.Equal(relative, source.GetProperty("path").GetString());
                var bytes = File.ReadAllBytes(Path.Combine(output, relative));
                Assert.Equal(original.AsSpan(offset, length).ToArray(), bytes);
                Assert.Equal(source.GetProperty("sha256").GetString(), Hash(bytes));
            }

            var artGolden = golden.RootElement.GetProperty("artTables").EnumerateArray()
                .SelectMany(table => table.GetProperty("records").EnumerateArray())
                .ToDictionary(art => art.GetProperty("descriptor").GetProperty("offset").GetInt32());
            var art = record.GetProperty("decodedArt").EnumerateArray().ToArray();
            Assert.Equal(3169, art.Length);
            Assert.Equal(artGolden.Keys.Order(),
                art.Select(item => item.GetProperty("descriptorOffset").GetInt32()).Order());
            foreach (var item in art)
            {
                var offset = item.GetProperty("descriptorOffset").GetInt32();
                var relative = $"art/art_{offset:x6}.2bpp.bin";
                Assert.Equal(relative, item.GetProperty("path").GetString());
                var bytes = File.ReadAllBytes(Path.Combine(output, relative));
                Assert.Equal(512, bytes.Length);
                Assert.Equal(artGolden[offset].GetProperty("uploadedSha256").GetString(), Hash(bytes));
            }

            Assert.Equal(39, record.GetProperty("composedPalettes").GetArrayLength());
            foreach (var palette in record.GetProperty("composedPalettes").EnumerateArray())
            {
                var character = palette.GetProperty("characterIndex").GetInt32();
                var clothing = palette.GetProperty("clothingIndex").GetInt32();
                var expected =
                    golden.RootElement.GetProperty("palettes").GetProperty("variants")[character * 3 + clothing];
                var data = File.ReadAllBytes(Path.Combine(output, palette.GetProperty("path").GetString()!));
                Assert.Equal(expected.GetProperty("bytesHex").GetString(), Convert.ToHexStringLower(data));
            }

            var raster = Assert.Single(record.GetProperty("rasters").EnumerateArray());
            Assert.Equal(1, raster.GetProperty("contextIndex").GetInt32());
            Assert.Equal(0, raster.GetProperty("frameIndex").GetInt32());
            Assert.Equal(0, raster.GetProperty("sourceFrameIndex").GetInt32());
            Assert.Equal(2, raster.GetProperty("clothingIndex").GetInt32());
            Assert.Equal("frames/character_00_mode_1/clothing_2/frame_000.png", raster.GetProperty("path").GetString());
            var expectedFrame = golden.RootElement.GetProperty("alternateClothingFrames").EnumerateArray()
                .Single(frame =>
                    frame.GetProperty("contextIndex").GetInt32() == 1 &&
                    frame.GetProperty("clothingIndex").GetInt32() == 2);
            using var image = Image.Load<Rgba32>(Path.Combine(output, raster.GetProperty("path").GetString()!));
            var pixels = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(pixels);
            Assert.Equal(expectedFrame.GetProperty("rgbaSha256").GetString(), Hash(pixels));
            Assert.Equal(expectedFrame.GetProperty("pixelAnchorOffsetX").GetInt32(),
                raster.GetProperty("pixelOriginOffsetX").GetInt32());
            Assert.Equal(expectedFrame.GetProperty("pixelAnchorOffsetY").GetInt32(),
                raster.GetProperty("pixelOriginOffsetY").GetInt32());
            Assert.Equal(-raster.GetProperty("pixelOriginOffsetX").GetInt32(),
                raster.GetProperty("objectAnchorX").GetInt32());
            Assert.Equal(-raster.GetProperty("pixelOriginOffsetY").GetInt32(),
                raster.GetProperty("objectAnchorY").GetInt32());

            var artifacts = record.GetProperty("artifacts").EnumerateArray().ToArray();
            Assert.Equal(15084, artifacts.Length);
            var files = Directory.GetFiles(output, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(output, file).Replace('\\', '/')).Order().ToArray();
            Assert.Equal(
                artifacts.Select(artifact => artifact.GetProperty("path").GetString()!)
                    .Append("gbc-sprites-manifest.json").Order(), files);
            foreach (var artifact in artifacts)
            {
                var bytes = File.ReadAllBytes(Path.Combine(output, artifact.GetProperty("path").GetString()!));
                Assert.Equal(artifact.GetProperty("bytes").GetInt32(), bytes.Length);
                Assert.Equal(artifact.GetProperty("sha256").GetString(), Hash(bytes));
            }

            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Theory]
    [InlineData(null, 0, 0)]
    [InlineData(-1, null, 0)]
    [InlineData(52, null, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(0, 124, 0)]
    [InlineData(15, 56, 0)]
    [InlineData(0, 0, -1)]
    [InlineData(0, 0, 3)]
    public void InvalidSourceSelectionPublishesNothing(int? context, int? frame, int clothing)
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(1, GbcSpritesCommand.Execute(input, output, context, frame, clothing));
            Assert.False(Directory.Exists(output));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void FinalManifestDirectoryConflictPreventsEveryEarlierPublication()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Directory.CreateDirectory(Path.Combine(output, "gbc-sprites-manifest.json"));
            Assert.Equal(1, GbcSpritesCommand.Execute(input, output, 1, 0));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void AdjacentOriginalAtManifestDestinationRemainsUntouched()
    {
        WithSource((root, input, original) =>
        {
            var adjacent = Path.Combine(root, "gbc-sprites-manifest.json");
            File.WriteAllBytes(adjacent, [3, 1, 4]);
            Assert.Equal(1, GbcSpritesCommand.Execute(input, root, 1, 0));
            Assert.Equal(new byte[] { 3, 1, 4 }, File.ReadAllBytes(adjacent));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void CommandUsesStructuredOptionsAndCancellationPrecedesInputAccess()
    {
        var command = GbcSpritesCommand.Create();
        Assert.Empty(command.Parse(["source.gbc", "--context", "1", "--frame", "0", "--clothing", "2", "-o", "export"])
            .Errors);
        Assert.NotEmpty(command.Parse(["source.gbc", "--context", "one"]).Errors);
        Assert.NotEmpty(command.Parse(["source.gbc", "--unknown"]).Errors);
        Assert.Throws<OperationCanceledException>(() =>
            GbcSpritesCommand.Execute("absent.gbc", null, token: new CancellationToken(true)));
    }

    private void WithSource(Action<string, string, byte[]> action)
    {
        var source = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(source == null, "THPS2 GBC cartridge not available");
        var bytes = File.ReadAllBytes(source!);
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-sprites-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "source.gbc");
            File.WriteAllBytes(input, bytes);
            action(root, input, bytes);
        }
        finally
        {
            var full = Path.GetFullPath(root);
            if (!string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(full).StartsWith("gbc-sprites-test-", StringComparison.Ordinal)
                || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0
                || Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories)
                    .Any(directory => (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidOperationException("Unexpected GBC sprite test cleanup path");
            Directory.Delete(full, true);
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}