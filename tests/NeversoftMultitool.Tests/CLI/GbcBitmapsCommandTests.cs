using NeversoftMultitool.Tests.Helpers;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcBitmapsCommandTests(TestPaths paths)
{
    [Fact]
    public void ExportsAllAuthoredImagesAndNativeStreamsWithoutChangingSource()
    {
        WithSource((root, input, bytes) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcBitmapsCommand.Execute(input, output));
            Assert.Equal(139, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            using var manifest =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-bitmaps-manifest.json")));
            Assert.Equal(GbcThps3BitmapCatalog.SupportedSha256,
                manifest.RootElement.GetProperty("sourceSha256").GetString());
            Assert.Equal(12, manifest.RootElement.GetProperty("rasters").GetArrayLength());
            Assert.Equal(36,
                manifest.RootElement.GetProperty("bitmaps").EnumerateArray()
                    .Sum(bitmap => bitmap.GetProperty("streams").GetArrayLength()));
            using var golden =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3HighColor.json")));
            var highColor = manifest.RootElement.GetProperty("thps3HighColor");
            Assert.Equal(3, highColor.GetProperty("pictures").GetArrayLength());
            foreach (var picture in highColor.GetProperty("pictures").EnumerateArray())
            {
                var index = picture.GetProperty("index").GetInt32();
                var expected = golden.RootElement.GetProperty("bitmaps")[index];
                var streams = picture.GetProperty("streams").EnumerateArray().ToArray();
                Assert.Equal(5, streams.Length);
                for (var slot = 0; slot < 5; slot++)
                {
                    var stored =
                        File.ReadAllBytes(Path.Combine(output, $"highcolor_{index:D2}/stream_{slot}.stored.bin"));
                    var decoded =
                        File.ReadAllBytes(Path.Combine(output, $"highcolor_{index:D2}/stream_{slot}.decoded.bin"));
                    Assert.Equal(expected.GetProperty("streams")[slot].GetProperty("storedSha256").GetString(),
                        Convert.ToHexStringLower(SHA256.HashData(stored)));
                    Assert.Equal(expected.GetProperty("streams")[slot].GetProperty("decodedSha256").GetString(),
                        Convert.ToHexStringLower(SHA256.HashData(decoded)));
                }

                using var image = Image.Load<Rgba32>(Path.Combine(output, $"highcolor_{index:D2}.png"));
                var rgba = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(rgba);
                Assert.Equal(expected.GetProperty("rgbaSha256").GetString(),
                    Convert.ToHexStringLower(SHA256.HashData(rgba)));
            }

            Assert.Equal(bytes, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void Thps1ExportPreservesAllMapRecordsAndMatchesIndependentBackgrounds()
    {
        WithSource((root, input, bytes) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcBitmapsCommand.Execute(input, output));
            using var manifest =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-bitmaps-manifest.json")));
            using var golden =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps1Screens.json")));
            var record = manifest.RootElement;
            Assert.Equal("thps-gbc", record.GetProperty("titleId").GetString());
            Assert.Equal(GbcThps1ScreenCatalog.SupportedSha256, record.GetProperty("sourceSha256").GetString());
            Assert.Equal(58, record.GetProperty("thps1Maps").GetArrayLength());
            Assert.Equal(53, record.GetProperty("thps1MetatilePrefixes").GetArrayLength());
            var expectedScreens = golden.RootElement.GetProperty("screens").EnumerateArray()
                .ToDictionary(screen => screen.GetProperty("mapIndex").GetInt32());
            var rasters = record.GetProperty("rasters").EnumerateArray().ToArray();
            Assert.Equal(expectedScreens.Count + 3, rasters.Length);
            foreach (var raster in rasters.Where(value => value.GetProperty("sourceKind").GetString() == "static-map"))
            {
                var expected = expectedScreens[raster.GetProperty("sourceIndex").GetInt32()];
                var path = Path.Combine(output, raster.GetProperty("path").GetString()!);
                using var image = Image.Load<Rgba32>(path);
                var rgba = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(rgba);
                Assert.Equal(expected.GetProperty("rgbaSha256").GetString(),
                    Convert.ToHexStringLower(SHA256.HashData(rgba)));
                Assert.Equal(expected.GetProperty("width").GetInt32(), image.Width);
                Assert.Equal(expected.GetProperty("height").GetInt32(), image.Height);
            }

            foreach (var prefix in record.GetProperty("thps1MetatilePrefixes").EnumerateArray())
            {
                var map = prefix.GetProperty("mapIndex").GetInt32();
                var data = File.ReadAllBytes(Path.Combine(output, $"maps/map_{map:D2}/metatile-prefix.bin"));
                Assert.Equal(
                    bytes.AsSpan(prefix.GetProperty("romOffset").GetInt32(), prefix.GetProperty("bytes").GetInt32())
                        .ToArray(), data);
                Assert.Equal(prefix.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(data)));
            }

            Assert.True(File.Exists(Path.Combine(output, "maps/map_02/map.stored.bin")));
            Assert.False(File.Exists(Path.Combine(output, "screen_02.png")));
            using var extraGolden = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps1ExtraScrolling.json")));
            var extra = record.GetProperty("thps1ExtraScrolling");
            Assert.Equal(3, extra.GetProperty("backgrounds").GetArrayLength());
            foreach (var context in extraGolden.RootElement.GetProperty("contexts").EnumerateArray())
            {
                var index = context.GetProperty("selector").GetInt32();
                var mapIndex = context.GetProperty("mapIndex").GetInt32();
                var name = $"scrolling_map_{mapIndex:D2}";
                var metadata = extra.GetProperty("backgrounds")[index];
                Assert.Equal(mapIndex, metadata.GetProperty("mapIndex").GetInt32());
                Assert.Equal(context.GetProperty("nativeC446").GetInt32(), metadata.GetProperty("nativeC446").GetInt32());
                foreach (var (file, field) in new[]
                         { ("tiles.bin", "tilesHex"), ("attributes.bin", "attributesHex"),
                             ("palette.raw.bin", "rawPaletteHex"), ("palette.bin", "effectivePaletteHex") })
                {
                    Assert.Equal(Convert.FromHexString(context.GetProperty(field).GetString()!),
                        File.ReadAllBytes(Path.Combine(output, "extra-scrolling", name, file)));
                }
                Assert.Equal(context.GetProperty("vramSha256").GetString(),
                    Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(output, "extra-scrolling", name, "physical-vram.bin")))));
                var raster = Assert.Single(rasters, value => value.GetProperty("sourceKind").GetString() == "extra-scrolling" &&
                    value.GetProperty("sourceIndex").GetInt32() == mapIndex);
                Assert.Equal(52 + index, raster.GetProperty("index").GetInt32());
                using var image = Image.Load<Rgba32>(Path.Combine(output, raster.GetProperty("path").GetString()!));
                var rgba = new byte[512 * 512 * 4];
                image.CopyPixelDataTo(rgba);
                Assert.Equal(context.GetProperty("rgbaSha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(rgba)));
            }
            foreach (var row in extra.GetProperty("sources").EnumerateArray())
            {
                var owned = row.GetProperty("source");
                var original = bytes.AsSpan(owned.GetProperty("romOffset").GetInt32(), owned.GetProperty("bytes").GetInt32()).ToArray();
                Assert.Equal(original, File.ReadAllBytes(Path.Combine(output, row.GetProperty("path").GetString()!)));
                Assert.Equal(owned.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(original)));
            }
            Assert.Equal(bytes, File.ReadAllBytes(input));
        }, "Tony Hawk's Pro Skater (2000-3, GBC - Final)");
    }

    [Fact]
    public void Thps2ExportKeepsRawAttributesOrderedUploadsAndIndependentImagePixels()
    {
        WithSource((root, input, bytes) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcBitmapsCommand.Execute(input, output));
            using var manifest =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-bitmaps-manifest.json")));
            using var golden =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps2Screens.json")));
            var record = manifest.RootElement;
            Assert.Equal("thps2-gbc", record.GetProperty("titleId").GetString());
            Assert.Equal(GbcThps2ScreenCatalog.SupportedSha256, record.GetProperty("sourceSha256").GetString());
            Assert.Equal(45, record.GetProperty("thps2Maps").GetArrayLength());
            var expected = golden.RootElement.GetProperty("screens").EnumerateArray()
                .ToDictionary(screen => screen.GetProperty("mapIndex").GetInt32());
            var rasters = record.GetProperty("rasters").EnumerateArray().ToArray();
            Assert.Equal(expected.Count + 1, rasters.Length);
            foreach (var raster in rasters.Where(raster =>
                         raster.GetProperty("sourceKind").GetString() == "static-map"))
            {
                using var image = Image.Load<Rgba32>(Path.Combine(output, raster.GetProperty("path").GetString()!));
                var rgba = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(rgba);
                Assert.Equal(
                    expected[raster.GetProperty("sourceIndex").GetInt32()].GetProperty("rgbaSha256").GetString(),
                    Convert.ToHexStringLower(SHA256.HashData(rgba)));
            }

            Assert.All(File.ReadAllBytes(Path.Combine(output, "maps/map_33/attributes.bin")),
                value => Assert.Equal((byte)0, value));
            Assert.All(File.ReadAllBytes(Path.Combine(output, "screen_33/effective-attributes.bin")),
                value => Assert.Equal((byte)4, value));
            var resources = record.GetProperty("thps2CompressedResources").EnumerateArray().ToArray();
            Assert.Equal([0, 3], resources.Select(resource => resource.GetProperty("index").GetInt32()));
            foreach (var resource in resources)
            {
                var selector = resource.GetProperty("index").GetInt32();
                var stored = File.ReadAllBytes(Path.Combine(output, $"compressed/resource_{selector:D2}.stored.bin"));
                Assert.Equal(
                    bytes.AsSpan(resource.GetProperty("romOffset").GetInt32(),
                        resource.GetProperty("storedBytes").GetInt32()).ToArray(), stored);
                var decoded = File.ReadAllBytes(Path.Combine(output, $"compressed/resource_{selector:D2}.decoded.bin"));
                Assert.Equal(resource.GetProperty("decodedBytes").GetInt32(), decoded.Length);
                Assert.Equal(resource.GetProperty("decodedSha256").GetString(),
                    Convert.ToHexStringLower(SHA256.HashData(decoded)));
            }

            foreach (var screen in record.GetProperty("thps2Screens").EnumerateArray())
            {
                var uploads = screen.GetProperty("uploads").EnumerateArray().ToArray();
                Assert.Equal(Enumerable.Range(0, uploads.Length),
                    uploads.Select(upload => upload.GetProperty("order").GetInt32()));
                foreach (var upload in uploads)
                {
                    var transfer = upload.GetProperty("transfer");
                    var order = upload.GetProperty("order").GetInt32();
                    var index = transfer.GetProperty("index").GetInt32();
                    var data = File.ReadAllBytes(Path.Combine(output, screen.GetProperty("name").GetString()!,
                        $"upload_{order:D2}_transfer_{index:D3}.bin"));
                    Assert.Equal(transfer.GetProperty("bytes").GetInt32(), data.Length);
                    Assert.Equal(transfer.GetProperty("sha256").GetString(),
                        Convert.ToHexStringLower(SHA256.HashData(data)));
                }
            }

            Assert.True(File.Exists(Path.Combine(output, "maps/map_01/map.stored.bin")));
            Assert.False(File.Exists(Path.Combine(output, "screen_01.png")));
            var highRaster = Assert.Single(rasters,
                raster => raster.GetProperty("sourceKind").GetString() == "high-color");
            Assert.Equal("highcolor_title.png", highRaster.GetProperty("path").GetString());
            using var highImage = Image.Load<Rgba32>(Path.Combine(output, "highcolor_title.png"));
            var highRgba = new byte[highImage.Width * highImage.Height * 4];
            highImage.CopyPixelDataTo(highRgba);
            Assert.Equal("d39db4fdd86c2c6b762c5758b74e7be7550088339a5d465fd0af25f4c0d0d11a",
                Convert.ToHexStringLower(SHA256.HashData(highRgba)));
            Assert.Equal(bytes.AsSpan(0x6434F, 132 * 32).ToArray(),
                File.ReadAllBytes(Path.Combine(output, "highcolor_title/palette-stream.bin")));
            Assert.Equal(132, record.GetProperty("thps2HighColor").GetProperty("paletteChunks").GetArrayLength());
            Assert.Equal(144, record.GetProperty("thps2HighColor").GetProperty("scanlines").GetArrayLength());
            Assert.Equal(bytes, File.ReadAllBytes(input));
        }, "Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)");
    }

    [Fact]
    public void FinalDestinationConflictPreventsAllEarlierPublication()
    {
        WithSource((root, input, bytes) =>
        {
            var output = Path.Combine(root, "export");
            Directory.CreateDirectory(Path.Combine(output, "gbc-bitmaps-manifest.json"));
            Assert.Equal(1, GbcBitmapsCommand.Execute(input, output));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal(bytes, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void ProtectsAdjacentOriginalAtFinalManifestPath()
    {
        WithSource((root, input, bytes) =>
        {
            var adjacent = Path.Combine(root, "gbc-bitmaps-manifest.json");
            File.WriteAllBytes(adjacent, [3, 1, 4]);
            Assert.Equal(1, GbcBitmapsCommand.Execute(input, root));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(new byte[] { 3, 1, 4 }, File.ReadAllBytes(adjacent));
            Assert.Equal(bytes, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void CancellationPrecedesInputAccess()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            GbcBitmapsCommand.Execute("absent.gbc", null, cancellation.Token));
    }

    private void WithSource(Action<string, string, byte[]> action,
        string build = "Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)")
    {
        var source = paths.FindGbcRom(build);
        Assert.SkipWhen(source == null, "GBC cartridge not available");
        var bytes = File.ReadAllBytes(source);
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-bitmaps-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "source.gbc");
            File.WriteAllBytes(input, bytes);
            action(root, input, bytes);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root, parent, "gbc-bitmaps-test-");
        }
    }
}
