using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Tests.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class P8SceneFileTests(TestPaths paths)
{
    [Fact]
    public void ObjectAnchorsAndTiledRectangleUseNativeProjectionAndTransparentPixels()
    {
        var file = Parse(Fixture());
        var level = file.Levels[0];
        Assert.Equal(50, level.TravelLength);
        Assert.Equal(2, level.Placements.Count);
        Assert.Equal(3000, level.Placements[1].Width);
        var render = P8SceneRenderer.Render(file, level, new P8SceneView(0, 0, 128, 160));
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, Pixel(render.Layers[0], 128, 63, 79));
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, Pixel(render.Layers[0], 128, 64, 79));
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, Pixel(render.Layers[2], 128, 96, 80));
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, Pixel(render.Layers[2], 128, 97, 80));
        Assert.Equal(new byte[] { 6, 7, 8, 255 }, Pixel(render.Composite, 128, 97, 80));
        Assert.Equal(new P8SceneBounds(63, 79, 160, 112), P8SceneRenderer.GetBounds(file, level));
    }

    [Fact]
    public void ExplicitEmptyLogicalImageUsesAuthoredColorWithoutInventingASprite()
    {
        var resources = Fixture();
        resources[99] = [];
        var file = Parse(resources);
        Assert.True(file.Images.Single(image => image.Slot == 2).Missing);
        var render = P8SceneRenderer.Render(file, file.Levels[0], new P8SceneView(96, 80, 64, 32));
        Assert.Equal(new byte[] { 32, 64, 128, 255 }, Pixel(render.Layers[2], 64, 0, 0));
        Assert.Equal(new byte[] { 32, 64, 128, 255 }, Pixel(render.Layers[2], 64, 63, 31));
    }

    [Fact]
    public void ThreePieceCapsUseAdjacentLogicalImagesAndAuthoredRiseOverRun()
    {
        var resources = Fixture();
        resources[95][20] = 5;
        resources[95] = [.. resources[95], 2, 1];
        var middle = InfospaceImageBankTests.Body(2, 2, [255, 0, 255, 255, 0, 0], [0x11, 0x11]);
        var left = InfospaceImageBankTests.Body(1, 1, [255, 0, 255, 0, 255, 0], [0x10]);
        var right = InfospaceImageBankTests.Body(1, 1, [255, 0, 255, 0, 0, 255], [0x10]);
        resources[99] = InfospaceImageBankTests.Bank(middle, left, right);
        resources[104] = Words(0, middle.Length + 2, middle.Length + left.Length + 4);
        var file = Parse(resources);
        var render = P8SceneRenderer.Render(file, file.Levels[0], new P8SceneView(96, 80, 64, 32));
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, Pixel(render.Layers[2], 64, 0, 0));
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, Pixel(render.Layers[2], 64, 1, 0));
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, Pixel(render.Layers[2], 64, 63, 31));
    }

    [Fact]
    public void AuthoredThirtyDegreeSlopeUsesColoredInteriorAndLeavesUpperLeftEmpty()
    {
        var resources = Fixture();
        resources[95][20] = 3;
        resources[95] = [.. resources[95], 6];
        var file = Parse(resources);
        var render = P8SceneRenderer.Render(file, file.Levels[0], new P8SceneView(96, 80, 65, 34));
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, Pixel(render.Layers[2], 65, 1, 1));
        Assert.Equal(new byte[] { 32, 64, 128, 255 }, Pixel(render.Layers[2], 65, 64, 1));
    }

    [Fact]
    public void OverviewPixelsMatchTheDeclaredIntegerSampleGrid()
    {
        var file = Parse(Fixture());
        var level = file.Levels[0];
        var bounds = P8SceneRenderer.GetBounds(file, level);
        var native = P8SceneRenderer.Render(file, level,
            new P8SceneView(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top));
        var view = P8SceneRenderer.Overview(bounds, 64);
        Assert.Equal(2, view.Scale);
        var overview = P8SceneRenderer.Render(file, level, view);
        for (var y = 0; y < view.Height; y++)
        {
            for (var x = 0; x < view.Width; x++)
            {
                Assert.Equal(Pixel(native.Composite, bounds.Right - bounds.Left, x * view.Scale, y * view.Scale),
                Pixel(overview.Composite, view.Width, x, y));
            }
        }
    }

    [Fact]
    public void OutOfRangeDecorationReferenceRejectsInsteadOfBecomingAnEmptySlot()
    {
        var resources = Fixture();
        resources[109] = [0, 2, 0, 2, 0, 6, 1, 0, 1, 5, 0, 0];
        var file = Parse(resources);
        Assert.Throws<InvalidDataException>(() => P8SceneRenderer.GetBounds(file, file.Levels[0]));
    }

    [Fact]
    public void TruncatedPlacementsBadSectionOffsetsAndResourceBudgetReject()
    {
        var resources = Fixture();
        resources[86] = resources[86][..^1];
        Assert.Throws<InvalidDataException>(() => Parse(resources));
        resources = Fixture();
        resources[76][5] = 11;
        Assert.Throws<InvalidDataException>(() => Parse(resources));
        resources = Fixture();
        resources[76] = new byte[2 * 1024 * 1024 + 1];
        Assert.Throws<InvalidDataException>(() => Parse(resources));
        resources = Fixture();
        resources[256] = [];
        Assert.Throws<InvalidDataException>(() => Parse(resources));
    }

    [Fact]
    public void AggregateDecodedPixelBudgetIsSharedAcrossImageBanks()
    {
        var resources = Fixture();
        // Ten separately decoded slots would retain twenty million pixels.
        // Each valid bank contains two compact one-color RLE images.
        var singleColor =
            InfospaceImageBankTests.Body(1024, 1024, [255, 0, 0], [0, .. Enumerable.Repeat((byte)127, 8192)]);
        var bank = InfospaceImageBankTests.Bank(singleColor, singleColor);
        var table = Words(0, singleColor.Length + 2);
        resources[96] = bank;
        resources[101] = table;
        resources[106] = Ints(Enumerable.Repeat(96, 10).ToArray());
        resources[107] = Ints(Enumerable.Repeat(101, 10).ToArray());
        var error = Assert.Throws<InvalidDataException>(() => Parse(resources));
        Assert.Contains("decoded-pixel bounds", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("res.raw")]
    [InlineData("res2.raw")]
    public void OriginalJarAcceptsUnnumberedAndNumberedResourceArchives(string name)
    {
        var directory = Path.Combine(Path.GetTempPath(), "p8-archive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "original.jar");
            WriteJar(path, Fixture(), rawName: name);
            Assert.Equal(5, P8SceneFile.Read(path).Levels.Count);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void DuplicateCanvasEntriesFailWithControlledInvalidDataException()
    {
        var directory = Path.Combine(Path.GetTempPath(), "p8-canvas-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "original.jar");
            WriteJar(path, Fixture(), true);
            Assert.Throws<InvalidDataException>(() => P8SceneFile.Read(path));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void ImportedP8_All88PackagesHave440LevelsAndIndependentTypedCensus()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var supported = 0;
        var unsupported = 0;
        var levels = 0;
        var strips = 0;
        var segments = 0;
        var events = 0;
        var placements = 0;
        var logical = 0;
        var physical = 0;
        var pixels = 0;
        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var generatedHashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var generatedPixels = 0;
        foreach (var variant in catalog.RootElement.GetProperty("variants").EnumerateArray())
        {
            if (variant.GetProperty("status").GetString() != "imported" ||
                variant.GetProperty("title").GetProperty("id").GetString() != "thp8-j2me")
            {
                continue;
            }

            var path = Path.Combine(root, variant.GetProperty("outputPath").GetString()!, "original.jar");
            P8SceneFile file;
            try
            {
                file = P8SceneFile.Read(path);
            }
            catch (InvalidDataException)
            {
                unsupported++;
                continue;
            }

            supported++;
            levels += file.Levels.Count;
            logical += file.Images.Count;
            physical += file.Images.Count(image => !image.Missing);
            pixels += file.Images.Sum(image => image.Width * image.Height);
            var projections = new Dictionary<int, int>
            {
                [96] = 24000,
                [128] = 12000,
                [130] = 12000,
                [132] = 12000,
                [176] = 8727,
                [208] = 8727,
                [240] = 6400,
                [320] = 6400,
                [352] = 4363
            };
            Assert.Equal(projections[file.ViewportWidth], file.Projection);
            hashes.Add(Path.GetFileName(Path.GetDirectoryName(path))!, TypedHash(file));
            foreach (var generated in file.GeneratedSlopeImages)
            {
                Assert.Contains(file.Images,
                    image => image.Slot == generated.Slot && image.Id == generated.Id && image.Missing);
                Assert.Equal(file.ResourceBase + 14, generated.DefinitionResourceId);
                Assert.Equal(
                    file.ObjectTypes.Single(type => type.Layer == generated.Slot && type.Id == generated.Id).Offset,
                    generated.DefinitionOffset);
                generatedPixels += generated.Width * generated.Height;
                generatedHashes.Add(Path.GetFileName(Path.GetDirectoryName(path)) + $"/{generated.Slot}/{generated.Id}",
                    generated.RgbaSha256);
            }

            foreach (var image in file.Images)
            {
                for (var pixel = 3; pixel < image.Pixels.Length; pixel += 4)
                {
                    Assert.True(image.Pixels[pixel] is 0 or 255);
                }
            }

            foreach (var level in file.Levels)
            {
                strips += level.Strips.Count;
                segments += level.Strips.Sum(strip => strip.Segments.Count);
                events += level.Strips.Sum(strip => strip.Events.Count);
                placements += level.Placements.Count;
                var bounds = P8SceneRenderer.GetBounds(file, level);
                P8SceneRenderer.Preflight(file, level, P8SceneRenderer.Overview(bounds));
            }
        }

        Assert.Equal((88, 0, 440, 1496, 72424, 17336, 35455, 16128, 6899, 9671168),
            (supported, unsupported, levels, strips, segments, events, placements, logical, physical, pixels));
        var canonical = string.Join('\n', hashes.Select(pair => pair.Key + "\t" + pair.Value));
        Assert.Equal("52751859f05ebf5d9ec44ce5864d5257c4cf94a0a96f3e8d32d4da40fb40da75",
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));
        Assert.Equal(51, generatedHashes.Count);
        Assert.Equal(19188, generatedPixels);
        var generatedCanonical = string.Join('\n', generatedHashes.Select(pair => pair.Key + "\t" + pair.Value));
        Assert.Equal("d67808e21e367249941fe9339126e574707e26dbb080852acdf718d2ee0b61d5",
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(generatedCanonical))));
    }

    [Fact]
    public void ReducedLayoutRequiresInspectedClassAndExplicitlyAbsentLayerZero()
    {
        var reference = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (J2ME - Variants)", "Variants",
            "2fc6eb3516d45087f7c08263b21b2c6b2f6c158d710b5cb1cd9ae1773e5808ee", "original.jar");
        Assert.SkipWhen(!File.Exists(reference), "Mobile corpus unavailable.");
        using var source = ZipFile.OpenRead(reference);
        using var canvasStream = source.GetEntry("a.class")!.Open();
        using var buffer = new MemoryStream();
        canvasStream.CopyTo(buffer);
        var canvas = buffer.ToArray();
        var directory = Path.Combine(Path.GetTempPath(), "p8-reduced-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var original = Fixture();
            var resources = Enumerable.Range(76, 5).ToDictionary(id => id, id => original[id]);
            resources[73] = original[73];
            resources[74] = original[74];
            for (var level = 0; level < 5; level++)
            {
                resources[81 + level] = original[86];
            }

            resources[86] =
                Ints(Enumerable.Range(0, 25).Select(index => index % 5 == 2 ? 81 + index / 5 : -1).ToArray());
            resources[87] = original[92];
            resources[88] = original[93];
            resources[89] = original[94];
            resources[90] = original[95];
            resources[91] = original[99];
            resources[92] = original[104];
            resources[99] = Ints(-1, -1, 91, -1, -1, -1, -1, -1, -1, -1);
            resources[100] = Ints(-1, -1, 92, -1, -1, -1, -1, -1, -1, -1);
            resources[101] = original[108];
            resources[102] = original[109];
            var validPath = Path.Combine(directory, "valid.jar");
            WriteJar(validPath, resources, canvasBytes: canvas);
            var file = P8SceneFile.Read(validPath);
            Assert.Equal(5, file.Levels.Count);
            Assert.DoesNotContain(file.Images, image => image.Slot == 0);
            Assert.All(file.Levels,
                level => Assert.All(level.Placements, placement => Assert.Equal(2, placement.Layer)));
            P8SceneRenderer.Preflight(file, file.Levels[0], new P8SceneView(0, 0, 128, 116));

            // The identical resource shape cannot establish which slope renderer applies.
            Assert.Throws<InvalidDataException>(() => Parse(resources));
            var unknownPath = Path.Combine(directory, "unknown.jar");
            WriteJar(unknownPath, resources);
            Assert.Throws<InvalidDataException>(() => P8SceneFile.Read(unknownPath));

            resources[99] = Ints(91, -1, 91, -1, -1, -1, -1, -1, -1, -1);
            resources[100] = Ints(92, -1, 92, -1, -1, -1, -1, -1, -1, -1);
            var invalidPath = Path.Combine(directory, "invalid.jar");
            WriteJar(invalidPath, resources, canvasBytes: canvas);
            var error = Assert.Throws<InvalidDataException>(() => P8SceneFile.Read(invalidPath));
            Assert.Contains("layer-zero image bank", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static string TypedHash(P8SceneFile file)
    {
        JsonElement Manifest(P8Level level, P8Environment environment)
        {
            return JsonSerializer.SerializeToElement(
                new P8SceneManifest("", "", file.ResourceBase, file.ViewportWidth, file.ViewportHeight, file.Projection,
                    new P8SceneBounds(0, 0, 1, 1), new P8SceneView(0, 0, 1, 1), file.Scales, file.EnabledLayers,
                    file.ObjectTypes, file.Images,
                    environment, level, []), P8SceneJsonContext.Default.P8SceneManifest);
        }

        var first = Manifest(file.Levels[0], file.Environments[0]);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            void Write(JsonElement value)
            {
                if (value.ValueKind == JsonValueKind.Object)
                {
                    writer.WriteStartObject();
                    foreach (var property in value.EnumerateObject().OrderBy(item => item.Name, StringComparer.Ordinal))
                    {
                        writer.WritePropertyName(property.Name);
                        Write(property.Value);
                    }

                    writer.WriteEndObject();
                }
                else if (value.ValueKind == JsonValueKind.Array)
                {
                    writer.WriteStartArray();
                    foreach (var item in value.EnumerateArray())
                    {
                        Write(item);
                    }

                    writer.WriteEndArray();
                }
                else
                {
                    value.WriteTo(writer);
                }
            }

            writer.WriteStartObject();
            foreach (var key in new[]
                     {
                         "enabledLayers", "environments", "images", "levels", "objectTypes", "resourceBase", "scales"
                     })
            {
                writer.WritePropertyName(key);
                if (key == "environments")
                {
                    writer.WriteStartArray();
                    foreach (var environment in file.Environments)
                    {
                        Write(Manifest(file.Levels[0], environment).GetProperty("environment"));
                    }

                    writer.WriteEndArray();
                }
                else if (key == "levels")
                {
                    writer.WriteStartArray();
                    foreach (var level in file.Levels)
                    {
                        Write(Manifest(level, file.Environments[level.Environment]).GetProperty("level"));
                    }

                    writer.WriteEndArray();
                }
                else
                {
                    Write(first.GetProperty(key));
                }
            }

            writer.WriteEndObject();
        }

        return Convert.ToHexStringLower(SHA256.HashData(stream.ToArray()));
    }

    internal static P8SceneFile Parse(Dictionary<int, byte[]> resources)
    {
        return P8SceneFile.Parse(resources, 128, 160, 12000);
    }

    internal static Dictionary<int, byte[]> Fixture()
    {
        var result = new Dictionary<int, byte[]>();
        for (var level = 0; level < 5; level++)
        {
            result[76 + level] = [0, 1, 1, 0, 0, 12, 0, 20, 0, 20, 0, 20, 0, 0, 0, 0, 0, 0, 0, 0];
        }

        result[73] = [];
        result[74] = [];
        result[81] = [0, 0, 0, 0, 0];
        result[86] = [128, 0, 150, 0, 0, 1, 44, 0, 150];
        var layers = Enumerable.Repeat(-1, 25).ToArray();
        layers[0] = 81;
        layers[2] = 86;
        result[91] = Ints(layers);
        result[92] = Ints(76, 77, 78, 79, 80);
        result[93] = Words(0, 0, 256, 256, 256, 256, 256, 256, 256, 256, 256, 256);
        result[94] = [1, 2, 3, 6, 7, 8];
        result[95] = [0, 10, 0, 13, 0, 14, 0, 17, 0, 18, 1, 0, 19, 0, 1, 0, 20, 0, 0, 0, 1, 32, 64, 128];
        result[96] =
            InfospaceImageBankTests.Bank(InfospaceImageBankTests.Body(2, 2, [255, 0, 255, 255, 0, 0], [0x11, 0x11]));
        result[99] = result[96];
        result[101] = [0, 0];
        result[104] = [0, 0];
        result[106] = Ints(96, -1, 99, -1, -1, -1, -1, -1, -1, -1);
        result[107] = Ints(101, -1, 104, -1, -1, -1, -1, -1, -1, -1);
        result[108] = [0, 1, 1, 1, 0, 0];
        result[109] = [0, 2, 1, 2, 0, 0];
        return result;
    }

    internal static void WriteJar(string path, Dictionary<int, byte[]> resources, bool duplicateCanvas = false,
        string rawName = "res.raw", byte[]? canvasBytes = null)
    {
        using var jar = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var manifest = jar.CreateEntry("META-INF/MANIFEST.MF").Open())
        {
            manifest.Write("Manifest-Version: 1.0\r\nMIDlet-Name: Synthetic P8\r\n"u8);
        }

        for (var index = 0; index < (duplicateCanvas ? 2 : 1); index++)
        {
            using var stream = jar.CreateEntry("a.class").Open();
            stream.Write(canvasBytes ?? P8CanvasMetricsTests.ClassFile([0x11, 0, 128], [0x11, 0, 128]));
        }

        var header = 5 + resources.Count * 10;
        var data = new byte[header + resources.Sum(pair => pair.Value.Length)];
        BinaryPrimitives.WriteInt32BigEndian(data, data.Length - 4);
        data[4] = (byte)resources.Count;
        var cursor = 0;
        var row = 0;
        foreach (var (id, bytes) in resources.OrderBy(pair => pair.Key))
        {
            var position = 5 + row++ * 10;
            data[position] = (byte)id;
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(position + 2), cursor);
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(position + 6), bytes.Length);
            bytes.CopyTo(data, header + cursor);
            cursor += bytes.Length;
        }

        using var raw = jar.CreateEntry(rawName).Open();
        raw.Write(data);
    }

    private static byte[] Ints(params int[] values)
    {
        var result = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(i * 4), values[i]);
        }

        return result;
    }

    private static byte[] Words(params int[] values)
    {
        var result = new byte[values.Length * 2];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(i * 2), (ushort)values[i]);
        }

        return result;
    }

    private static byte[] Pixel(byte[] pixels, int width, int x, int y)
    {
        return pixels.AsSpan((y * width + x) * 4, 4).ToArray();
    }
}