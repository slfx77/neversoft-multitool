using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcSpritesThps1CommandTests(TestPaths paths)
{
    [Fact]
    public void DefaultExportMatchesAll386IndependentFramesAndRetainsCompleteSourceMetadata()
    {
        WithSource((root, input, rom) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcSpritesCommand.Execute(input, output));
            using var manifest = Manifest(output);
            using var golden = Golden();
            var doc = manifest.RootElement;
            Assert.Equal("thps-gbc", S(doc, "titleId"));
            Assert.Equal(Hash(rom), S(doc, "sourceSha256"));
            Assert.Equal(7, I(doc, "sourceContextCount"));
            Assert.Equal(386, I(doc, "sourceBoundFrameCount"));
            Assert.Equal(386, I(doc, "selectedRasterCount"));
            Assert.Equal(386, doc.GetProperty("rasters").GetArrayLength());
            var catalog = doc.GetProperty("catalog");
            Assert.Equal(7, catalog.GetProperty("contexts").GetArrayLength());
            Assert.Equal(493,
                catalog.GetProperty("groups").EnumerateArray()
                    .Sum(group => group.GetProperty("frames").GetArrayLength()));
            Assert.Equal(156, catalog.GetProperty("templates").GetArrayLength());
            Assert.Equal(50, catalog.GetProperty("objectTemplates").GetArrayLength());
            Assert.Equal(5, catalog.GetProperty("scriptClips").GetArrayLength());
            Assert.Contains("Group2 is inspection-only", S(doc, "scope"));
            Assert.Equal(43, doc.GetProperty("composedPalettes").GetArrayLength());
            Assert.Empty(doc.GetProperty("decodedArt").EnumerateArray());
            foreach (var raster in doc.GetProperty("rasters").EnumerateArray())
                CheckRaster(output, raster, golden.RootElement);
            foreach (var region in doc.GetProperty("rawSources").EnumerateArray())
            {
                var bytes = File.ReadAllBytes(Path.Combine(output, S(region, "path")));
                Assert.Equal(rom.AsSpan(I(region, "romOffset"), I(region, "bytes")).ToArray(), bytes);
                Assert.Equal(S(region, "sha256"), Hash(bytes));
            }

            foreach (var palette in doc.GetProperty("composedPalettes").EnumerateArray())
            {
                Assert.Equal(JsonValueKind.Null, palette.GetProperty("characterIndex").ValueKind);
                var context = I(palette, "contextIndex");
                var clothing = I(palette, "clothingIndex");
                var expected = golden.RootElement.GetProperty("contexts")[context].GetProperty("palettes")[clothing];
                var bytes = File.ReadAllBytes(Path.Combine(output, S(palette, "path")));
                Assert.Equal(S(expected, "effectiveHex"), Convert.ToHexStringLower(bytes));
            }

            foreach (var artifact in doc.GetProperty("artifacts").EnumerateArray())
            {
                var bytes = File.ReadAllBytes(Path.Combine(output, S(artifact, "path")));
                Assert.Equal(I(artifact, "bytes"), bytes.Length);
                Assert.Equal(S(artifact, "sha256"), Hash(bytes));
            }

            Assert.Equal(doc.GetProperty("artifacts").GetArrayLength() + 1,
                Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(rom, File.ReadAllBytes(input));
        });
    }

    [Theory]
    [InlineData(3, 64, 9, 64)]
    [InlineData(4, 47, 0, 0)]
    public void SourceSelectorAndAppearanceChooseExactRasterWhileKeepingInspectionRecords(int context, int sourceFrame,
        int clothing, int localFrame)
    {
        WithSource((root, input, rom) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcSpritesCommand.Execute(input, output, context, sourceFrame, clothing));
            using var manifest = Manifest(output);
            using var golden = Golden();
            var doc = manifest.RootElement;
            var raster = Assert.Single(doc.GetProperty("rasters").EnumerateArray());
            Assert.Equal(context, I(raster, "contextIndex"));
            Assert.Equal(sourceFrame, I(raster, "sourceFrameIndex"));
            Assert.Equal(localFrame, I(raster, "frameIndex"));
            Assert.Equal(clothing, I(raster, "clothingIndex"));
            CheckRaster(output, raster, golden.RootElement);
            Assert.Equal(7, doc.GetProperty("catalog").GetProperty("contexts").GetArrayLength());
            Assert.Equal(50, doc.GetProperty("catalog").GetProperty("objectTemplates").GetArrayLength());
            Assert.Equal(43, doc.GetProperty("composedPalettes").GetArrayLength());
            Assert.Equal(rom, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void InvalidSelectionsAndUnknownCartridgePublishNothing()
    {
        WithSource((root, input, rom) =>
        {
            var output = Path.Combine(root, "export");
            foreach (var selection in new (int? Context, int? Frame, int Clothing)[]
                     {
                         (null, 0, 0), (7, null, 0), (0, 54, 0), (3, 128, 0), (4, 0, 0), (4, 47, 1), (0, 0, 10),
                         (null, null, 9), (-1, null, 0)
                     })
                Assert.Equal(1,
                    GbcSpritesCommand.Execute(input, output, selection.Context, selection.Frame, selection.Clothing));
            Assert.False(Directory.Exists(output));
            rom[^1] ^= 1;
            File.WriteAllBytes(input, rom);
            Assert.Equal(1, GbcSpritesCommand.Execute(input, output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(rom, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void FinalDestinationConflictAndAdjacentOriginalPreventAllEarlierPublication()
    {
        WithSource((root, input, rom) =>
        {
            var output = Path.Combine(root, "export");
            Directory.CreateDirectory(Path.Combine(output, "gbc-sprites-manifest.json"));
            Assert.Equal(1, GbcSpritesCommand.Execute(input, output));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            var adjacent = Path.Combine(root, "gbc-sprites-manifest.json");
            File.WriteAllBytes(adjacent, [2, 7, 1, 8]);
            Assert.Equal(1, GbcSpritesCommand.Execute(input, root));
            Assert.Equal(new byte[] { 2, 7, 1, 8 }, File.ReadAllBytes(adjacent));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(rom, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void CancellationPrecedesSourceAccess()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            GbcSpritesCommand.Execute("absent.gbc", null, token: cancelled.Token));
    }

    private static void CheckRaster(string output, JsonElement raster, JsonElement golden)
    {
        var expected =
            golden.GetProperty("contexts")[I(raster, "contextIndex")].GetProperty("frames")[I(raster, "frameIndex")];
        var variant = expected.GetProperty("rasters").EnumerateArray()
            .Single(value => I(value, "clothing") == I(raster, "clothingIndex"));
        Assert.Equal(I(expected, "selector"), I(raster, "sourceFrameIndex"));
        var png = File.ReadAllBytes(Path.Combine(output, S(raster, "path")));
        using var image = Image.Load<Rgba32>(png);
        var rgba = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(rgba);
        var layout = expected.GetProperty("layout");
        Assert.Equal(I(layout, "width"), image.Width);
        Assert.Equal(I(layout, "height"), image.Height);
        Assert.Equal(S(variant, "rgbaSha256"), Hash(rgba));
        Assert.Equal(Hash(rgba), S(raster, "rgbaSha256"));
        Assert.Equal(Hash(png), S(raster, "pngSha256"));
        foreach (var name in new[] { "pixelOriginOffsetX", "pixelOriginOffsetY", "objectAnchorX", "objectAnchorY" })
            Assert.Equal(I(layout, name), I(raster, name));
    }

    private static JsonDocument Manifest(string output)
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-sprites-manifest.json")));
    }

    private JsonDocument Golden()
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps1Sprites.json")));
    }

    private void WithSource(Action<string, string, byte[]> action)
    {
        var sample = paths.FindSampleFile("Tony Hawk's Pro Skater (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(sample == null, "THPS1 GBC cartridge not available");
        var rom = File.ReadAllBytes(sample!);
        var parent = Path.GetFullPath(Path.Combine(paths.SampleBuildsDir!, "..", "..", "TestOutput"));
        var root = Path.Combine(parent, "gbc-thps1-sprites-cli-test-" + Guid.NewGuid().ToString("N"));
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
                || !Path.GetFileName(root).StartsWith("gbc-thps1-sprites-cli-test-", StringComparison.Ordinal)
                || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0
                || Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).Any(directory =>
                    (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidOperationException("Unexpected THPS1 sprite test cleanup path");
            Directory.Delete(root, true);
        }
    }

    private static int I(JsonElement value, string name)
    {
        return value.GetProperty(name).GetInt32();
    }

    private static string S(JsonElement value, string name)
    {
        return value.GetProperty(name).GetString()!;
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}