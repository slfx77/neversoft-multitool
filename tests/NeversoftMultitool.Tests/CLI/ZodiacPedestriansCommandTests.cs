using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Tests.Core.Formats.Mobile;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ZodiacPedestriansCommandTests(TestPaths paths)
{
    [CorpusFact]
    public void FullBankExportsEveryAuthoredFlipWithIndependentPixelsAndCompleteSourceInventory()
    {
        InTemporaryDirectory(root =>
        {
            var (input, archive, prc, carrier) = WriteSources(root);
            var output = Path.Combine(root, "export");
            Assert.Equal(0,
                ZodiacPedestriansCommand.Execute(input, archive, output, token: TestContext.Current.CancellationToken));
            using var json = ReadManifest(output);
            var manifest = json.RootElement;
            using var golden =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "ZodiacPedestrians.json")));
            var configs = manifest.GetProperty("configs").EnumerateArray().ToArray();
            Assert.Equal(31, configs.Length);
            Assert.Equal(236, configs.Sum(config => config.GetProperty("clips").GetArrayLength()));
            Assert.Equal(583, manifest.GetProperty("frames").GetArrayLength());
            Assert.Equal(934,
                manifest.GetProperty("frameTables").EnumerateArray()
                    .Sum(table => table.GetProperty("frameOffsets").GetArrayLength()));
            Assert.Equal(107,
                manifest.GetProperty("placements").EnumerateArray()
                    .Sum(level => level.GetProperty("records").GetArrayLength()));
            Assert.Equal(JsonValueKind.Null, manifest.GetProperty("timeline").ValueKind);
            Assert.Equal(0, manifest.GetProperty("samples").GetArrayLength());
            var views = golden.RootElement.GetProperty("views").EnumerateArray().ToDictionary(row =>
                (row.GetProperty("table").GetInt32(), row.GetProperty("frame").GetInt32(),
                    (row.GetProperty("flipX").GetBoolean() ? 0x10000000U : 0) |
                    (row.GetProperty("flipY").GetBoolean() ? 0x20000000U : 0)));
            var images = manifest.GetProperty("images").EnumerateArray().ToArray();
            Assert.Equal(1166, images.Length);
            foreach (var row in images)
            {
                var config = configs[row.GetProperty("configIndex").GetInt32()];
                var expected =
                    views[
                        (config.GetProperty("frameTableIndex").GetInt32(),
                            row.GetProperty("physicalFrameIndex").GetInt32(),
                            row.GetProperty("drawFlags").GetUInt32())];
                var bytes = File.ReadAllBytes(Path.Combine(output, row.GetProperty("outputName").GetString()!));
                Assert.Equal(Hash(bytes), row.GetProperty("pngSha256").GetString());
                using var image = Image.Load<Rgba32>(bytes);
                var rgba = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(rgba);
                Assert.Equal(expected.GetProperty("rgbaSha256").GetString(), Hash(rgba));
                Assert.Equal(expected.GetProperty("rgbaSha256").GetString(), row.GetProperty("rgbaSha256").GetString());
                var bounds = expected.GetProperty("bounds").EnumerateArray().Select(value => value.GetInt32())
                    .ToArray();
                Assert.Equal(bounds,
                    new[]
                    {
                        row.GetProperty("bounds").GetProperty("left").GetInt32(),
                        row.GetProperty("bounds").GetProperty("top").GetInt32(), image.Width, image.Height
                    });
            }

            var bank = File.ReadAllBytes(Path.Combine(output, "peddata.bin"));
            Assert.Equal(ZodiacPedestrianBank.SupportedBankSha256, Hash(bank));
            foreach (var frame in manifest.GetProperty("frames").EnumerateArray())
            {
                var source = frame.GetProperty("source");
                Assert.Equal(
                    bank.AsSpan(source.GetProperty("offset").GetInt32(), source.GetProperty("size").GetInt32())
                        .ToArray(), source.GetProperty("data").GetBytesFromBase64());
            }

            Assert.Equal(manifest.GetProperty("paletteSource").GetProperty("data").GetBytesFromBase64(),
                File.ReadAllBytes(Path.Combine(output, "palette.bin")));
            Assert.Equal(1169, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(prc, File.ReadAllBytes(input));
            Assert.Equal(carrier, File.ReadAllBytes(archive));
        });
    }

    [CorpusFact]
    public void AuthoredEndpointDiscardsFractionRetainsRestartAndMapsDuplicateSamples()
    {
        InTemporaryDirectory(root =>
        {
            var (input, archive, _, _) = WriteSources(root);
            var output = Path.Combine(root, "export");
            Assert.Equal(0,
                ZodiacPedestriansCommand.Execute(input, archive, output, 0, 1, "0,1,469,470,470,471",
                    token: TestContext.Current.CancellationToken));
            using var json = ReadManifest(output);
            var manifest = json.RootElement;
            var timeline = manifest.GetProperty("timeline");
            Assert.Equal(42, timeline.GetProperty("step").GetInt32());
            Assert.False(timeline.GetProperty("stepOverridden").GetBoolean());
            var samples = timeline.GetProperty("samples").EnumerateArray().ToArray();
            Assert.Equal(new[] { 0, 42, 19698, 256, 256, 298 },
                samples.Select(row => row.GetProperty("state").GetProperty("cursor").GetInt32()));
            Assert.Equal(new[] { false, false, false, true, true, false },
                samples.Select(row => row.GetProperty("state").GetProperty("crossedEnd").GetBoolean()));
            Assert.All(samples, row => Assert.Equal(0x10000000U, row.GetProperty("drawFlags").GetUInt32()));
            // This source table aliases references 0, 1 and 76 to the same physical frame.
            Assert.Equal(new[] { 0, 0, 76, 1, 1, 1 },
                samples.Select(row => row.GetProperty("frameReferenceIndex").GetInt32()));
            Assert.Equal(1, manifest.GetProperty("images").GetArrayLength());
            var names = manifest.GetProperty("samples").EnumerateArray()
                .Select(row => row.GetProperty("outputName").GetString()).ToArray();
            Assert.Equal(names[0], names[1]);
            Assert.Equal(names[3], names[4]);
            Assert.Equal(names[4], names[5]);
        });
    }

    [CorpusFact]
    public void LateUnavailableFrameRejectsEarlierValidSampleWithoutPublishing()
    {
        InTemporaryDirectory(root =>
        {
            var (input, archive, prc, carrier) = WriteSources(root);
            var output = Path.Combine(root, "export");
            Assert.Equal(1, ZodiacPedestriansCommand.Execute(input, archive, output, 0, 0, "0,1", -1));
            Assert.False(Directory.Exists(output));
            Assert.Equal(prc, File.ReadAllBytes(input));
            Assert.Equal(carrier, File.ReadAllBytes(archive));
        });
    }

    [CorpusFact]
    public void FinalManifestAliasProtectsEveryEarlierOutput()
    {
        InTemporaryDirectory(root =>
        {
            var (input, archive, prc, carrier) = WriteSources(root);
            var adjacent = Path.Combine(root, "zodiac-pedestrians-manifest.json");
            byte[] original = [4, 9, 21, 47];
            File.WriteAllBytes(adjacent, original);
            Assert.Equal(1, ZodiacPedestriansCommand.Execute(input, archive, root, 0, 0, "0,1,470"));
            Assert.Equal(3, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(original, File.ReadAllBytes(adjacent));
            Assert.Equal(prc, File.ReadAllBytes(input));
            Assert.Equal(carrier, File.ReadAllBytes(archive));
        });
    }

    [CorpusFact]
    public void StepOverrideAndConfigurationOnlyExportRemainExplicit()
    {
        InTemporaryDirectory(root =>
        {
            var (input, archive, _, _) = WriteSources(root);
            var output = Path.Combine(root, "held");
            Assert.Equal(0, ZodiacPedestriansCommand.Execute(input, archive, output, 0, 0, "0,65536", 0));
            using var held = ReadManifest(output);
            Assert.True(held.RootElement.GetProperty("timeline").GetProperty("stepOverridden").GetBoolean());
            Assert.Equal(1, held.RootElement.GetProperty("images").GetArrayLength());
            output = Path.Combine(root, "config");
            Assert.Equal(0, ZodiacPedestriansCommand.Execute(input, archive, output, 0));
            using var selected = ReadManifest(output);
            Assert.All(selected.RootElement.GetProperty("images").EnumerateArray(),
                row => Assert.Equal(0, row.GetProperty("configIndex").GetInt32()));
            Assert.Equal(JsonValueKind.Null, selected.RootElement.GetProperty("timeline").ValueKind);
        });
    }

    [Fact]
    public void InvalidOptionCombinationsAndCancellationFailBeforeOpeningInputs()
    {
        Assert.Equal(1, ZodiacPedestriansCommand.Execute("absent", "absent", null, -1));
        Assert.Equal(1, ZodiacPedestriansCommand.Execute("absent", "absent", null, 31));
        Assert.Equal(1, ZodiacPedestriansCommand.Execute("absent", "absent", null, clipIndex: 0, updates: "0"));
        Assert.Equal(1, ZodiacPedestriansCommand.Execute("absent", "absent", null, 0, 0));
        Assert.Equal(1, ZodiacPedestriansCommand.Execute("absent", "absent", null, 0, updates: "0"));
        Assert.Equal(1, ZodiacPedestriansCommand.Execute("absent", "absent", null, step: 0));
        using var token = new CancellationTokenSource();
        token.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            ZodiacPedestriansCommand.Execute("absent", "absent", null, token: token.Token));
    }

    private (string Input, string Archive, byte[] Prc, byte[] Carrier) WriteSources(string root)
    {
        var prc = ZodiacCorpus.ReadPrc(paths);
        var carrier = ZodiacProjectionTests.ReadArchive(paths);
        var input = Path.Combine(root, "source.prc");
        var directory = Path.Combine(root, "carrier");
        Directory.CreateDirectory(directory);
        var archive = Path.Combine(directory, "THSL.dat");
        File.WriteAllBytes(input, prc);
        File.WriteAllBytes(archive, carrier);
        return (input, archive, prc, carrier);
    }

    private static JsonDocument ReadManifest(string root)
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "zodiac-pedestrians-manifest.json")));
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static void InTemporaryDirectory(Action<string> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "zodiac-pedestrians-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            action(root);
        }
        finally
        {
            var full = Path.GetFullPath(root);
            if (!string.Equals(Path.GetDirectoryName(full),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),
                    StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(full).StartsWith("zodiac-pedestrians-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected pedestrian test cleanup directory");
            Directory.Delete(full, true);
        }
    }
}