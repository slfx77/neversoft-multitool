using NeversoftMultitool.Tests.Helpers;
using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcSpritesThps3CommandTests(TestPaths paths)
{
    private static readonly string[] GeometryFields =
    [
        "width", "height", "pixelOriginOffsetX", "pixelOriginOffsetY", "objectAnchorX", "objectAnchorY"
    ];
    private static readonly string[] SummaryFields = ["decodedFrames", "packedPalettes", "sourceTables", "evidence"];
    private static readonly string[] SourceFields = ["path", "sha256"];

    [Theory]
    [InlineData(null, null, 3392, 2610608)]
    [InlineData(3, 12, 1, 512)]
    [InlineData(5, 1, 1, 384)]
    public void DefaultAndSelectedExportsKeepExactNativeSourcesPixelsAndAnchors(int? context, int? frame,
        int imageCount, long pixels)
    {
        WithSource((root, input, rom) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcSpritesCommand.Execute(input, output, context, frame));
            using var manifest =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-sprites-manifest.json")));
            using var golden = Golden("GbcThps3SpriteExport.json");
            using var spriteGolden = Golden("GbcThps3Sprites.json");
            var doc = manifest.RootElement;
            var expected = golden.RootElement;
            var catalog = doc.GetProperty("catalog");
            Assert.Equal("thps3-gbc", S(doc, "titleId"));
            Assert.Equal(Hash(rom), S(doc, "sourceSha256"));
            Assert.Equal(6, I(doc, "sourceContextCount"));
            Assert.Equal(3392, I(doc, "sourceBoundFrameCount"));
            Assert.Equal(imageCount, I(doc, "selectedRasterCount"));
            var selection = doc.GetProperty("selection");
            Assert.False(selection.TryGetProperty("characterIndex", out _));
            Assert.False(selection.TryGetProperty("menuLevelIndex", out _));
            Assert.Equal(imageCount, doc.GetProperty("rasters").GetArrayLength());
            Assert.Equal(7, catalog.GetProperty("groups").GetArrayLength());
            Assert.Equal(3392, catalog.GetProperty("templates").GetArrayLength());
            Assert.Equal(135, catalog.GetProperty("playerPaletteVariants").GetArrayLength());
            Assert.Contains("Group 6 runtime text remains separate", S(doc, "scope"));
            Assert.Contains("--clothing must be 0", S(catalog, "selectionPolicy"));
            Assert.Contains("default source group palette", S(catalog, "selectionPolicy"));
            Assert.Empty(doc.GetProperty("composedPalettes").EnumerateArray());
            EqualJson(expected.GetProperty("rawSources"), doc.GetProperty("rawSources"));
            foreach (var key in SummaryFields)
            {
                EqualJson(expected.GetProperty(key), catalog.GetProperty(key));
            }

            var wantedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "gbc-sprites-manifest.json" };
            Assert.Equal(10391, doc.GetProperty("rawSources").GetArrayLength());
            foreach (var row in expected.GetProperty("rawSources").EnumerateArray())
            {
                var path = S(row, "path");
                Assert.True(wantedPaths.Add(path));
                var bytes = File.ReadAllBytes(Path.Combine(output, path));
                Assert.Equal(rom.AsSpan(I(row, "romOffset"), I(row, "bytes")).ToArray(), bytes);
                Assert.Equal(S(row, "sha256"), Hash(bytes));
            }

            var decoded = doc.GetProperty("decodedArt");
            Assert.Equal(3392, decoded.GetArrayLength());
            for (var index = 0; index < decoded.GetArrayLength(); index++)
            {
                var wanted = expected.GetProperty("decodedFrames")[index];
                var actual = decoded[index];
                Assert.Equal(I(wanted, "templateOffset"), I(actual, "descriptorOffset"));
                foreach (var key in SourceFields)
                {
                    Assert.Equal(S(wanted, key), S(actual, key));
                }

                Assert.Equal(I(wanted, "bytes"), I(actual, "bytes"));
                CheckBinary(wanted);
            }

            Assert.Equal(141, catalog.GetProperty("packedPalettes").GetArrayLength());
            foreach (var row in expected.GetProperty("packedPalettes").EnumerateArray())
            {
                CheckBinary(row);
            }

            CheckBinary(expected.GetProperty("sharedBalanceUpload"));
            var shared = catalog.GetProperty("balanceUpload");
            foreach (var key in SourceFields)
            {
                Assert.Equal(S(expected.GetProperty("sharedBalanceUpload"), key), S(shared, key));
            }

            Assert.Equal(160, I(shared, "bytes"));
            Assert.Equal("thps3-0e2a", S(shared.GetProperty("source"), "codec"));
            long actualPixels = 0;
            foreach (var raster in doc.GetProperty("rasters").EnumerateArray())
            {
                var ci = I(raster, "contextIndex");
                var fi = I(raster, "frameIndex");
                if (context.HasValue)
                {
                    Assert.Equal(context.Value, ci);
                }

                if (frame.HasValue)
                {
                    Assert.Equal(frame.Value, fi);
                }

                Assert.Equal(fi, I(raster, "sourceFrameIndex"));
                Assert.Equal(0, I(raster, "clothingIndex"));
                var path = $"frames/group_{ci:D2}/default_palette/frame_{fi:D4}.png";
                Assert.Equal(path, S(raster, "path"));
                Assert.True(wantedPaths.Add(path));
                var wanted = spriteGolden.RootElement.GetProperty("contexts")[ci].GetProperty("frames")[fi]
                    .GetProperty("rasters").EnumerateArray().Single(row => I(row, "flip") == 0);
                var png = File.ReadAllBytes(Path.Combine(output, path));
                using var image = Image.Load<Rgba32>(png);
                var rgba = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(rgba);
                Assert.Equal(I(wanted, "width"), image.Width);
                Assert.Equal(I(wanted, "height"), image.Height);
                Assert.Equal(S(wanted, "rgbaSha256"), Hash(rgba));
                Assert.Equal(Hash(rgba), S(raster, "rgbaSha256"));
                Assert.Equal(Hash(png), S(raster, "pngSha256"));
                foreach (var key in GeometryFields)
                {
                    Assert.Equal(I(wanted, key), I(raster, key));
                }

                actualPixels += (long)image.Width * image.Height;
            }

            Assert.Equal(pixels, actualPixels);
            Assert.True(wantedPaths.SetEquals(Directory.GetFiles(output, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(output, path).Replace('\\', '/'))));
            Assert.Equal(wantedPaths.Count - 1, doc.GetProperty("artifacts").GetArrayLength());
            foreach (var artifact in doc.GetProperty("artifacts").EnumerateArray())
            {
                var bytes = File.ReadAllBytes(Path.Combine(output, S(artifact, "path")));
                Assert.Equal(I(artifact, "bytes"), bytes.Length);
                Assert.Equal(S(artifact, "sha256"), Hash(bytes));
            }

            Assert.Equal(rom, File.ReadAllBytes(input));

            void CheckBinary(JsonElement wanted)
            {
                var path = S(wanted, "path");
                Assert.True(wantedPaths.Add(path));
                var bytes = File.ReadAllBytes(Path.Combine(output, path));
                Assert.Equal(I(wanted, "bytes"), bytes.Length);
                Assert.Equal(S(wanted, "sha256"), Hash(bytes));
            }
        });
    }

    [Fact]
    public void PlayerPaletteSelectionExportsRetailFrameWithIndependentPixels()
    {
        WithSource((root, input, _) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcSpritesCommand.Create().Parse([
                input, "-o", output, "--context", "1", "--frame", "0", "--character", "7", "--menu-level", "3"
            ]).Invoke());

            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-sprites-manifest.json")));
            using var golden = Golden("GbcThps3Sprites.json");
            var selection = manifest.RootElement.GetProperty("selection");
            Assert.Equal(7, I(selection, "characterIndex"));
            Assert.Equal(3, I(selection, "menuLevelIndex"));
            var raster = Assert.Single(manifest.RootElement.GetProperty("rasters").EnumerateArray());
            var path = S(raster, "path");
            Assert.Equal("frames/group_01/player_palette/level_03/character_07/frame_0000.png", path);
            Assert.Single(Directory.EnumerateFiles(output, "*.png", SearchOption.AllDirectories));

            var variants = golden.RootElement.GetProperty("playerPaletteVariants").EnumerateArray();
            var variant = variants.Single(row => I(row, "menuLevel") == 3 && I(row, "characterIndex") == 7);
            var expected = variant.GetProperty("rasters").EnumerateArray().Single(row => I(row, "group") == 1);
            using var image = Image.Load<Rgba32>(Path.Combine(output, path));
            Assert.Equal(I(expected, "width"), image.Width);
            Assert.Equal(I(expected, "height"), image.Height);
            var rgba = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(rgba);
            Assert.Equal(S(expected, "rgbaSha256"), Hash(rgba));
            Assert.Equal(S(expected, "rgbaSha256"), S(raster, "rgbaSha256"));
        });
    }

    [Fact]
    public void PlayerPaletteSelectorsRejectInvalidPairsDomainsAndGroupsBeforePublication()
    {
        WithSource((root, input, _) =>
        {
            var output = Path.Combine(root, "export");
            foreach (var (context, character, menuLevel, clothing) in new (int?, int?, int?, int)[]
                     {
                         (0, 7, null, 0), (0, null, 3, 0), (null, 7, 3, 0), (2, 7, 3, 0),
                         (0, -1, 3, 0), (0, 15, 3, 0), (0, 7, -1, 0), (0, 7, 9, 0), (0, 7, 3, 1)
                     })
            {
                Assert.Equal(1, GbcSpritesCommand.Execute(input, output, context, clothingIndex: clothing,
                    characterIndex: character, menuLevelIndex: menuLevel));
            }
            Assert.False(Directory.Exists(output));
        });
    }

    [Theory]
    [InlineData("Tony Hawk's Pro Skater (2000-3, GBC - Final)")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)")]
    public void PlayerPaletteSelectorsDoNotApplyToEarlierTitles(string build)
    {
        var input = paths.FindGbcRom(build);
        Assert.SkipWhen(input == null, "GBC cartridge not available");
        var output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Assert.Equal(1, GbcSpritesCommand.Execute(input, output, 0, 0, characterIndex: 0, menuLevelIndex: 0));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void UnboundContextsInvalidSourceFramesAndNonzeroClothingPublishNothing()
    {
        WithSource((root, input, rom) =>
        {
            var output = Path.Combine(root, "export");
            foreach (var selection in new (int? Context, int? Frame, int Clothing)[]
                     {
                         (null, 0, 0), (5, 3, 0), (6, 0, 0), (0, 1681, 0), (3, 13, 0), (4, 8, 0), (3, 12, 1),
                         (-1, null, 0), (0, -1, 0)
                     })
            {
                Assert.Equal(1,
                    GbcSpritesCommand.Execute(input, output, selection.Context, selection.Frame, selection.Clothing));
            }

            Assert.False(Directory.Exists(output));
            rom[^1] ^= 1;
            File.WriteAllBytes(input, rom);
            Assert.Equal(1, GbcSpritesCommand.Execute(input, output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(rom, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void FinalConflictAndAdjacentSourceProtectionPrecedeEveryOutput()
    {
        WithSource((root, input, rom) =>
        {
            var output = Path.Combine(root, "export");
            Directory.CreateDirectory(Path.Combine(output, "gbc-sprites-manifest.json"));
            Assert.Equal(1, GbcSpritesCommand.Execute(input, output, 3, 12));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            var original = Path.Combine(root, "gbc-sprites-manifest.json");
            File.WriteAllBytes(original, [3, 1, 4, 1, 5]);
            Assert.Equal(1, GbcSpritesCommand.Execute(input, root, 3, 12));
            Assert.Equal(new byte[] { 3, 1, 4, 1, 5 }, File.ReadAllBytes(original));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(rom, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void CancellationPrecedesInputAccessAndPlanConstruction()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            GbcSpritesCommand.Execute("absent.gbc", null, 3, 12, token: cancelled.Token));
        Assert.Throws<OperationCanceledException>(() =>
            GbcSpritesThps3Export.Plan([], new GbcSpritesCommand.Selection(3, 12, 0), cancelled.Token));
    }

    private static void EqualJson(JsonElement expected, JsonElement actual)
    {
        Assert.Equal(expected.ValueKind, actual.ValueKind);
        if (expected.ValueKind == JsonValueKind.Object)
        {
            Assert.Equal(expected.EnumerateObject().Count(), actual.EnumerateObject().Count());
            foreach (var property in expected.EnumerateObject())
            {
                EqualJson(property.Value, actual.GetProperty(property.Name));
            }
        }
        else if (expected.ValueKind == JsonValueKind.Array)
        {
            Assert.Equal(expected.GetArrayLength(), actual.GetArrayLength());
            for (var index = 0; index < expected.GetArrayLength(); index++)
            {
                EqualJson(expected[index], actual[index]);
            }
        }
        else
        {
            Assert.Equal(expected.ToString(), actual.ToString());
        }
    }

    private JsonDocument Golden(string name)
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, name)));
    }

    private void WithSource([JetBrains.Annotations.InstantHandle] Action<string, string, byte[]> action)
    {
        var sample = paths.FindGbcRom("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)");
        Assert.SkipWhen(sample == null, "THPS3 GBC cartridge not available");
        var rom = File.ReadAllBytes(sample);
        var parent = Path.GetFullPath(Path.Combine(paths.SampleBuildsDir!, "..", "..", "TestOutput"));
        var root = Path.Combine(parent, "gbc-thps3-sprites-cli-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "source.gbc");
            File.WriteAllBytes(input, rom);
            action(root, input, rom);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root, parent, "gbc-thps3-sprites-cli-test-");
        }
    }

    private static int I(JsonElement row, string key)
    {
        return row.GetProperty(key).GetInt32();
    }

    private static string S(JsonElement row, string key)
    {
        return row.GetProperty(key).GetString()!;
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
