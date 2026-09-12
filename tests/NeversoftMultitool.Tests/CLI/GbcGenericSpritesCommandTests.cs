using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Tests.Helpers;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcGenericSpritesCommandTests(TestPaths paths)
{
    [Fact]
    public void CompleteExportMatchesAllTwoHundredAndSeventeenIndependentPaletteAndRasterContexts()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcGenericSpritesCommand.Execute(input, outputDirectory: output,
                token: TestContext.Current.CancellationToken));
            Verify(output, original, null);
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Theory]
    [InlineData(39)]
    [InlineData(78)]
    [InlineData(199)]
    [InlineData(200)]
    [InlineData(201)]
    [InlineData(202)]
    [InlineData(211)]
    [InlineData(215)]
    [InlineData(216)]
    public void SelectedEmptyMenuAndFinalPaletteContextsKeepTheirOriginalIdentity(int context)
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcGenericSpritesCommand.Execute(input, context, output, TestContext.Current.CancellationToken));
            Verify(output, original, context);
            Assert.Single(Directory.GetFiles(output, "*.png", SearchOption.AllDirectories));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void InvalidContextOrCartridgeCreatesNoExport()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            foreach (var context in new[] { -1, 217, int.MaxValue })
            {
                Assert.Equal(1, GbcGenericSpritesCommand.Execute(input, context, output));
                Assert.False(Directory.Exists(output));
            }
            var changed = (byte[])original.Clone();
            changed[^1] ^= 1;
            var unsupported = Path.Combine(root, "unsupported.gbc");
            File.WriteAllBytes(unsupported, changed);
            Assert.Equal(1, GbcGenericSpritesCommand.Execute(unsupported, outputDirectory: output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(changed, File.ReadAllBytes(unsupported));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void FinalDestinationConflictPreventsEarlierSourceAndImagePublication()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Directory.CreateDirectory(Path.Combine(output, "gbc-generic-sprites-manifest.json"));
            Assert.Equal(1, GbcGenericSpritesCommand.Execute(input, 199, output));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void AdjacentOriginalAtManifestDestinationIsPreserved()
    {
        WithSource((root, input, original) =>
        {
            var adjacent = Path.Combine(root, "gbc-generic-sprites-manifest.json");
            byte[] preserved = [3, 1, 4, 1, 5];
            File.WriteAllBytes(adjacent, preserved);
            Assert.Equal(1, GbcGenericSpritesCommand.Execute(input, 78, root));
            Assert.Equal(preserved, File.ReadAllBytes(adjacent));
            Assert.Equal(original, File.ReadAllBytes(input));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
        });
    }

    [Fact]
    public void CancellationPrecedesInputAccess()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => GbcGenericSpritesCommand.Execute("missing.gbc",
            token: cancellation.Token));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(4)]
    public void Thps1CompleteAndSelectedEffectsMatchTheOriginalDerivedFixture(int? context)
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcGenericSpritesCommand.Execute(input, context, output, TestContext.Current.CancellationToken));
            VerifyEffects(output, original, context);
            Assert.Equal(original, File.ReadAllBytes(input));
        }, 1);
    }

    [Fact]
    public void Thps1RejectsItsOwnContextBoundAndChangedCartridgeWithoutPublication()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            foreach (var context in new[] { -1, 5, 199, int.MaxValue })
            {
                Assert.Equal(1, GbcGenericSpritesCommand.Execute(input, context, output));
                Assert.False(Directory.Exists(output));
            }
            var changed = (byte[])original.Clone();
            changed[^1] ^= 1;
            var unsupported = Path.Combine(root, "unsupported.gbc");
            File.WriteAllBytes(unsupported, changed);
            Assert.Equal(1, GbcGenericSpritesCommand.Execute(unsupported, outputDirectory: output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(changed, File.ReadAllBytes(unsupported));
            Assert.Equal(original, File.ReadAllBytes(input));
        }, 1);
    }

    [Fact]
    public void Thps1LateConflictAndAdjacentOriginalPreventAnyPublication()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Directory.CreateDirectory(Path.Combine(output, "gbc-generic-sprites-manifest.json"));
            Assert.Equal(1, GbcGenericSpritesCommand.Execute(input, 3, output));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            var adjacent = Path.Combine(root, "gbc-generic-sprites-manifest.json");
            byte[] preserved = [2, 7, 1, 8];
            File.WriteAllBytes(adjacent, preserved);
            Assert.Equal(1, GbcGenericSpritesCommand.Execute(input, 0, root));
            Assert.Equal(preserved, File.ReadAllBytes(adjacent));
            Assert.Equal(original, File.ReadAllBytes(input));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
        }, 1);
    }

    private void Verify(string output, byte[] rom, int? selected)
    {
        using var golden = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps2GenericSprites.json")));
        using var widgets = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps2Kind1Widgets.json")));
        using var menus = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps2Kind1Menus.json")));
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-generic-sprites-manifest.json")));
        var expected = golden.RootElement;
        var manifest = document.RootElement;
        Assert.Equal(1, I(manifest, "schemaVersion"));
        Assert.Equal("thps2-gbc", S(manifest, "titleId"));
        Assert.Equal(Hash(rom), S(manifest, "romSha256"));
        Assert.Equal(selected, manifest.GetProperty("selectedContext").ValueKind == JsonValueKind.Null
            ? (int?)null : I(manifest, "selectedContext"));
        Assert.Equal(217, I(manifest, "sourceContextCount"));
        Assert.Contains("artificial transparent 1x1", S(manifest, "previewPolicy"));
        Assert.Contains("draw enable clear", S(manifest, "visibilityPolicy"));
        var artifacts = manifest.GetProperty("artifacts").EnumerateArray().ToDictionary(value => S(value, "path"));
        var actualFiles = Directory.GetFiles(output, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(output, path).Replace('\\', '/')).Order().ToArray();
        Assert.Equal(artifacts.Keys.Append("gbc-generic-sprites-manifest.json").Order(), actualFiles);
        Assert.Equal(selected is null ? 1181 : 317, actualFiles.Length);
        Assert.True(actualFiles.Sum(path => new FileInfo(Path.Combine(output, path)).Length) <= GbcGenericSpritesCommand.ExportByteLimit);
        foreach (var artifact in artifacts.Values)
        {
            var bytes = File.ReadAllBytes(Path.Combine(output, S(artifact, "path")));
            Assert.Equal(I(artifact, "bytes"), bytes.Length);
            Assert.Equal(S(artifact, "sha256"), Hash(bytes));
        }
        var sources = manifest.GetProperty("sources").EnumerateArray().ToArray();
        Assert.Equal(312, sources.Length);
        var allSources = expected.GetProperty("sources").EnumerateArray()
            .Concat(widgets.RootElement.GetProperty("sources").EnumerateArray())
            .Concat(menus.RootElement.GetProperty("sources").EnumerateArray())
            .GroupBy(Key).ToDictionary(group => group.Key, group => group.First());
        Assert.Equal(allSources.Keys.Order(), sources.Select(value => Key(value.GetProperty("source"))));
        foreach (var sourceFile in sources)
        {
            var source = sourceFile.GetProperty("source");
            var reference = allSources[Key(source)];
            CheckSource(reference, source);
            var bytes = File.ReadAllBytes(Path.Combine(output, S(sourceFile, "path")));
            Assert.Equal(Convert.FromHexString(S(reference, "sourceHex")), bytes);
            Assert.Equal(rom.AsSpan(I(source, "romOffset"), I(source, "bytes")).ToArray(), bytes);
        }
        var catalog = manifest.GetProperty("catalog");
        Assert.Equal(10, catalog.GetProperty("frames").GetArrayLength());
        Assert.Equal(39, catalog.GetProperty("paletteContexts").GetArrayLength());
        CheckNestedSources(catalog, allSources);
        VerifyWidgetMetadata(catalog.GetProperty("widgets"), widgets.RootElement);
        VerifyMenuMetadata(catalog.GetProperty("menus"), menus.RootElement);
        var contexts = manifest.GetProperty("contexts").EnumerateArray().ToArray();
        Assert.Equal(selected is null ? Enumerable.Range(0, 217) : new[] { selected.Value }, contexts.Select(value => I(value, "index")));
        foreach (var context in contexts)
        {
            var index = I(context, "index");
            Assert.Equal(JsonValueKind.Null, context.GetProperty("nativeGroup").ValueKind);
            if (index >= 202)
            {
                VerifyMenuContext(output, context, menus.RootElement, artifacts);
                continue;
            }
            if (index >= 200)
            {
                VerifyWidgetContext(output, context, widgets.RootElement, artifacts);
                continue;
            }
            Assert.Equal(0, I(context, "nativeKind"));
            var raster = expected.GetProperty("rasters")[index];
            var frame = expected.GetProperty("frames").EnumerateArray().Single(value => I(value, "frameIndex") == I(raster, "frameIndex"));
            var menu = S(frame, "family") == "menuIcons";
            Assert.Equal(I(raster, "frameIndex"), I(context, "frameIndex"));
            Assert.Equal(menu ? "MenuIcons" : "GameplayHud", S(context, "family"));
            Assert.Equal(raster.GetProperty("character").GetRawText(), context.GetProperty("character").GetRawText());
            Assert.Equal(raster.GetProperty("clothing").GetRawText(), context.GetProperty("clothing").GetRawText());
            Assert.Equal(frame.GetProperty("isEmpty").GetBoolean(), context.GetProperty("isEmpty").GetBoolean());
            CheckBounds(frame.GetProperty("sourceBounds"), context.GetProperty("sourceBounds"));
            if (context.GetProperty("isEmpty").GetBoolean())
            {
                Assert.Equal(0, I(context.GetProperty("sourceBounds"), "width"));
                Assert.Equal(0, I(context.GetProperty("sourceBounds"), "height"));
                Assert.Equal(JsonValueKind.Null, context.GetProperty("previewOamX").ValueKind);
                Assert.Equal(JsonValueKind.Null, context.GetProperty("previewOamY").ValueKind);
            }
            else
            {
                Assert.Equal(8 - I(frame.GetProperty("sourceBounds"), "left"), I(context, "previewOamX"));
                Assert.Equal(16 - I(frame.GetProperty("sourceBounds"), "top"), I(context, "previewOamY"));
            }
            var prefix = $"context_{index:D3}";
            Assert.Equal(prefix, S(context, "directory"));
            Assert.Equal(0, I(context, "vramBank"));
            Assert.Equal(menu ? 0x8000 : 0x8200, I(context, "vramAddress"));
            var palette = menu ? S(expected, "menuPaletteHex") : S(expected.GetProperty("paletteContexts")
                [I(raster, "character") * 3 + I(raster, "clothing")], "rawHex");
            Assert.Equal(Convert.FromHexString(palette), File.ReadAllBytes(Path.Combine(output, prefix, "palette-rgb555.bin")));
            Assert.Equal(Convert.FromHexString(S(expected, menu ? "menuTileUploadHex" : "hudTileUploadHex")),
                File.ReadAllBytes(Path.Combine(output, prefix, "tile-upload.bin")));
            var oam = File.ReadAllBytes(Path.Combine(output, prefix, "normalized-oam.bin"));
            Assert.Equal(Convert.FromHexString(S(frame, "normalizedOamHex")), oam);
            Assert.Equal(Hash(oam), S(context, "normalizedOamSha256"));
            Assert.Equal(S(raster, "paletteSha256"), S(context, "paletteSha256"));
            Assert.Equal(S(raster, "tileUploadSha256"), S(context, "tileUploadSha256"));
            var png = File.ReadAllBytes(Path.Combine(output, prefix, "sprite.png"));
            using var image = Image.Load<Rgba32>(png);
            Assert.Equal((I(raster, "width"), I(raster, "height")), (image.Width, image.Height));
            Assert.Equal((image.Width, image.Height), (I(context, "width"), I(context, "height")));
            var pixels = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(pixels);
            Assert.Equal(S(raster, "rgbaSha256"), Hash(pixels));
            Assert.Equal(Hash(pixels), S(context, "rgbaSha256"));
            Assert.Equal(Hash(png), S(context, "pngSha256"));
        }
    }

    private static void VerifyWidgetContext(string output, JsonElement context, JsonElement expected,
        IReadOnlyDictionary<string, JsonElement> artifacts)
    {
        var frame = expected.GetProperty("records")[I(context, "index") - 200];
        var raster = expected.GetProperty("rasters").EnumerateArray().Single(row => I(row, "frameIndex") == I(frame, "frameIndex"));
        Assert.Equal(1, I(context, "nativeKind"));
        Assert.Equal("MenuWidgets", S(context, "family"));
        Assert.Equal(I(frame, "frameIndex"), I(context, "frameIndex"));
        Assert.Equal(I(frame, "destinationAddress"), I(context, "vramAddress"));
        VerifyFixedContext(output, context, frame.GetProperty("bounds"), raster,
            Convert.FromHexString(S(expected, "paletteHex")), Convert.FromHexString(S(frame, "tileUploadHex")),
            Convert.FromHexString(S(frame, "normalizedOamHex")), artifacts, "fixedWidgetPalette", "originalWidgetTileUpload");
    }

    private static void VerifyWidgetMetadata(JsonElement catalog, JsonElement expected)
    {
        Assert.Equal(S(expected, "romSha256"), S(catalog, "romSha256"));
        Assert.Equal(25, catalog.GetProperty("sources").GetArrayLength());
        CheckEvidence(catalog, expected, 10);
        CheckSource(SourceWithRole(expected, "palette"), catalog.GetProperty("palette"));
        CheckSource(SourceWithRole(expected, "palettePointer"), catalog.GetProperty("palettePointer"));
        var frames = catalog.GetProperty("frames").EnumerateArray().ToArray();
        Assert.Equal(new[] { 40, 39 }, frames.Select(frame => I(frame, "frameIndex")));
        for (var i = 0; i < frames.Length; i++)
        {
            var frame = frames[i];
            var original = expected.GetProperty("records")[i];
            Assert.Equal(1, I(frame, "kind"));
            Assert.Equal(I(original, "initializer"), I(frame, "initializerIndex"));
            foreach (var field in new[] { "tileAddend", "paletteAddend", "transferIndex", "destinationBank", "destinationAddress" })
                Assert.Equal(I(original, field), I(frame, field));
            foreach (var field in new[] { "initializerPointer", "initializerSource", "pointer", "transfer", "tileUpload" })
                CheckSource(original.GetProperty(field), frame.GetProperty(field));
            CheckSource(original.GetProperty("frame"), frame.GetProperty("pieceSource"));
            CheckBounds(original.GetProperty("bounds"), frame.GetProperty("sourceBounds"));
            Assert.Equal(8, I(frame, "previewOamX"));
            Assert.Equal(16, I(frame, "previewOamY"));
            var initial = frame.GetProperty("initial");
            foreach (var field in new[] { "objectAddress", "objectX", "objectY" }) Assert.Equal(I(original, field), I(initial, field));
            Assert.Equal(0xC1, I(initial, "status"));
            Assert.Equal(0, I(initial, "flags"));
            Assert.Equal(I(original, "frameIndex"), I(initial, "frameBase"));
            Assert.Equal(0, I(initial, "frameOffset"));
            Assert.True(initial.GetProperty("objectDrawEnabled").GetBoolean());
            var pieces = frame.GetProperty("pieces").EnumerateArray().ToArray();
            Assert.Equal(original.GetProperty("pieces").GetArrayLength(), pieces.Length);
            foreach (var piece in pieces)
            {
                var p = original.GetProperty("pieces")[I(piece, "index")];
                foreach (var field in new[] { "sourceX", "sourceY", "tile", "attributes" }) Assert.Equal(I(p, field), I(piece, field));
                Assert.Equal(I(piece, "tile") - I(frame, "tileAddend"), I(piece, "storedTile"));
                CheckSource(p.GetProperty("tileSource"), piece.GetProperty("tileSource"));
            }
        }
    }

    private void VerifyEffects(string output, byte[] rom, int? selected)
    {
        using var golden = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps1GenericSprites.json")));
        using var template2 = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps1Template2Sprites.json")));
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-generic-sprites-manifest.json")));
        var expected = golden.RootElement;
        var manifest = document.RootElement;
        Assert.Equal(1, I(manifest, "schemaVersion"));
        Assert.Equal("thps1-gbc", S(manifest, "titleId"));
        Assert.Equal(Hash(rom), S(manifest, "romSha256"));
        Assert.Equal(selected, NullableInt(manifest, "selectedContext"));
        Assert.Equal(5, I(manifest, "sourceContextCount"));
        Assert.Contains("palette 7", S(manifest, "palettePolicy"));
        Assert.Contains("draw enable clear", S(manifest, "visibilityPolicy"));
        var artifacts = manifest.GetProperty("artifacts").EnumerateArray().ToDictionary(value => S(value, "path"));
        var actualFiles = Directory.GetFiles(output, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(output, path).Replace('\\', '/')).Order().ToArray();
        Assert.Equal(artifacts.Keys.Append("gbc-generic-sprites-manifest.json").Order(), actualFiles);
        Assert.Equal(selected is null ? 88 : 72, actualFiles.Length);
        Assert.True(actualFiles.Sum(path => new FileInfo(Path.Combine(output, path)).Length) <= GbcGenericSpritesCommand.ExportByteLimit);
        foreach (var artifact in artifacts.Values)
        {
            var bytes = File.ReadAllBytes(Path.Combine(output, S(artifact, "path")));
            Assert.Equal(I(artifact, "bytes"), bytes.Length);
            Assert.Equal(S(artifact, "sha256"), Hash(bytes));
        }
        var sources = manifest.GetProperty("sources").EnumerateArray().ToArray();
        var expectedSources = expected.GetProperty("sources").EnumerateArray()
            .Concat(template2.RootElement.GetProperty("sources").EnumerateArray())
            .GroupBy(Key).ToDictionary(group => group.Key, group => group.First());
        Assert.Equal(67, sources.Length);
        Assert.Equal(expectedSources.Keys.Order(), sources.Select(value => Key(value.GetProperty("source"))));
        foreach (var sourceFile in sources)
        {
            var source = sourceFile.GetProperty("source");
            var original = expectedSources[Key(source)];
            CheckSource(original, source);
            var bytes = File.ReadAllBytes(Path.Combine(output, S(sourceFile, "path")));
            Assert.Equal(Convert.FromHexString(S(original, "sourceHex")), bytes);
            Assert.Equal(rom.AsSpan(I(source, "romOffset"), I(source, "bytes")).ToArray(), bytes);
        }
        var catalog = manifest.GetProperty("catalog");
        CheckNestedSources(catalog, expectedSources);
        VerifyEffectMetadata(catalog, expected);
        VerifyTemplate2Metadata(catalog.GetProperty("template2"), template2.RootElement);
        var contexts = manifest.GetProperty("contexts").EnumerateArray().ToArray();
        Assert.Equal(selected is null ? Enumerable.Range(0, 5) : new[] { selected.Value }, contexts.Select(value => I(value, "index")));
        foreach (var context in contexts)
        {
            var index = I(context, "index");
            if (index == 4)
            {
                var proof = template2.RootElement;
                var item = proof.GetProperty("frames")[0];
                Assert.Equal(0, I(context, "nativeGroup"));
                Assert.Equal(JsonValueKind.Null, context.GetProperty("nativeKind").ValueKind);
                Assert.Equal("SourceEffect", S(context, "family"));
                Assert.Equal(6, I(context, "frameIndex"));
                Assert.Equal(0x8480, I(context, "vramAddress"));
                VerifyFixedContext(output, context, item.GetProperty("sourceBounds"), proof.GetProperty("rasters")[0],
                    Convert.FromHexString(S(proof, "paletteHex")), Convert.FromHexString(S(proof, "tileUploadHex")),
                    Convert.FromHexString(S(item, "normalizedOamHex")), artifacts, "fixedEffectPalette", "originalEffectTileUpload");
                continue;
            }
            var frame = expected.GetProperty("frames")[index];
            var raster = expected.GetProperty("rasters").EnumerateArray().Single(row => I(row, "frameIndex") == I(frame, "frameIndex"));
            Assert.Equal(0, I(context, "nativeGroup"));
            Assert.Equal(JsonValueKind.Null, context.GetProperty("nativeKind").ValueKind);
            Assert.Equal("SourceEffect", S(context, "family"));
            Assert.Equal(I(frame, "frameIndex"), I(context, "frameIndex"));
            Assert.Equal(0x84C0, I(context, "vramAddress"));
            var palette = new byte[64];
            Convert.FromHexString(S(expected, "palette7EffectiveHex")).CopyTo(palette, 56);
            VerifyFixedContext(output, context, frame.GetProperty("sourceBounds"), raster, palette,
                Convert.FromHexString(S(expected.GetProperty("tileArtwork"), "sourceHex")),
                Convert.FromHexString(S(frame, "normalizedOamHex")), artifacts, "fixedEffectPalette", "originalEffectTileUpload");
        }
    }

    private static void VerifyEffectMetadata(JsonElement catalog, JsonElement expected)
    {
        Assert.Equal(S(expected, "romSha256"), S(catalog, "romSha256"));
        Assert.Equal(53, catalog.GetProperty("sources").GetArrayLength());
        CheckEvidence(catalog, expected, 35);
        CheckSource(expected.GetProperty("initializer").GetProperty("pointer"), catalog.GetProperty("initializerPointer"));
        CheckSource(expected.GetProperty("initializer").GetProperty("source"), catalog.GetProperty("initializerSource"));
        CheckSource(expected.GetProperty("frameProgram").GetProperty("pointer"), catalog.GetProperty("frameProgramPointer"));
        CheckSource(SourceWithRole(expected, "script13"), catalog.GetProperty("frameProgramSource"));
        CheckSource(SourceWithRole(expected, "palette7"), catalog.GetProperty("paletteSource"));
        CheckSource(expected.GetProperty("tileTransfer"), catalog.GetProperty("tileTransfer"));
        CheckSource(expected.GetProperty("tileArtwork"), catalog.GetProperty("tileSource"));
        var setups = catalog.GetProperty("setupContexts").EnumerateArray().ToArray();
        Assert.Equal(5, setups.Length);
        foreach (var setup in setups)
        {
            var original = expected.GetProperty("setupContexts")[I(setup, "level")];
            CheckSource(original.GetProperty("script"), setup.GetProperty("script"));
            Assert.Equal(original.GetProperty("orderedTransfers").EnumerateArray().Select(v => v.GetInt32()),
                setup.GetProperty("orderedTransfers").EnumerateArray().Select(v => v.GetInt32()));
            Assert.Equal(I(original, "finalTileOwner"), I(setup, "finalTileOwner"));
            Assert.Equal(I(original, "objPaletteSelector"), I(setup, "objPaletteSelector"));
        }
        var commands = catalog.GetProperty("frameProgramCommands").EnumerateArray().ToArray();
        var originalCommands = expected.GetProperty("frameProgram").GetProperty("commandRecords").EnumerateArray().ToArray();
        Assert.Equal(originalCommands.Length, commands.Length);
        for (var i = 0; i < commands.Length; i++)
        {
            var bytes = Convert.FromHexString(S(originalCommands[i], "hex"));
            Assert.Equal(I(originalCommands[i], "address"), I(commands[i], "address"));
            Assert.Equal(I(originalCommands[i], "opcode"), I(commands[i], "opcode"));
            Assert.Equal(S(originalCommands[i], "name"), S(commands[i], "name"));
            Assert.Equal(bytes.Length == 1 ? null : (int?)bytes[1], NullableInt(commands[i], "operand"));
        }
        var frames = catalog.GetProperty("frames").EnumerateArray().ToArray();
        Assert.Equal(new[] { 7, 8, 9, 10 }, frames.Select(f => I(f, "frameIndex")));
        foreach (var frame in frames)
        {
            var original = expected.GetProperty("frames")[I(frame, "frameIndex") - 7];
            Assert.Equal(0, I(frame, "group"));
            Assert.Equal(4, I(frame, "initializerIndex"));
            Assert.Equal(7, I(frame, "frameBase"));
            Assert.Equal(I(original, "frameOffset"), I(frame, "frameOffset"));
            Assert.Equal(76, I(frame, "tileAddend"));
            Assert.Equal(7, I(frame, "paletteAddend"));
            Assert.Equal(I(original, "nativeObservationCount"), I(frame, "retainedNativeObservationCount"));
            CheckSource(original.GetProperty("framePointer"), frame.GetProperty("pointer"));
            CheckSource(original.GetProperty("pieceSource"), frame.GetProperty("pieceSource"));
            CheckBounds(original.GetProperty("sourceBounds"), frame.GetProperty("sourceBounds"));
            var bounds = original.GetProperty("sourceBounds");
            Assert.Equal(8 - I(bounds, "left"), I(frame, "previewOamX"));
            Assert.Equal(16 - I(bounds, "top"), I(frame, "previewOamY"));
            Assert.Equal(I(bounds, "width"), I(frame, "previewWidth"));
            Assert.Equal(I(bounds, "height"), I(frame, "previewHeight"));
            var pieces = frame.GetProperty("pieces").EnumerateArray().ToArray();
            Assert.Equal(original.GetProperty("pieces").GetArrayLength(), pieces.Length);
            Assert.Equal(pieces.Length, I(frame, "pieceCount"));
            foreach (var piece in pieces)
            {
                var p = original.GetProperty("pieces")[I(piece, "index")];
                Assert.Equal(I(p, "xOffset"), I(piece, "sourceX"));
                Assert.Equal(I(p, "yOffset"), I(piece, "sourceY"));
                Assert.Equal(I(p, "tileOffset"), I(piece, "storedTile"));
                Assert.Equal(I(p, "finalTile"), I(piece, "tile"));
                Assert.Equal(I(p, "finalAttributes"), I(piece, "attributes"));
                CheckSource(p.GetProperty("artworkSource"), piece.GetProperty("tileSource"));
            }
        }
    }

    private static void VerifyMenuContext(string output, JsonElement context, JsonElement expected,
        IReadOnlyDictionary<string, JsonElement> artifacts)
    {
        var frame = expected.GetProperty("records")[I(context, "index") - 202];
        var family = expected.GetProperty("families").EnumerateArray().Single(f => S(f, "name") == S(frame, "family"));
        var raster = expected.GetProperty("rasters").EnumerateArray().Single(r => I(r, "frameIndex") == I(frame, "frameIndex"));
        var ownerIndex = frame.GetProperty("pieces")[0].GetProperty("transferIndex").GetInt32();
        var upload = family.GetProperty("ownedUploads").EnumerateArray().Single(t => I(t, "index") == ownerIndex);
        var options = S(frame, "family") == "optionsMenu";
        Assert.Equal(1, I(context, "nativeKind"));
        Assert.Equal(options ? "OptionsMenu" : "ProgressScreen", S(context, "family"));
        Assert.Equal(I(frame, "frameIndex"), I(context, "frameIndex"));
        Assert.Equal(I(upload, "destinationAddress"), I(context, "vramAddress"));
        VerifyFixedContext(output, context, frame.GetProperty("sourceBounds"), raster,
            Convert.FromHexString(S(family, "paletteHex")), Convert.FromHexString(S(upload.GetProperty("tileSource"), "sourceHex")),
            Convert.FromHexString(S(frame, "normalizedOamHex")), artifacts,
            options ? "fixedOptionsPalette" : "fixedProgressPalette", "originalMenuTileUpload", I(upload, "destinationBank"));
    }

    private static void VerifyMenuMetadata(JsonElement catalog, JsonElement expected)
    {
        Assert.Equal(S(expected, "romSha256"), S(catalog, "romSha256"));
        Assert.Equal(190, catalog.GetProperty("sources").GetArrayLength());
        CheckEvidence(catalog, expected, 24);
        var families = catalog.GetProperty("families").EnumerateArray().ToArray();
        Assert.Equal(2, families.Length);
        foreach (var family in families)
        {
            var original = expected.GetProperty("families").EnumerateArray().Single(f =>
                S(f, "name") == (S(family, "family") == "Options" ? "optionsMenu" : "progressMarkers"));
            CheckSource(original.GetProperty("script"), family.GetProperty("script"));
            CheckSource(original.GetProperty("palette"), family.GetProperty("paletteSource"));
            CheckSource(original.GetProperty("palettePointer"), family.GetProperty("palettePointer"));
            Assert.Equal(I(original, "paletteIndex"), I(family, "paletteIndex"));
            var transfers = family.GetProperty("setupTransfers").EnumerateArray().ToArray();
            Assert.Equal(original.GetProperty("orderedTransferIndices").EnumerateArray().Select(v => v.GetInt32()),
                transfers.Select(t => I(t, "index")));
            foreach (var transfer in transfers)
            {
                var t = original.GetProperty("setupTransfers").EnumerateArray().Single(row => I(row, "index") == I(transfer, "index"));
                CheckSource(t.GetProperty("descriptor"), transfer.GetProperty("descriptor"));
                Assert.Equal(I(t, "destinationBank"), I(transfer, "destinationBank"));
                Assert.Equal(I(t, "destinationAddress"), I(transfer, "destinationAddress"));
                Assert.Equal(Convert.FromHexString(S(t.GetProperty("descriptor"), "sourceHex"))[0] * 16, I(transfer, "uploadBytes"));
                var owners = original.GetProperty("ownedUploads").EnumerateArray().Where(row => I(row, "index") == I(transfer, "index")).ToArray();
                if (owners.Length == 0) Assert.Equal(JsonValueKind.Null, transfer.GetProperty("tileSource").ValueKind);
                else CheckSource(Assert.Single(owners).GetProperty("tileSource"), transfer.GetProperty("tileSource"));
            }
        }
        var frames = catalog.GetProperty("frames").EnumerateArray().ToArray();
        Assert.Equal(Enumerable.Range(25, 13).Concat(new[] { 41, 42 }), frames.Select(f => I(f, "frameIndex")));
        foreach (var frame in frames)
        {
            var original = expected.GetProperty("records").EnumerateArray().Single(f => I(f, "frameIndex") == I(frame, "frameIndex"));
            var context = original.GetProperty("context");
            var actualContext = frame.GetProperty("context");
            Assert.Equal(1, I(frame, "kind"));
            Assert.Equal(S(original, "family") == "optionsMenu" ? "Options" : "Progress", S(frame, "family"));
            foreach (var name in new[] { "initializerIndex", "tileAddend", "paletteAddend", "maxScanlineCandidates" })
                Assert.Equal(I(original, name), I(frame, name));
            Assert.Equal(context.TryGetProperty("frameBase", out var frameBase) ? frameBase.GetInt32() : I(original, "frameIndex"), I(frame, "frameBase"));
            Assert.Equal(context.TryGetProperty("frameOffset", out var offset) ? offset.GetInt32() : 0, I(frame, "frameOffset"));
            foreach (var name in new[] { "menu", "header", "selected", "objectY" })
                Assert.Equal(context.TryGetProperty(name, out var value) ? value.GetRawText() : "null", actualContext.GetProperty(name).GetRawText());
            Assert.Equal(I(context, "objectX"), I(actualContext, "objectX"));
            if (context.TryGetProperty("objectYSource", out var ySource)) CheckSource(ySource, actualContext.GetProperty("objectYSource"));
            else Assert.Equal(JsonValueKind.Null, actualContext.GetProperty("objectYSource").ValueKind);
            CheckSource(original.GetProperty("initializer").GetProperty("pointer"), frame.GetProperty("initializerPointer"));
            CheckSource(original.GetProperty("initializer").GetProperty("source"), frame.GetProperty("initializerSource"));
            CheckSource(original.GetProperty("pointer"), frame.GetProperty("pointer"));
            CheckSource(original.GetProperty("frame"), frame.GetProperty("pieceSource"));
            CheckBounds(original.GetProperty("sourceBounds"), frame.GetProperty("sourceBounds"));
            var family = expected.GetProperty("families").EnumerateArray().Single(f => S(f, "name") == S(original, "family"));
            CheckSource(family.GetProperty("palette"), frame.GetProperty("paletteSource"));
            CheckSource(family.GetProperty("palettePointer"), frame.GetProperty("palettePointer"));
            Assert.Equal(I(family, "paletteIndex"), I(frame, "paletteIndex"));
            var upload = family.GetProperty("ownedUploads").EnumerateArray().Single(t => I(t, "index") == I(original.GetProperty("pieces")[0], "transferIndex"));
            CheckSource(upload.GetProperty("descriptor"), frame.GetProperty("transfer"));
            CheckSource(upload.GetProperty("tileSource"), frame.GetProperty("tileUpload"));
            Assert.Equal(I(upload, "index"), I(frame, "transferIndex"));
            Assert.Equal(I(upload, "destinationBank"), I(frame, "destinationBank"));
            Assert.Equal(I(upload, "destinationAddress"), I(frame, "destinationAddress"));
            var pieces = frame.GetProperty("pieces").EnumerateArray().ToArray();
            Assert.Equal(original.GetProperty("pieces").GetArrayLength(), pieces.Length);
            foreach (var piece in pieces)
            {
                var p = original.GetProperty("pieces")[I(piece, "index")];
                foreach (var name in new[] { "sourceX", "sourceY", "tile", "attributes" }) Assert.Equal(I(p, name), I(piece, name));
                CheckSource(p.GetProperty("tileSource"), piece.GetProperty("tileSource"));
            }
            Assert.Equal(I(frame, "frameIndex") == 41 ? 4 : 0, I(frame, "retainedDataPlaneObservationCount"));
        }
    }

    private static void VerifyTemplate2Metadata(JsonElement catalog, JsonElement expected)
    {
        Assert.Equal(S(expected, "romSha256"), S(catalog, "romSha256"));
        Assert.Equal(35, catalog.GetProperty("sources").GetArrayLength());
        var sources = expected.GetProperty("sources").EnumerateArray().ToDictionary(s => S(s, "role"));
        var evidence = catalog.GetProperty("sourceEvidence").EnumerateArray().ToArray();
        Assert.Equal(35, evidence.Length);
        foreach (var row in evidence) CheckSource(sources[S(row, "role")], row.GetProperty("source"));
        foreach (var (role, property) in new[] { ("initializer2Pointer", "initializerPointer"), ("initializer2", "initializerSource"),
                     ("script5Pointer", "frameProgramPointer"), ("script5", "frameProgramSource"), ("transfer4", "tileTransfer"),
                     ("transfer4CompleteUpload", "completeTileUpload"), ("frame6Artwork", "tileSource"), ("fixedPalette6", "paletteSource") })
            CheckSource(sources[role], catalog.GetProperty(property));
        Assert.Equal(448, I(catalog.GetProperty("completeTileUpload"), "bytes"));
        Assert.Equal(64, I(catalog.GetProperty("tileSource"), "bytes"));
        var frame = Assert.Single(catalog.GetProperty("frames").EnumerateArray());
        var original = expected.GetProperty("frames")[0];
        foreach (var name in new[] { "group", "frameIndex", "initializerIndex", "frameBase", "frameOffset", "tileAddend", "paletteAddend" })
            Assert.Equal(I(original, name), I(frame, name));
        CheckSource(sources["frame6Pointer"], frame.GetProperty("pointer"));
        CheckSource(sources["frame6Pieces"], frame.GetProperty("pieceSource"));
        CheckBounds(original.GetProperty("sourceBounds"), frame.GetProperty("sourceBounds"));
        Assert.Equal(2, frame.GetProperty("pieces").GetArrayLength());
        var sites = catalog.GetProperty("creatorSites").EnumerateArray().ToArray();
        Assert.Equal(2, sites.Length);
        for (var i = 0; i < sites.Length; i++)
        {
            var calls = expected.GetProperty("creatorCalls").EnumerateArray().Where(c => I(c, "entry") == (i == 0 ? 0x512D : 0x5F10)).ToArray();
            Assert.Equal(4, calls.Length);
            CheckSource(sources[i == 0 ? "caller1" : "caller2"], sites[i].GetProperty("fragment"));
            Assert.Equal(5, I(sites[i], "bank"));
            Assert.Equal(I(calls[0], "entry") + 10, I(sites[i], "callAddress"));
            Assert.Equal(I(calls[0], "displacement"), I(sites[i], "objectByte31Value"));
            Assert.Equal(calls.Select(c => I(c, "objectAddress")), sites[i].GetProperty("boundedOwnerObjects").EnumerateArray().Select(v => v.GetInt32()));
        }
        var setups = catalog.GetProperty("setupContexts").EnumerateArray().ToArray();
        Assert.Equal(5, setups.Length);
        foreach (var setup in setups)
        {
            var row = expected.GetProperty("setupContexts")[I(setup, "level")];
            CheckSource(sources[$"level{I(setup, "level")}SetupScript"], setup.GetProperty("script"));
            Assert.Equal(row.GetProperty("orderedTransfers").EnumerateArray().Select(v => v.GetInt32()),
                setup.GetProperty("orderedTransfers").EnumerateArray().Select(v => v.GetInt32()));
            Assert.Equal(4, I(setup, "finalTileOwner"));
            Assert.Equal(2, I(setup, "objPaletteSelector"));
        }
    }

    private static void VerifyFixedContext(string output, JsonElement context, JsonElement bounds, JsonElement raster,
        byte[] palette, byte[] tiles, byte[] oam, IReadOnlyDictionary<string, JsonElement> artifacts, string paletteKind, string tileKind,
        int vramBank = 0)
    {
        Assert.Equal(JsonValueKind.Null, context.GetProperty("character").ValueKind);
        Assert.Equal(JsonValueKind.Null, context.GetProperty("clothing").ValueKind);
        Assert.False(context.GetProperty("isEmpty").GetBoolean());
        CheckBounds(bounds, context.GetProperty("sourceBounds"));
        Assert.Equal(8 - I(bounds, "left"), I(context, "previewOamX"));
        Assert.Equal(16 - I(bounds, "top"), I(context, "previewOamY"));
        Assert.Equal(vramBank, I(context, "vramBank"));
        var prefix = $"context_{I(context, "index"):D3}";
        Assert.Equal(prefix, S(context, "directory"));
        CheckArtifact("palette-rgb555.bin", paletteKind, palette, "paletteSha256");
        CheckArtifact("tile-upload.bin", tileKind, tiles, "tileUploadSha256");
        CheckArtifact("normalized-oam.bin", "isolatedPreviewOam", oam, "normalizedOamSha256");
        var png = File.ReadAllBytes(Path.Combine(output, prefix, "sprite.png"));
        Assert.Equal("normalizedSpritePreview", S(artifacts[prefix + "/sprite.png"], "kind"));
        using var image = Image.Load<Rgba32>(png);
        Assert.Equal((I(raster, "width"), I(raster, "height")), (image.Width, image.Height));
        Assert.Equal((image.Width, image.Height), (I(context, "width"), I(context, "height")));
        var pixels = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(pixels);
        Assert.Equal(S(raster, "rgbaSha256"), Hash(pixels));
        if (raster.TryGetProperty("rgbaHex", out var rawPixels)) Assert.Equal(Convert.FromHexString(rawPixels.GetString()!), pixels);
        Assert.Equal(Hash(pixels), S(context, "rgbaSha256"));
        Assert.Equal(Hash(png), S(context, "pngSha256"));

        void CheckArtifact(string name, string kind, byte[] bytes, string hashProperty)
        {
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(output, prefix, name)));
            Assert.Equal(kind, S(artifacts[prefix + "/" + name], "kind"));
            Assert.Equal(Hash(bytes), S(context, hashProperty));
        }
    }

    private static void CheckBounds(JsonElement expected, JsonElement actual)
    {
        foreach (var key in new[] { "left", "top", "width", "height" }) Assert.Equal(I(expected, key), I(actual, key));
        Assert.Equal(-I(expected, "left"), I(actual, "sourceAnchorX"));
        Assert.Equal(-I(expected, "top"), I(actual, "sourceAnchorY"));
    }

    private static void CheckNestedSources(JsonElement value, IReadOnlyDictionary<(int Offset, int Bytes), JsonElement> sources)
    {
        if (value.ValueKind == JsonValueKind.Array)
            foreach (var child in value.EnumerateArray()) CheckNestedSources(child, sources);
        else if (value.ValueKind == JsonValueKind.Object)
        {
            if (value.TryGetProperty("romOffset", out _)) CheckSource(sources[Key(value)], value);
            else foreach (var property in value.EnumerateObject()) CheckNestedSources(property.Value, sources);
        }
    }

    private static void CheckSource(JsonElement expected, JsonElement actual)
    {
        foreach (var key in new[] { "bank", "address", "romOffset", "bytes" }) Assert.Equal(I(expected, key), I(actual, key));
        Assert.Equal(S(expected, "sha256"), S(actual, "sha256"));
    }

    private static JsonElement SourceWithRole(JsonElement expected, string role) => expected.GetProperty("sources")
        .EnumerateArray().Single(source => source.GetProperty("roles").EnumerateArray().Any(value => value.GetString() == role));

    private static void CheckEvidence(JsonElement catalog, JsonElement expected, int count)
    {
        var evidence = catalog.GetProperty("sourceEvidence").EnumerateArray().ToArray();
        Assert.Equal(count, evidence.Length);
        Assert.Equal(count, evidence.Select(row => S(row, "role")).Distinct().Count());
        foreach (var row in evidence) CheckSource(SourceWithRole(expected, S(row, "role")), row.GetProperty("source"));
    }

    private static (int Offset, int Bytes) Key(JsonElement source) => (I(source, "romOffset"), I(source, "bytes"));
    private static int? NullableInt(JsonElement value, string key) => value.GetProperty(key).ValueKind == JsonValueKind.Null ? null : I(value, key);

    private void WithSource([JetBrains.Annotations.InstantHandle] Action<string, string, byte[]> action, int title = 2)
    {
        var source = paths.FindSampleFile(title == 1 ? "Tony Hawk's Pro Skater (GBC - Variants)"
            : "Tony Hawk's Pro Skater 2 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(source is null, $"THPS{title} GBC cartridge not available");
        var original = File.ReadAllBytes(source);
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-generic-sprites-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "source.gbc");
            File.WriteAllBytes(input, original);
            action(root, input, original);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root, parent, "gbc-generic-sprites-test-");
        }
    }

    private static int I(JsonElement value, string key) => value.GetProperty(key).GetInt32();
    private static string S(JsonElement value, string key) => value.GetProperty(key).GetString()!;
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
