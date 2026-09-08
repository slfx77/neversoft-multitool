using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcSpriteAnimationTests(TestPaths paths)
{
    [Theory]
    [InlineData("0x4160", 0, 32, 15, 0x0200, true)]
    [InlineData("0x408c", 0, 7, 3, 0x0200, false)]
    [InlineData("0x7004", 4, 12, 8, 0x0700, false)]
    public void LoopClampAndSpecialGroupExportDeduplicatedAnchoredSourceRasters(string clip, int context,
        int steps, int unique, int finalAccumulator, bool loop)
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcSpriteAnimationCommand.Execute(input, clip, context, 256, steps, output));
            using var document = Manifest(output);
            using var sourceGolden = LoadGolden("GbcThps3Sprites.json");
            var manifest = document.RootElement;
            Assert.Equal("thps3-gbc", manifest.GetProperty("titleId").GetString());
            Assert.Equal(Hash(original), manifest.GetProperty("sourceSha256").GetString());
            Assert.Equal(unique, manifest.GetProperty("rasters").GetArrayLength());
            Assert.Equal(steps, manifest.GetProperty("updates").GetArrayLength());
            Assert.Equal(unique + 6, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            Assert.Contains("every other input byte zero", manifest.GetProperty("inputPolicy").GetString());
            Assert.Contains("no frame duration", manifest.GetProperty("timingPolicy").GetString());
            Assert.Contains("deduplicated", manifest.GetProperty("canvasPolicy").GetString());
            Assert.False(manifest.TryGetProperty("fps", out _));
            Assert.Equal(loop, manifest.GetProperty("clip").GetProperty("loop").GetBoolean());
            var initial = new byte[27];
            initial[12] = (byte)context;
            Assert.Equal(initial, File.ReadAllBytes(Path.Combine(output, "initial-state.bin")));
            var final = File.ReadAllBytes(Path.Combine(output, "final-state.bin"));
            Assert.Equal(finalAccumulator, final[21] | (final[22] << 8));
            Assert.Equal((byte)context, final[12]);
            var canvas = manifest.GetProperty("canvas");
            var width = canvas.GetProperty("width").GetInt32();
            var height = canvas.GetProperty("height").GetInt32();
            Assert.Equal(-canvas.GetProperty("pixelOriginOffsetX").GetInt32(),
                canvas.GetProperty("objectAnchorX").GetInt32());
            Assert.Equal(-canvas.GetProperty("pixelOriginOffsetY").GetInt32(),
                canvas.GetProperty("objectAnchorY").GetInt32());
            var rasterPaths = new HashSet<string>();
            foreach (var raster in manifest.GetProperty("rasters").EnumerateArray())
            {
                var path = raster.GetProperty("path").GetString()!;
                Assert.True(rasterPaths.Add(path));
                using var png = Image.Load<Rgba32>(Path.Combine(output, path));
                Assert.Equal(width, png.Width);
                Assert.Equal(height, png.Height);
                var rgba = new byte[width * height * 4];
                png.CopyPixelDataTo(rgba);
                Assert.Equal(Hash(rgba), raster.GetProperty("canvasRgbaSha256").GetString());
                var layout = raster.GetProperty("originalLayout");
                var x = raster.GetProperty("canvasX").GetInt32();
                var y = raster.GetProperty("canvasY").GetInt32();
                var smallWidth = layout.GetProperty("pixelWidth").GetInt32();
                var smallHeight = layout.GetProperty("pixelHeight").GetInt32();
                Assert.Equal(
                    layout.GetProperty("pixelOriginOffsetX").GetInt32() -
                    canvas.GetProperty("pixelOriginOffsetX").GetInt32(), x);
                Assert.Equal(
                    layout.GetProperty("pixelOriginOffsetY").GetInt32() -
                    canvas.GetProperty("pixelOriginOffsetY").GetInt32(), y);
                var small = new byte[smallWidth * smallHeight * 4];
                for (var row = 0; row < smallHeight; row++)
                    rgba.AsSpan(((y + row) * width + x) * 4, smallWidth * 4).CopyTo(small.AsSpan(row * smallWidth * 4));
                // Expected isolated pixels come from the independent Python
                // sprite fixture, not a second production rendering call.
                var frame = sourceGolden.RootElement.GetProperty("contexts")[context].GetProperty("frames")[
                    raster.GetProperty("sourceFrameIndex").GetInt32()];
                var reference = frame.GetProperty("rasters").EnumerateArray().Single(value =>
                    value.GetProperty("flip").GetInt32() == raster.GetProperty("orientation").GetInt32());
                Assert.Equal(reference.GetProperty("rgbaSha256").GetString(), Hash(small));
                Assert.Equal(Hash(small), raster.GetProperty("isolatedRgbaSha256").GetString());
                for (var row = 0; row < height; row++)
                for (var column = 0; column < width; column++)
                    if (column < x || column >= x + smallWidth || row < y || row >= y + smallHeight)
                        Assert.Equal(new byte[4], rgba.AsSpan((row * width + column) * 4, 4).ToArray());
            }

            var index = 0;
            foreach (var update in manifest.GetProperty("updates").EnumerateArray())
            {
                Assert.Equal(index, update.GetProperty("index").GetInt32());
                Assert.Contains(update.GetProperty("rasterPath").GetString()!, rasterPaths);
                var state = update.GetProperty("after");
                var bytes = Convert.FromHexString(state.GetProperty("hex").GetString()!);
                Assert.Equal(27, bytes.Length);
                Assert.Equal((byte)context, bytes[12]);
                Assert.Equal(Hash(bytes), state.GetProperty("sha256").GetString());
                Assert.Equal((ulong)index + 2, state.GetProperty("commandOrdinal").GetUInt64());
                Assert.Equal(update.GetProperty("sourceFrameIndex").GetInt32(), bytes[10] | (bytes[11] << 8));
                index++;
            }

            foreach (var artifact in manifest.GetProperty("artifacts").EnumerateArray())
            {
                var bytes = File.ReadAllBytes(Path.Combine(output, artifact.GetProperty("path").GetString()!));
                Assert.Equal(bytes.Length, artifact.GetProperty("bytes").GetInt32());
                Assert.Equal(Hash(bytes), artifact.GetProperty("sha256").GetString());
            }

            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void RateZeroAtMaximumStepsKeepsOneSourceRasterAndEveryExplicitUpdate()
    {
        WithSource((root, input, _) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcSpriteAnimationCommand.Execute(input, "0x7004", 4, 0, 4096, output));
            using var manifest = Manifest(output);
            Assert.Equal(4096, manifest.RootElement.GetProperty("updates").GetArrayLength());
            Assert.Equal(1, manifest.RootElement.GetProperty("rasters").GetArrayLength());
            Assert.Single(Directory.GetFiles(Path.Combine(output, "frames")));
            Assert.Equal(0, manifest.RootElement.GetProperty("updates")[4095].GetProperty("clipFrameIndex").GetInt32());
        });
    }

    [Fact]
    public void InvalidDomainsAndALaterUnownedFrameRejectBeforeAnyPublication()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            foreach (var args in new[]
                     {
                         ("0x4011", 0, 256, 1), ("0x7004", -1, 256, 1), ("0x7004", 5, 256, 1),
                         ("0x7004", 4, -1, 1), ("0x7004", 4, 65536, 1), ("0x7004", 4, 256, 0),
                         ("0x7004", 4, 256, 4097), ("0xGG", 4, 256, 1), ("70000", 4, 256, 1),
                         ("0x7004", 2, 256, 7)
                     })
            {
                Assert.Equal(1,
                    GbcSpriteAnimationCommand.Execute(input, args.Item1, args.Item2, args.Item3, args.Item4, output));
                Assert.False(Directory.Exists(output));
            }

            // Group2 owns frames0..5, so failure above occurs only after six
            // valid prospective source frames have been considered.
            Assert.Equal(original, File.ReadAllBytes(input));
            original[^1] ^= 1;
            File.WriteAllBytes(input, original);
            Assert.Equal(1, GbcSpriteAnimationCommand.Execute(input, "0x7004", 4, 256, 1, output));
            Assert.False(Directory.Exists(output));
        });
    }

    [Fact]
    public void LateRasterPathAndAdjacentOriginalAreProtectedForTheWholePlan()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Directory.CreateDirectory(Path.Combine(output, "frames", "frame_0007_flip_00.png"));
            Assert.Equal(1, GbcSpriteAnimationCommand.Execute(input, "0x7004", 4, 256, 12, output));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            var adjacent = Path.Combine(root, "final-state.bin");
            File.WriteAllBytes(adjacent, [3, 2, 1]);
            Assert.Equal(1, GbcSpriteAnimationCommand.Execute(input, "0x7004", 4, 256, 12, root));
            Assert.Equal(new byte[] { 3, 2, 1 }, File.ReadAllBytes(adjacent));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void ParserAcceptsHexAndDecimalAndCancellationDoesNotCreateOutputs()
    {
        WithSource((root, input, _) =>
        {
            var output = Path.Combine(root, "export");
            var command = GbcSpriteAnimationCommand.Create();
            Assert.NotEmpty(command.Parse([input, "--clip", "0x7004"]).Errors);
            var parsed = command.Parse([input, "--clip", "28676", "--context", "4", "--steps", "1", "-o", output]);
            Assert.Empty(parsed.Errors);
            Assert.Equal(0, parsed.InvokeAsync().GetAwaiter().GetResult());
            using var manifest = Manifest(output);
            Assert.Equal(256, manifest.RootElement.GetProperty("selection").GetProperty("rate").GetInt32());
            var cancelled = Path.Combine(root, "cancelled");
            Assert.Throws<OperationCanceledException>(() => GbcSpriteAnimationCommand.Execute(input, "0x7004", 4, 256,
                1,
                cancelled, new CancellationToken(true)));
            Assert.False(Directory.Exists(cancelled));
        });
    }

    private static JsonDocument Manifest(string output)
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-sprite-animation-manifest.json")));
    }

    private JsonDocument LoadGolden(string name)
    {
        Assert.SkipWhen(paths.GoldenFilesDir == null, "Independent sprite golden unavailable");
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, name)));
    }

    private void WithSource(Action<string, string, byte[]> action)
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path == null, "THPS3 cartridge unavailable");
        var original = File.ReadAllBytes(path!);
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-sprite-animation-test-" + Guid.NewGuid().ToString("N"));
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
                || !Path.GetFileName(full).StartsWith("gbc-sprite-animation-test-", StringComparison.Ordinal)
                || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0
                || Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories)
                    .Any(directory => (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidOperationException("Unexpected sprite animation test cleanup path");
            Directory.Delete(full, true);
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}