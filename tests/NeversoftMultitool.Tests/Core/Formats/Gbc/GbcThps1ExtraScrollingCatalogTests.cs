using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using GbcSource = NeversoftMultitool.Core.Formats.Gbc.GbcThps1LevelCatalog.Source;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps1ExtraScrollingCatalogTests(TestPaths paths)
{
    [Fact]
    public void ThreeSourceGraphsAndBothPaletteRastersMatchIndependentOriginalOwnedFixture()
    {
        var rom = Rom();
        var catalog = GbcThps1ExtraScrollingCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = Golden();
        var root = golden.RootElement;
        Assert.Equal(3, catalog.Backgrounds.Count);
        Assert.Equal(GbcThps1ExtraScrollingCatalog.SupportedSha256, catalog.RomSha256);
        Assert.False(root.GetProperty("existingStaticDictionaryStartsMatch").GetBoolean());
        Assert.Equal(0, I(root.GetProperty("existingStaticRasterComparison"), "matchingCompleteRasters"));
        var transferCount = 0;
        var pixels = 0;
        foreach (var background in catalog.Backgrounds)
        {
            var expected = root.GetProperty("contexts")[background.Index];
            Assert.Equal(I(expected, "selector"), background.Index);
            Assert.Equal(I(expected, "nativeC446"), background.NativeC446);
            Assert.Equal(I(expected, "mapIndex"), background.MapIndex);
            Assert.Equal($"scrolling_map_{background.MapIndex:D2}", background.Name);
            CheckSource(catalog, rom, background.Descriptor, expected.GetProperty("descriptor"));
            CheckSource(catalog, rom, background.Grid, expected.GetProperty("grid"));
            CheckSource(catalog, rom, background.ChunkPointerTable, expected.GetProperty("chunkTable"));
            CheckSource(catalog, rom, background.MetatileDictionary, expected.GetProperty("dictionary"));
            CheckSource(catalog, rom, background.AuxiliaryRoot, expected.GetProperty("auxiliaryRoot"));
            Assert.Equal(S(expected.GetProperty("descriptor"), "sourceHex"), background.DescriptorHex);
            Assert.Equal(background.Chunks[0].Data.RomOffset, background.MetatileDictionary.RomEndExclusive);
            Assert.Equal(4, background.Chunks.Count);
            foreach (var chunk in background.Chunks)
            {
                var reference = expected.GetProperty("chunks")[chunk.Index];
                CheckSource(catalog, rom, chunk.Pointer, reference.GetProperty("pointer"));
                CheckSource(catalog, rom, chunk.Data, reference.GetProperty("data"));
                Assert.Equal(S(reference.GetProperty("pointer"), "sourceHex"), chunk.PointerHex);
            }

            Assert.Equal(expected.GetProperty("referencedTransfers").EnumerateArray().Select(value => value.GetInt32()),
                background.ReferencedTransferIndices);
            Assert.Equal(expected.GetProperty("transfers").GetArrayLength(), background.Transfers.Count);
            for (var transferIndex = 0; transferIndex < background.Transfers.Count; transferIndex++)
            {
                var transfer = background.Transfers[transferIndex];
                var reference = expected.GetProperty("transfers")[transferIndex];
                Assert.Equal(I(reference, "index"), transfer.Index);
                Assert.Equal(I(reference, "offset"), transfer.Descriptor.RomOffset);
                Assert.Equal(S(reference, "raw"), transfer.DescriptorHex);
                Assert.Equal(I(reference, "physical_source"), transfer.Data.RomOffset);
                Assert.Equal(I(reference, "source_address"), transfer.Data.Address);
                Assert.Equal(I(reference, "source_bank"), transfer.Data.Bank);
                Assert.Equal(I(reference, "count") * 16, transfer.Data.Bytes);
                Assert.Equal(I(reference, "destination_address"), transfer.VramAddress);
                Assert.Equal(I(reference, "bank_and_flag") >> 7, transfer.VramBank);
                CheckOwnedSource(catalog, rom, transfer.Descriptor);
                CheckOwnedSource(catalog, rom, transfer.Data);
                transferCount++;
            }

            var palette = expected.GetProperty("palette");
            Assert.Equal(I(palette, "index"), background.Palette.Index);
            Assert.Equal(I(palette, "offset"), background.Palette.Pointer.RomOffset);
            Assert.Equal(I(palette, "source_offset"), background.Palette.RawSource.RomOffset);
            CheckOwnedSource(catalog, rom, background.Palette.Pointer);
            CheckOwnedSource(catalog, rom, background.Palette.RawSource);
            Assert.Equal(S(expected, "rawPaletteHex"), Hex(catalog.ReadRawPalette(background.Index)));
            Assert.Equal(S(expected, "effectivePaletteHex"), Hex(catalog.ReadEffectivePalette(background.Index)));
            Assert.Equal(S(expected, "effectivePaletteSha256"), background.Palette.EffectiveSha256);
            Assert.Equal(S(expected, "tilesHex"), Hex(catalog.ReadTileIndices(background.Index)));
            Assert.Equal(S(expected, "attributesHex"), Hex(catalog.ReadAttributes(background.Index)));
            Assert.Equal(S(expected, "tilesSha256"), background.TileIndicesSha256);
            Assert.Equal(S(expected, "attributesSha256"), background.AttributesSha256);
            Assert.Equal(S(expected, "vramSha256"), Hash(catalog.ReadVram(background.Index)));
            CheckEvidence(catalog, rom, background, expected, root.GetProperty("setupSources"));

            using var image = GbcRasterOracle.Image(catalog.RenderBackground(background.Index, TestContext.Current.CancellationToken));
            Assert.Equal(512, image.Width);
            Assert.Equal(512, image.Height);
            var rgba = new byte[512 * 512 * 4];
            image.CopyPixelDataTo(rgba);
            Assert.Equal(S(expected, "rgbaSha256"), Hash(rgba));
            using var rawImage = GbcRasterOracle.Image(GbcGraphics.RenderTilemap(catalog.ReadVram(background.Index),
                catalog.ReadTileIndices(background.Index), catalog.ReadAttributes(background.Index),
                catalog.ReadRawPalette(background.Index), 64, 64, false));
            rawImage.CopyPixelDataTo(rgba);
            Assert.Equal(S(expected, "rawPaletteRgbaSha256"), Hash(rgba));
            pixels += image.Width * image.Height;
        }

        Assert.Equal(9, transferCount);
        Assert.Equal(786432, pixels);
    }

    [Fact]
    public void EveryOriginalLoaderQuadrantAndSelectedTransferQueueMatchesCatalog()
    {
        var catalog = GbcThps1ExtraScrollingCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var cases = golden.RootElement.GetProperty("originalCases");
        Assert.Equal(21, cases.GetArrayLength());
        var cells = 0;
        var queues = 0;
        var instructions = 0;
        foreach (var expected in cases.EnumerateArray())
        {
            instructions += I(expected, "instructions");
            var background = catalog.Backgrounds.Single(value => value.MapIndex == I(expected, "mapIndex"));
            if (expected.TryGetProperty("phase", out var phase))
            {
                Assert.Equal(0x6F17, I(expected, "entry"));
                if (phase.GetInt32() == 0)
                {
                    var queue = background.Transfers.SelectMany(value => catalog.ReadSource(value.Descriptor))
                        .Append((byte)0).ToArray();
                    Assert.Equal(S(expected, "queueHex"), Hex(queue));
                    queues++;
                }

                continue;
            }

            Assert.Equal(0x0CA9, I(expected, "entry"));
            var origin = expected.GetProperty("origin");
            var left = origin[0].GetInt32() / 8;
            var top = origin[1].GetInt32() / 8;
            var tiles = catalog.ReadTileIndices(background.Index);
            var attributes = catalog.ReadAttributes(background.Index);
            var expectedTiles = Convert.FromHexString(S(expected, "tilesHex"));
            var expectedAttributes = Convert.FromHexString(S(expected, "attributesHex"));
            for (var y = 0; y < 32; y++)
            {
                for (var x = 0; x < 32; x++)
                {
                    var at = (top + y) * 64 + left + x;
                    Assert.Equal(expectedTiles[y * 32 + x], tiles[at]);
                    Assert.Equal(expectedAttributes[y * 32 + x], attributes[at]);
                    cells++;
                }
            }
        }

        Assert.Equal(3, queues);
        Assert.Equal(12288, cells);
        Assert.Equal(279786, instructions);
    }

    [Fact]
    public void EighteenRetainedNaturalMapSixFramesMatchNativePixelsWithExplicitMasks()
    {
        var catalog = GbcThps1ExtraScrollingCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var native = golden.RootElement.GetProperty("native");
        Assert.Equal(0, I(native, "map7And8NativeCoverage"));
        Assert.Single(native.GetProperty("excluded").EnumerateArray());
        foreach (var source in native.GetProperty("provenance").EnumerateArray())
        {
            Assert.Equal(0, I(source, "nativeLoaderBoundaryCalls"));
            Assert.Equal(catalog.RomSha256, S(source, "copiedRomSha256"));
            Assert.Equal(JsonValueKind.Null, source.GetProperty("intervention").ValueKind);
        }

        using var image = GbcRasterOracle.Image(catalog.RenderBackground(0, TestContext.Current.CancellationToken));
        var count = 0;
        var pixels = 0;
        foreach (var frame in native.GetProperty("matches").EnumerateArray())
        {
            Assert.Equal(6, I(frame, "mapIndex"));
            var camera = frame.GetProperty("displayedCamera");
            var left = camera[0].GetInt32();
            var top = camera[1].GetInt32();
            var mask = Convert.FromHexString(S(frame, "includedPixelMaskHex"));
            Assert.Equal(2560, mask.Length);
            var rgba = new byte[I(frame, "comparedPixels") * 4];
            var position = 0;
            for (var bit = 0; bit < 160 * 128; bit++)
            {
                if ((mask[bit / 8] & 1 << bit % 8) == 0)
                {
                    continue;
                }

                var color = image[left + bit % 160, top + bit / 160];
                rgba[position++] = color.R;
                rgba[position++] = color.G;
                rgba[position++] = color.B;
                rgba[position++] = color.A;
            }

            Assert.Equal(rgba.Length, position);
            Assert.Equal(S(frame, "expectedNativeRgbaSha256"), Hash(rgba));
            count++;
            pixels += position / 4;
        }

        Assert.Equal(18, count);
        Assert.Equal(348160, pixels);
    }

    [Fact]
    public void ImmutableSourcesAndBuffersPreserveCatalogAndInvalidCallsStayBounded()
    {
        var rom = Rom();
        var catalog = GbcThps1ExtraScrollingCatalog.Load(rom, TestContext.Current.CancellationToken);
        var background = catalog.Backgrounds[2];
        var vramHash = Hash(catalog.ReadVram(2));
        Array.Fill(rom, (byte)0);
        foreach (var value in new[]
                 {
                     catalog.ReadSource(background.Descriptor), catalog.ReadSource(background.AuxiliaryRoot),
                     catalog.ReadTileIndices(2), catalog.ReadAttributes(2), catalog.ReadRawPalette(2),
                     catalog.ReadEffectivePalette(2), catalog.ReadVram(2)
                 })
        {
            Array.Fill(value, (byte)0);
        }

        Assert.Equal(background.Descriptor.Sha256, Hash(catalog.ReadSource(background.Descriptor)));
        Assert.Equal(background.AuxiliaryRoot.Sha256, Hash(catalog.ReadSource(background.AuxiliaryRoot)));
        Assert.Equal(background.TileIndicesSha256, Hash(catalog.ReadTileIndices(2)));
        Assert.Equal(background.AttributesSha256, Hash(catalog.ReadAttributes(2)));
        Assert.Equal(background.Palette.RawSource.Sha256, Hash(catalog.ReadRawPalette(2)));
        Assert.Equal(background.Palette.EffectiveSha256, Hash(catalog.ReadEffectivePalette(2)));
        Assert.Equal(vramHash, Hash(catalog.ReadVram(2)));
        Assert.False(GbcThps1ExtraScrollingCatalog.IsSupported(rom));
        Assert.Throws<InvalidDataException>(() => GbcThps1ExtraScrollingCatalog.Load(rom,
            TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcThps1ExtraScrollingCatalog.Load([],
            TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(background.Descriptor with { Bytes = 1 }));
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(background.Descriptor with { Sha256 = "invalid" }));
        Assert.Throws<ArgumentNullException>(() => catalog.ReadSource(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadTileIndices(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadAttributes(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadRawPalette(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadEffectivePalette(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadVram(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderBackground(6,
            TestContext.Current.CancellationToken));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => GbcThps1ExtraScrollingCatalog.Load([], cancelled.Token));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderBackground(0, cancelled.Token));
    }

    private static void CheckEvidence(GbcThps1ExtraScrollingCatalog catalog, byte[] rom,
        GbcThps1ExtraScrollingCatalog.Background background, JsonElement expected, JsonElement setup)
    {
        Assert.Equal(14, background.SelectorEvidence.Count);
        var references = new Dictionary<string, JsonElement>
        {
            ["literalC446Entry"] = setup.GetProperty("literalC446Entry"),
            ["threeChoiceSelector"] = setup.GetProperty("selectorDomain"),
            ["scriptSelector"] = setup.GetProperty("scriptSelector"),
            ["initialScript"] = setup.GetProperty("firstScript"),
            ["transitionScript"] = setup.GetProperty("transitionScript"),
            ["threePhaseCallback"] = setup.GetProperty("callbackEntry"),
            ["selectedTransferIndices"] = expected.GetProperty("transferRow"),
            ["selectedPaletteIndex"] = setup.GetProperty("paletteSelectors"),
            ["selectedMapIndex"] = setup.GetProperty("mapSelectors"),
            ["chunkTableSelector"] = expected.GetProperty("chunkRoot"),
            ["auxiliaryRootSelector"] = expected.GetProperty("auxiliaryRoot"),
            ["mapSetup0AF8"] = setup.GetProperty("chunkTableSelection"),
            ["scrollingLoader0CA9"] = setup.GetProperty("scrollingLoader"),
            ["fullBrightPaletteRepack"] = setup.GetProperty("paletteRepack")
        };
        foreach (var evidence in background.SelectorEvidence)
        {
            var source = references[evidence.Role];
            if (evidence.Role is "selectedPaletteIndex" or "selectedMapIndex")
            {
                Assert.Equal(I(source, "romOffset") + background.Index, evidence.Source.RomOffset);
                Assert.Equal(1, evidence.Source.Bytes);
                Assert.Equal(S(source, "sourceHex").Substring(background.Index * 2, 2), evidence.Hex);
                CheckOwnedSource(catalog, rom, evidence.Source);
            }
            else
            {
                CheckSource(catalog, rom, evidence.Source, source);
                Assert.Equal(S(source, "sourceHex"), evidence.Hex);
            }
        }
    }

    private static void CheckSource(GbcThps1ExtraScrollingCatalog catalog, byte[] rom, GbcSource actual,
        JsonElement expected)
    {
        Assert.Equal(I(expected, "bank"), actual.Bank);
        Assert.Equal(I(expected, "address"), actual.Address);
        Assert.Equal(I(expected, "romOffset"), actual.RomOffset);
        Assert.Equal(I(expected, "bytes"), actual.Bytes);
        Assert.Equal(I(expected, "romEndExclusive"), actual.RomEndExclusive);
        Assert.Equal(S(expected, "sha256"), actual.Sha256);
        CheckOwnedSource(catalog, rom, actual);
    }

    private static void CheckOwnedSource(GbcThps1ExtraScrollingCatalog catalog, byte[] rom, GbcSource source)
    {
        var bytes = rom.AsSpan(source.RomOffset, source.Bytes);
        Assert.Equal(Hash(bytes), source.Sha256);
        Assert.Equal(bytes.ToArray(), catalog.ReadSource(source));
        Assert.Equal(source.Bank * 16384 + source.Address - (source.Bank == 0 ? 0 : 0x4000), source.RomOffset);
        Assert.InRange(source.Address, source.Bank == 0 ? 0 : 0x4000,
            (source.Bank == 0 ? 0x4000 : 0x8000) - source.Bytes);
    }

    private byte[] Rom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater (2000-3, GBC - Final)");
        Assert.SkipWhen(path == null, "THPS1 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private JsonDocument Golden()
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps1ExtraScrolling.json")));
    }

    private static int I(JsonElement value, string name)
    {
        return value.GetProperty(name).GetInt32();
    }

    private static string S(JsonElement value, string name)
    {
        return value.GetProperty(name).GetString()!;
    }

    private static string Hex(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(bytes);
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
