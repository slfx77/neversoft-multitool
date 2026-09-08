using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcTextCommandTests(TestPaths paths)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FontAndTextExportsMatchIndependentGlyphAndNativeCompositionReferences(bool text)
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcTextCommand.Execute(input, output, text ? "GET READY" : null, text ? "3" : null, 2));
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-text-manifest.json")));
            using var golden =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3Text.json")));
            var doc = manifest.RootElement;
            Assert.Equal(Hash(original), doc.GetProperty("sourceSha256").GetString());
            Assert.Equal(text ? 9 : 8, doc.GetProperty("rasters").GetArrayLength());
            Assert.Equal(2, doc.GetProperty("fonts").GetArrayLength());
            Assert.All(doc.GetProperty("fonts").EnumerateArray(),
                font => Assert.Equal(64, font.GetProperty("glyphs").GetArrayLength()));
            Assert.Equal(4, doc.GetProperty("styles").GetArrayLength());
            foreach (var source in doc.GetProperty("sources").EnumerateArray())
            {
                var region = source.GetProperty("source");
                var raw = original.AsSpan(region.GetProperty("romOffset").GetInt32(),
                    region.GetProperty("bytes").GetInt32()).ToArray();
                Assert.Equal(raw, File.ReadAllBytes(Path.Combine(output, source.GetProperty("path").GetString()!)));
                Assert.Equal(Hash(raw), region.GetProperty("sha256").GetString());
            }

            for (var sheet = 0; sheet < 2; sheet++)
            for (var style = 0; style < 4; style++)
            {
                using var image = Image.Load<Rgba32>(Path.Combine(output, $"fonts/sheet_{sheet}_style_{style}.png"));
                Assert.Equal((64, 64), (image.Width, image.Height));
                for (var glyph = 0; glyph < 64; glyph++)
                {
                    var bytes = new byte[256];
                    for (var y = 0; y < 8; y++)
                    for (var x = 0; x < 8; x++)
                    {
                        var p = image[glyph % 8 * 8 + x, glyph / 8 * 8 + y];
                        var at = (y * 8 + x) * 4;
                        bytes[at] = p.R;
                        bytes[at + 1] = p.G;
                        bytes[at + 2] = p.B;
                        bytes[at + 3] = p.A;
                    }

                    Assert.Equal(
                        golden.RootElement.GetProperty("glyphs")[sheet * 64 + glyph].GetProperty("rasters")[style]
                            .GetProperty("rgbaSha256").GetString(), Hash(bytes));
                }

                Assert.Equal(
                    Convert.FromHexString(golden.RootElement.GetProperty("styles")[style]
                        .GetProperty("nativePaletteHex").GetString()!),
                    File.ReadAllBytes(Path.Combine(output, $"palettes/style_{style}.native.bin")));
            }

            if (text)
            {
                var reference = golden.RootElement.GetProperty("cases")[0];
                var expectedImage = reference.GetProperty("rasters").EnumerateArray()
                    .Single(row => row.GetProperty("style").GetInt32() == 2 && row.GetProperty("flip").GetInt32() == 0);
                using var image = Image.Load<Rgba32>(Path.Combine(output, "text.png"));
                var bytes = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(bytes);
                Assert.Equal(expectedImage.GetProperty("rgbaSha256").GetString(), Hash(bytes));
                Assert.Equal(Convert.FromHexString(reference.GetProperty("artHex").GetString()!),
                    File.ReadAllBytes(Path.Combine(output, "text.2bpp.bin")));
                Assert.Equal(Convert.FromHexString(reference.GetProperty("fullTemplateHex").GetString()!),
                    File.ReadAllBytes(Path.Combine(output, "text-template.bin")));
                Assert.Equal(-16,
                    doc.GetProperty("text").GetProperty("layout").GetProperty("objectAnchorY").GetInt32());
                Assert.Equal(new[] { "GET READY", "3" },
                    doc.GetProperty("text").GetProperty("effectiveLines").EnumerateArray()
                        .Select(value => value.GetString()));
            }
            else Assert.Equal(JsonValueKind.Null, doc.GetProperty("text").ValueKind);

            var artifacts = doc.GetProperty("artifacts");
            Assert.Equal(artifacts.GetArrayLength() + 1,
                Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            foreach (var artifact in artifacts.EnumerateArray())
            {
                var raw = File.ReadAllBytes(Path.Combine(output, artifact.GetProperty("path").GetString()!));
                Assert.Equal(raw.Length, artifact.GetProperty("bytes").GetInt32());
                Assert.Equal(Hash(raw), artifact.GetProperty("sha256").GetString());
            }

            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void InvalidTextStyleAndUnknownCartridgePublishNothing()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            foreach (var (first, second, style) in new[]
                     {
                         ("", "", 0), ("lowercase", "", 0), (new string('A', 32), "", 0), ("A", "", -1), ("A", "", 4)
                     })
            {
                Assert.Equal(1, GbcTextCommand.Execute(input, output, first, second, style));
                Assert.False(Directory.Exists(output));
            }

            original[^1] ^= 1;
            File.WriteAllBytes(input, original);
            Assert.Equal(1, GbcTextCommand.Execute(input, output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void LastDestinationConflictAdjacentOriginalAndCancellationProtectTheWholePlan()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Directory.CreateDirectory(Path.Combine(output, "gbc-text-manifest.json"));
            Assert.Equal(1, GbcTextCommand.Execute(input, output, "A", ""));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            var adjacent = Path.Combine(root, "text.png");
            File.WriteAllBytes(adjacent, [1, 2, 3]);
            Assert.Equal(1, GbcTextCommand.Execute(input, root, "A", ""));
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(adjacent));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(original, File.ReadAllBytes(input));
        });
        Assert.Throws<OperationCanceledException>(() =>
            GbcTextCommand.Execute("absent.gbc", null, token: new CancellationToken(true)));
    }

    private void WithSource(Action<string, string, byte[]> action)
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path is null, "THPS3 GBC cartridge not available");
        var original = File.ReadAllBytes(path!);
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-text-cli-test-" + Guid.NewGuid().ToString("N"));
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
            if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(parent),
                    StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(full).StartsWith("gbc-text-cli-test-", StringComparison.Ordinal)
                || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0
                || Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories)
                    .Any(directory => (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidOperationException("Unexpected THPS3 text test cleanup path");
            Directory.Delete(full, true);
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}