using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Rendering.Level2d;
using NeversoftMultitool.Tests.Helpers;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcMapCopiesCommandTests(TestPaths paths)
{
    [Fact]
    public void DefaultExportContainsAllTwentyOneSourceContextsAndOriginalMapHashes()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcMapCopiesCommand.Execute(input, outputDirectory: output,
                token: TestContext.Current.CancellationToken));
            Verify(output, original, null);
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    public void SelectedLiteralAndGeneratedContextsRetainTheirOriginalIdentityAndNoOtherPreview(int index)
    {
        WithSource((root, input, original) =>
        {
            var token = TestContext.Current.CancellationToken;
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcMapCopiesCommand.Execute(input, index, output, token));
            Verify(output, original, index);
            Assert.Equal(2, Directory.GetFiles(output, "*.png", SearchOption.AllDirectories).Length);

            var levels = GbcLevel2DSource.LoadLevels(original, token);
            var contexts = levels.SelectMany(level => level.MapCopyStates).ToArray();
            Assert.Equal(Enumerable.Range(0, 21), contexts.Select(state => state.MapCopyContext!.Value).Order());
            var selectedLevel = levels[index == 0 ? 1 : 2];
            var selected = Assert.Single(selectedLevel.MapCopyStates, state => state.MapCopyContext == index);
            Assert.Equal(index == 20, selected.IsGeneratedCopy);
            Assert.EndsWith($"_copy_{index:D2}{GbcLevel2DSource.EntrySuffix}", selected.EntryName);

            var contextDirectory = Path.Combine(output, $"context_{index:D2}");
            var export = Path.Combine(root, "selected-map.png");
            selected.WritePng(Level2DLayer.Art, export, [input], token);
            using var actual = Image.Load<Rgba32>(export);
            using var expected = Image.Load<Rgba32>(Path.Combine(contextDirectory, "background.png"));
            var actualPixels = new byte[actual.Width * actual.Height * 4];
            var expectedPixels = new byte[expected.Width * expected.Height * 4];
            actual.CopyPixelDataTo(actualPixels);
            expected.CopyPixelDataTo(expectedPixels);
            Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
            Assert.Equal(expectedPixels, actualPixels);

            var diagnostic = selected.Render(Level2DLayer.CollisionDiagnostic, token);
            Assert.NotNull(diagnostic);
            using var collision = Image.Load<Rgba32>(Path.Combine(contextDirectory, "collision-diagnostic.png"));
            var collisionPixels = new byte[collision.Width * collision.Height * 4];
            collision.CopyPixelDataTo(collisionPixels);
            Assert.Equal(collisionPixels, diagnostic.Value.Rgba);
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void LastDestinationConflictPreventsAllEarlierPublication()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Directory.CreateDirectory(Path.Combine(output, "gbc-map-copies-manifest.json"));
            Assert.Equal(1, GbcMapCopiesCommand.Execute(input, 1, output, TestContext.Current.CancellationToken));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void AdjacentOriginalAtManifestPathIsProtectedBeforePublication()
    {
        WithSource((root, input, original) =>
        {
            var adjacent = Path.Combine(root, "gbc-map-copies-manifest.json");
            byte[] preserved = [2, 7, 1, 8];
            File.WriteAllBytes(adjacent, preserved);
            Assert.Equal(1, GbcMapCopiesCommand.Execute(input, 1, root, TestContext.Current.CancellationToken));
            Assert.Equal(preserved, File.ReadAllBytes(adjacent));
            Assert.Equal(original, File.ReadAllBytes(input));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
        });
    }

    [Fact]
    public void UnknownCartridgeAndOutOfRangeSelectorsCreateNoExport()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            foreach (var context in new[] { -1, 21, int.MaxValue })
            {
                Assert.Equal(1, GbcMapCopiesCommand.Execute(input, context, output, TestContext.Current.CancellationToken));
                Assert.False(Directory.Exists(output));
                Assert.Equal(original, File.ReadAllBytes(input));
            }

            original[^1] ^= 1;
            File.WriteAllBytes(input, original);
            Assert.Equal(1, GbcMapCopiesCommand.Execute(input, 0, output, TestContext.Current.CancellationToken));
            Assert.False(Directory.Exists(output));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void CancellationPrecedesInputAccess()
    {
        var cancelled = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() =>
            GbcMapCopiesCommand.Execute("absent.gbc", token: cancelled));
    }

    private void Verify(string output, byte[] rom, int? selected)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-map-copies-manifest.json")));
        using var golden = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3MapCopy.json")));
        using var initialGolden = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3Levels.json")));
        var root = manifest.RootElement;
        var reference = golden.RootElement;
        Assert.Equal(1, I(root, "schemaVersion"));
        Assert.Equal("thps3-gbc", S(root, "titleId"));
        Assert.Equal(S(reference, "romSha256"), S(root, "romSha256"));
        Assert.Equal("source.gbc", S(root, "inputName"));
        if (selected is null)
        {
            Assert.Equal(JsonValueKind.Null, root.GetProperty("selectedContext").ValueKind);
        }
        else
        {
            Assert.Equal(selected.Value, I(root, "selectedContext"));
        }

        Assert.Contains("isolated source-map previews", S(root, "scope"));
        Assert.Contains("not a restored game state", S(root, "statePolicy"));
        Assert.Equal(32 * 1024 * 1024, I(root, "exportByteLimit"));
        var artifacts = root.GetProperty("artifacts").EnumerateArray().ToArray();
        var names = artifacts.Select(value => S(value, "path")).Append("gbc-map-copies-manifest.json").ToArray();
        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(names.Order(StringComparer.Ordinal), Directory.GetFiles(output, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(output, path).Replace('\\', '/')).Order(StringComparer.Ordinal));
        var total = 0;
        foreach (var artifact in artifacts)
        {
            var bytes = File.ReadAllBytes(Path.Combine(output, S(artifact, "path")));
            Assert.Equal(I(artifact, "bytes"), bytes.Length);
            Assert.Equal(S(artifact, "sha256"), Hash(bytes));
            total += bytes.Length;
        }

        Assert.True(total + new FileInfo(Path.Combine(output, "gbc-map-copies-manifest.json")).Length <= I(root, "exportByteLimit"));
        var sources = root.GetProperty("sources").EnumerateArray().ToArray();
        foreach (var source in sources)
        {
            var offset = I(source, "romOffset");
            var bytes = I(source, "bytes");
            var raw = File.ReadAllBytes(Path.Combine(output, S(source, "path")));
            Assert.Equal(rom.AsSpan(offset, bytes).ToArray(), raw);
            Assert.Equal(S(source, "sha256"), Hash(raw));
            Assert.Equal(I(source, "bank") == 0 ? I(source, "address") :
                I(source, "bank") * 16384 + I(source, "address") - 0x4000, offset);
        }

        foreach (var expected in reference.GetProperty("sourceEvidence").EnumerateArray())
        {
            Assert.Contains(sources, value => I(value, "romOffset") == I(expected, "romOffset") &&
                I(value, "bytes") == I(expected, "bytes") && S(value, "sha256") == S(expected, "sha256"));
        }

        foreach (var descriptor in reference.GetProperty("descriptors").EnumerateArray())
        {
            var expected = descriptor.GetProperty("source");
            Assert.Contains(sources, value => I(value, "romOffset") == I(expected, "romOffset") &&
                I(value, "bytes") == I(expected, "bytes") && S(value, "sha256") == S(expected, "sha256"));
        }

        Assert.Equal(20, root.GetProperty("descriptors").GetArrayLength());
        Assert.Equal(53, root.GetProperty("generatedDescriptors").GetArrayLength());
        Assert.Equal(0xC9D2, I(root.GetProperty("generatedProgram"), "descriptorAddress"));
        Assert.Equal(0x4255, I(root.GetProperty("generatedProgram").GetProperty("schedulerCall"), "address"));
        foreach (var descriptor in root.GetProperty("descriptors").EnumerateArray())
        {
            var expected = reference.GetProperty("descriptors")[I(descriptor, "index")];
            Assert.Equal(S(expected, "rawHex"), S(descriptor, "rawHex"));
            Assert.Equal(expected.GetProperty("levels")[0].GetInt32(), I(descriptor, "levelIndex"));
            var alias = descriptor.GetProperty("triggerAlias");
            Assert.Equal(expected.TryGetProperty("triggerAlias", out _), alias.ValueKind != JsonValueKind.Null);
        }

        foreach (var owner in root.GetProperty("levelOwners").EnumerateArray())
        {
            var metadata = owner.GetProperty("metadata");
            var expected = initialGolden.RootElement.GetProperty("levels")[I(metadata, "index")];
            Assert.Equal(S(expected, "name"), S(metadata, "name"));
            Assert.Equal(S(expected, "descriptorHex"), Convert.ToHexStringLower(
                File.ReadAllBytes(Path.Combine(output, S(owner.GetProperty("descriptor"), "path")))));
            foreach (var role in new[] { "palette", "visualDictionary", "collisionDictionary" })
            {
                Assert.Equal(S(expected.GetProperty(role), "sha256"), S(owner.GetProperty(role), "sha256"));
            }

            var streams = owner.GetProperty("streams").EnumerateArray().ToArray();
            Assert.Equal(8, streams.Length);
            foreach (var stream in streams)
            {
                var source = stream.GetProperty("source");
                var original = expected.GetProperty("streams")[I(stream, "slot")];
                Assert.Equal(I(original, "romOffset"), I(source, "romOffset"));
                Assert.Equal(I(original, "bytes"), I(source, "bytes"));
                Assert.Equal(S(original, "sha256"), S(source, "sha256"));
                Assert.Contains(sources, value => S(value, "path") == S(source, "path"));
            }
        }

        var contexts = root.GetProperty("contexts").EnumerateArray().ToArray();
        Assert.Equal(selected is null ? Enumerable.Range(0, 21) : new[] { selected.Value }, contexts.Select(value => I(value, "index")));
        Assert.Equal(contexts.Select(value => I(value, "levelIndex")).Distinct().Order(),
            root.GetProperty("levelOwners").EnumerateArray().Select(value => I(value.GetProperty("metadata"), "index")));
        foreach (var context in contexts)
        {
            var index = I(context, "index");
            var expected = reference.GetProperty("resultingAuthoredRasters")[index];
            var level = I(context, "levelIndex");
            var initialExpected = initialGolden.RootElement.GetProperty("levels")[level];
            Assert.Equal(I(expected, "level"), level);
            Assert.Equal(index == 20 ? "generatedDescriptorSequence" : "authoredDescriptor", S(context, "kind"));
            Assert.Equal(I(expected, "widthMetatiles"), I(context, "widthMetatiles"));
            Assert.Equal(I(expected, "heightMetatiles"), I(context, "heightMetatiles"));
            Assert.Equal($"context_{index:D2}", S(context, "directory"));
            var folder = Path.Combine(output, S(context, "directory"));
            var initialState = reference.GetProperty("states").EnumerateArray().Single(value => S(value, "id") == $"level{level}");
            Assert.Equal(Convert.FromHexString(S(initialState, "wramHex")), File.ReadAllBytes(Path.Combine(folder, "initial-wram.bin")));
            Assert.Equal(S(initialState, "sha256"), S(context, "initialWramSha256"));
            Assert.Equal(S(initialExpected, "visualMapSha256"), Hash(File.ReadAllBytes(Path.Combine(folder, "initial-visual-map-u16le.bin"))));
            Assert.Equal(S(initialExpected, "collisionMapSha256"), Hash(File.ReadAllBytes(Path.Combine(folder, "initial-collision-map-u8.bin"))));
            Assert.Equal(S(expected, "visualMapU16LeSha256"), Hash(File.ReadAllBytes(Path.Combine(folder, "visual-map-u16le.bin"))));
            Assert.Equal(S(expected, "collisionMapSha256"), Hash(File.ReadAllBytes(Path.Combine(folder, "collision-map-u8.bin"))));
            var calls = index == 20
                ? reference.GetProperty("dynamicProducer").GetProperty("calls").EnumerateArray().ToArray()
                : reference.GetProperty("cases").EnumerateArray().Where(value => S(value, "name") == $"authored{index}").ToArray();
            var steps = context.GetProperty("steps").EnumerateArray().ToArray();
            Assert.Equal(index == 20 ? 53 : 1, steps.Length);
            Assert.Equal(calls.Length, steps.Length);
            Assert.Equal(calls.SelectMany(value => Convert.FromHexString(S(value, "descriptorHex"))).ToArray(),
                File.ReadAllBytes(Path.Combine(folder, "descriptors.bin")));
            for (var ordinal = 0; ordinal < steps.Length; ordinal++)
            {
                var step = steps[ordinal];
                var call = calls[ordinal];
                Assert.Equal(ordinal, I(step, "ordinal"));
                Assert.Equal(S(call, "descriptorHex"), S(step, "descriptorHex"));
                Assert.Equal(index == 20, step.GetProperty("installsGeneratedDescriptor").GetBoolean());
                Assert.Equal(index == 20 ? 0xC9D2 : I(reference.GetProperty("descriptors")[index].GetProperty("source"), "cpuAddress"),
                    I(step, "descriptorAddress"));
                Assert.Equal(I(call, "cellCount"), I(step, "cellCount"));
                Assert.Equal(S(call, "beforeWramSha256"), S(step, "beforeWramSha256"));
                Assert.Equal(S(call, "afterWramSha256"), S(step, "afterWramSha256"));
                Assert.Equal(1, I(step, "initialWramBank"));
                Assert.Equal(1, I(step, "finalWramBank"));
                Assert.Equal(2, I(step, "stackPointerDelta"));
                foreach (var name in new[] { "A", "F", "BC", "DE", "HL" })
                {
                    Assert.Equal(I(call.GetProperty("returned"), name), I(step.GetProperty("returnedRegisters"), name.ToLowerInvariant()));
                }

                var packed = Convert.FromHexString(S(call, "actionsHex"));
                var actions = step.GetProperty("actions").EnumerateArray().ToArray();
                Assert.Equal(packed.Length / 7, actions.Length);
                for (var actionIndex = 0; actionIndex < actions.Length; actionIndex++)
                {
                    var bytes = packed.AsSpan(actionIndex * 7, 7);
                    var action = actions[actionIndex];
                    Assert.Equal(new[] { "SelectWramBank", "ReadMapByte", "WriteMapByte" }[bytes[0]], S(action, "kind"));
                    Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(bytes[1..]), I(action, "instructionAddress"));
                    Assert.Equal(bytes[3], I(action, "bank"));
                    Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]), I(action, "address"));
                    Assert.Equal(bytes[6], I(action, "value"));
                }
            }

            var finalHash = S(calls[^1], "afterWramSha256");
            Assert.Equal(finalHash, S(context, "resultingWramSha256"));
            Assert.Equal(finalHash, Hash(File.ReadAllBytes(Path.Combine(folder, "resulting-wram.bin"))));
            var rasters = context.GetProperty("rasters").EnumerateArray().ToArray();
            Assert.Equal(2, rasters.Length);
            foreach (var raster in rasters)
            {
                var collision = S(raster, "kind") == "resultingCollisionDiagnostic";
                Assert.Equal($"context_{index:D2}/" + (collision ? "collision-diagnostic.png" : "background.png"), S(raster, "path"));
                var bytes = File.ReadAllBytes(Path.Combine(output, S(raster, "path")));
                Assert.Equal(I(expected, "widthMetatiles") * 16, I(raster, "width"));
                Assert.Equal(I(expected, "heightMetatiles") * 16, I(raster, "height"));
                Assert.Equal(S(expected, collision ? "collisionDiagnosticRgbaSha256" : "backgroundRgbaSha256"), S(raster, "rgbaSha256"));
                Assert.Equal(S(raster, "pngSha256"), Hash(bytes));
                if (selected is null)
                {
                    continue; // Root renderer fact and actual CLI verifier cover all 42 decoded images.
                }

                using var image = Image.Load<Rgba32>(bytes);
                Assert.Equal(I(expected, "widthMetatiles") * 16, image.Width);
                Assert.Equal(I(expected, "heightMetatiles") * 16, image.Height);
                Assert.Equal(image.Width, I(raster, "width"));
                Assert.Equal(image.Height, I(raster, "height"));
                var rgba = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(rgba);
                Assert.Equal(S(expected, collision ? "collisionDiagnosticRgbaSha256" : "backgroundRgbaSha256"), Hash(rgba));
                Assert.Equal(S(raster, "rgbaSha256"), Hash(rgba));
                Assert.Equal(S(raster, "pngSha256"), Hash(bytes));
            }
        }

        Assert.Equal(contexts.Length * 2, Directory.GetFiles(output, "*.png", SearchOption.AllDirectories).Length);
    }

    private void WithSource([JetBrains.Annotations.InstantHandle] Action<string, string, byte[]> action)
    {
        var source = paths.FindGbcRom("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)");
        Assert.SkipWhen(source is null, "THPS3 GBC cartridge not available");
        var original = File.ReadAllBytes(source);
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-map-copies-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "source.gbc");
            File.WriteAllBytes(input, original);
            action(root, input, original);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root, parent, "gbc-map-copies-test-");
        }
    }

    private static int I(JsonElement value, string key) => value.GetProperty(key).GetInt32();
    private static string S(JsonElement value, string key) => value.GetProperty(key).GetString()!;
    private static string Hash(byte[] value) => Convert.ToHexStringLower(SHA256.HashData(value));
}
