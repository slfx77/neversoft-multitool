using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps2ScreenCatalogTests(TestPaths paths)
{
    [Fact]
    public void StaticExtentAndAllFortyFourRomRectanglesMatchIndependentReference()
    {
        var catalog = GbcThps2ScreenCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        Assert.Equal(45, catalog.Maps.Count);
        Assert.Equal(44, catalog.Maps.Count(map => map.MapRomOffset.HasValue));
        Assert.Equal([0], catalog.Maps.Where(map => !map.MapRomOffset.HasValue).Select(map => map.Index));
        foreach (var map in catalog.Maps)
        {
            var expected = golden.RootElement.GetProperty("maps")[map.Index];
            Assert.Equal(expected.GetProperty("descriptorOffset").GetInt32(), map.DescriptorOffset);
            Assert.Equal(expected.GetProperty("descriptorHex").GetString(), map.DescriptorHex);
            Assert.Equal(expected.GetProperty("widthTiles").GetInt32(), map.WidthTiles);
            Assert.Equal(expected.GetProperty("heightTiles").GetInt32(), map.HeightTiles);
            Assert.Equal(expected.GetProperty("xTiles").GetInt32(), map.XTiles);
            Assert.Equal(expected.GetProperty("yTiles").GetInt32(), map.YTiles);
            Assert.Equal(NullableInt(expected, "mapRomOffset"), map.MapRomOffset);
            Assert.Equal(expected.GetProperty("mapBytes").GetInt32(), map.MapBytes);
            Assert.Equal(expected.GetProperty("mapSha256").GetString(), map.MapSha256);
            Assert.Equal(expected.GetProperty("tilesSha256").GetString(), map.TilesSha256);
            Assert.Equal(expected.GetProperty("attributesSha256").GetString(), map.AttributesSha256);
            Assert.Equal(NullableInt(expected, "metatileRomOffset"), map.MetatileRomOffset);
            Assert.Equal(expected.GetProperty("metatileBytes").GetInt32(), map.MetatileBytes);
            if (!map.MapRomOffset.HasValue)
            {
                continue;
            }

            Assert.Equal(map.MapSha256, Hash(catalog.ReadMapSource(map.Index)));
            Assert.Equal(map.TilesSha256, Hash(catalog.ReadTileIndices(map.Index)));
            Assert.Equal(map.AttributesSha256, Hash(catalog.ReadAttributes(map.Index)));
            Assert.Equal(expected.GetProperty("metatileSha256").GetString(),
                Hash(catalog.ReadMetatileSource(map.Index)));
        }

        // Native 0BAB chooses the separate scrolling tables beginning here.
        Assert.Equal(0x22A3D, catalog.Maps[^1].DescriptorOffset + 8);
        Assert.Equal(42, catalog.Palettes.Count);
        Assert.Equal(41, catalog.Palettes.Count(palette => palette.RomOffset.HasValue));
        Assert.Equal(0xC136, catalog.Palettes[2].Address);
        Assert.Null(catalog.Palettes[2].RomOffset);
        Assert.Equal(0x1077C, catalog.Palettes[^1].PointerOffset + 2);
    }

    [Fact]
    public void ThirtySixOwnedLayersMatchIndependentRgbaAndCompleteUploadProvenance()
    {
        var catalog = GbcThps2ScreenCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        Assert.Equal(36, catalog.Screens.Count);
        foreach (var screen in catalog.Screens)
        {
            var expected = ScreenGolden(golden, screen.MapIndex);
            Assert.Equal(NullableInt(expected, "mapCommandOffset"), screen.MapCommandOffset);
            Assert.Equal(NullableInt(expected, "transferCommandOffset"), screen.TransferCommandOffset);
            Assert.Equal(expected.GetProperty("paletteCommandOffset").GetInt32(), screen.PaletteCommandOffset);
            Assert.Equal(expected.GetProperty("bgPaletteIndex").GetInt32(), screen.Palette.Index);
            Assert.Equal(expected.GetProperty("tileNumberAddend").GetInt32(), screen.TileNumberAddend);
            Assert.Equal(expected.GetProperty("destinationSelector").GetInt32(), screen.DestinationSelector);
            Assert.Equal(expected.GetProperty("mapMode").GetInt32(), screen.MapMode);
            Assert.Equal(NullableInt(expected, "attributeOverride"),
                (int?)screen.AttributeOverride);
            Assert.Equal(expected.GetProperty("effectiveAttributesSha256").GetString(),
                screen.EffectiveAttributesSha256);
            Assert.Equal(screen.EffectiveAttributesSha256, Hash(catalog.ReadEffectiveAttributes(screen.MapIndex)));
            Assert.Equal(Ints(expected, "transferIndices"), screen.Transfers.Select(transfer => transfer.Index));
            Assert.Equal(Ints(expected, "usedTransferIndices"), screen.ReferencedTransferIndices);
            Assert.Equal(expected.GetProperty("uploads").GetArrayLength(), screen.Uploads.Count);
            foreach (var upload in screen.Uploads)
            {
                var source = expected.GetProperty("uploads")[upload.Order];
                var transfer = upload.Transfer;
                Assert.Equal(source.GetProperty("index").GetInt32(), transfer.Index);
                Assert.Equal(NullableInt(source, "commandOffset"), upload.CommandOffset);
                Assert.Equal(NullableInt(source, "compressionCommandOffset"), upload.CompressionCommandOffset);
                Assert.Equal(source.GetProperty("descriptorOffset").GetInt32(), transfer.DescriptorOffset);
                Assert.Equal(source.GetProperty("descriptorHex").GetString(), transfer.DescriptorHex);
                Assert.Equal(NullableInt(source, "romOffset"), transfer.RomOffset);
                Assert.Equal(source.GetProperty("bytes").GetInt32(), transfer.Bytes);
                Assert.Equal(source.GetProperty("vramBank").GetInt32(), transfer.VramBank);
                Assert.Equal(source.GetProperty("vramAddress").GetInt32(), transfer.VramAddress);
                Assert.Equal(source.GetProperty("sourceKind").GetString(), transfer.SourceKind);
                Assert.Equal(NullableInt(source, "compressionSelector"), transfer.CompressionSelector);
                Assert.Equal(transfer.CompressionSelector, upload.CompressedResource?.Index);
                Assert.Equal(source.GetProperty("sha256").GetString(), transfer.Sha256);
                Assert.Equal(transfer.Sha256, Hash(catalog.ReadUploadSource(screen.MapIndex, upload.Order)));
                Assert.Equal(transfer.Sha256, Hash(catalog.ReadTransferSource(screen.MapIndex, transfer.Index)));
            }

            Assert.Equal(screen.Palette.Sha256, Hash(catalog.ReadPalette(screen.MapIndex)));
            using var image = GbcRasterOracle.Image(catalog.Render(screen.MapIndex, TestContext.Current.CancellationToken));
            Assert.Equal(expected.GetProperty("width").GetInt32(), image.Width);
            Assert.Equal(expected.GetProperty("height").GetInt32(), image.Height);
            Assert.Equal(expected.GetProperty("rgbaSha256").GetString(), Hash(Pixels(image)));
        }
    }

    [Fact]
    public void NativeSelectorsScriptRootsAndAllSourceEvidenceAreRetained()
    {
        var rom = LoadRom();
        var catalog = GbcThps2ScreenCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        foreach (var screen in catalog.Screens)
        {
            var expected = ScreenGolden(golden, screen.MapIndex);
            var context = Assert.Single(screen.SelectorContexts);
            Assert.Equal(expected.GetProperty("scriptRootOffset").GetInt32(), context.ScriptRootOffset);
            Assert.Equal(NullableInt(expected, "selector"), context.Selector);
            Assert.Equal(Ints(expected, "transferCommandOffsets"), context.TransferCommandOffsets);
            Assert.Equal(expected.GetProperty("referencedContentSha256").GetString(), context.ReferencedContentSha256);
            foreach (var required in expected.GetProperty("requiredEvidence").EnumerateArray())
            {
                Assert.Contains(context.Evidence, evidence =>
                    evidence.RomOffset == required.GetProperty("offset").GetInt32()
                    && evidence.Role == required.GetProperty("role").GetString() &&
                    evidence.Hex == required.GetProperty("raw").GetString());
            }

            Assert.Contains(context.Evidence, evidence => evidence.Role == "complete-display-script"
                                                          && evidence.RomOffset == context.ScriptRootOffset);
            foreach (var evidence in context.Evidence)
            {
                Assert.Equal(evidence.Hex,
                    Convert.ToHexStringLower(rom.AsSpan(evidence.RomOffset, evidence.Hex.Length / 2)));
            }
        }

        // Both literal callers of the level template are retained, even though
        // they lead to the same graphics and palette for a given selector.
        var levelContext = Assert.Single(catalog.Screens.Single(screen => screen.MapIndex == 21).SelectorContexts);
        Assert.Equal([0x1B3DF, 0x1B4AC], levelContext.Evidence
            .Where(evidence => evidence.Role == "literal-script-selection")
            .Select(evidence => evidence.RomOffset));
    }

    [Fact]
    public void AuthoredAttributesRemainSeparateFromTheNativeOverride()
    {
        var catalog = GbcThps2ScreenCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        foreach (var mapIndex in Enumerable.Range(33, 8))
        {
            Assert.All(catalog.ReadAttributes(mapIndex), value => Assert.Equal((byte)0, value));
            Assert.All(catalog.ReadEffectiveAttributes(mapIndex), value => Assert.Equal((byte)4, value));
            Assert.Equal(360, catalog.ReadEffectiveAttributes(mapIndex).Length);
            Assert.NotEqual(catalog.Maps[mapIndex].AttributesSha256,
                catalog.Screens.Single(screen => screen.MapIndex == mapIndex).EffectiveAttributesSha256);
        }

        Assert.Equal(5, catalog.Maps[8].XTiles);
        Assert.Equal(5, catalog.Maps[8].YTiles);
        Assert.Equal(10, catalog.Maps[8].WidthTiles);
        Assert.Equal(10, catalog.Maps[8].HeightTiles);
    }

    [Fact]
    public void CompressedMenuSourcesRetainEncodedDecodedAndUploadedExtents()
    {
        var catalog = GbcThps2ScreenCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        Assert.Equal(17, GbcThps2ScreenCatalog.CompressedSelectorCount);
        Assert.Equal([0, 3], catalog.CompressedResources.Select(resource => resource.Index));
        foreach (var resource in catalog.CompressedResources)
        {
            var expected = golden.RootElement.GetProperty("compressed").EnumerateArray()
                .Single(record => record.GetProperty("selector").GetInt32() == resource.Index);
            var decode = expected.GetProperty("decode");
            Assert.Equal(expected.GetProperty("descriptor_offset").GetInt32(), resource.DescriptorOffset);
            Assert.Equal(expected.GetProperty("descriptor_hex").GetString(), resource.DescriptorHex);
            Assert.Equal(expected.GetProperty("source_offset").GetInt32(), resource.RomOffset);
            Assert.Equal(expected.GetProperty("requested_bytes").GetInt32(), resource.RequestedBytes);
            Assert.Equal(expected.GetProperty("decoded_bytes").GetInt32(), resource.DecodedBytes);
            Assert.Equal(decode.GetProperty("consumed_size").GetInt32(), resource.StoredBytes);
            Assert.Equal(decode.GetProperty("stored_header_u16").GetInt32(), resource.HeaderValue);
            Assert.Equal(decode.GetProperty("final_token_overshoot").GetInt32(), resource.FinalTokenExtraBytes);
            Assert.Equal(decode.GetProperty("source_sha256").GetString(), resource.StoredSha256);
            Assert.Equal(decode.GetProperty("decoded_sha256").GetString(), resource.DecodedSha256);
            Assert.Equal(resource.StoredBytes, catalog.ReadCompressedSource(resource.Index).Length);
            Assert.Equal(resource.DecodedBytes, catalog.ReadCompressedDecoded(resource.Index).Length);
            Assert.Equal(resource.StoredSha256, Hash(catalog.ReadCompressedSource(resource.Index)));
            Assert.Equal(resource.DecodedSha256, Hash(catalog.ReadCompressedDecoded(resource.Index)));
        }

        var menu = catalog.Screens.Single(screen => screen.MapIndex == 7);
        Assert.Equal([21, 22, 20, 23], menu.Uploads.Select(upload => upload.Transfer.Index));
        Assert.Equal([20, 21], menu.ReferencedTransferIndices);
        Assert.Equal([22], catalog.Screens.Single(screen => screen.MapIndex == 8).ReferencedTransferIndices);
        Assert.Equal([0x18553, 0x18553, 0x18559, 0x18561],
            menu.Uploads.Select(upload => upload.CommandOffset!.Value));
        Assert.Equal(catalog.ReadCompressedDecoded(0), catalog.ReadUploadSource(7, 2));
        Assert.Equal(catalog.ReadCompressedDecoded(3), catalog.ReadUploadSource(7, 3));
        // Preserve the unused OBJ upload as evidence; it is not a background tile owner.
        Assert.Equal(960, menu.Uploads[3].Transfer.Bytes);
        Assert.DoesNotContain(23, menu.ReferencedTransferIndices);
    }

    [Fact]
    public void NativeBootFramesMatchSourceTilesAndExplicitCapturedFadePalettes()
    {
        var catalog = GbcThps2ScreenCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        foreach (var capture in golden.RootElement.GetProperty("captures").EnumerateArray())
        {
            var mapIndex = capture.GetProperty("mapIndex").GetInt32();
            var screen = catalog.Screens.Single(item => item.MapIndex == mapIndex);
            var map = catalog.Maps[mapIndex];
            var vram = new byte[16384];
            foreach (var upload in screen.Uploads)
            {
                catalog.ReadUploadSource(mapIndex, upload.Order).CopyTo(vram,
                    upload.Transfer.VramBank * 8192 + upload.Transfer.VramAddress - 0x8000);
            }

            Assert.Equal(720, capture.GetProperty("matchedMapAndAttributeBytes").GetInt32());
            Assert.All(capture.GetProperty("transferComparisons").EnumerateArray(),
                transfer => Assert.True(transfer.GetProperty("full_range_matches").GetBoolean()));
            var palette = Convert.FromHexString(capture.GetProperty("rawPaletteHex").GetString()!);
            using var nativePaletteImage = GbcRasterOracle.Image(GbcGraphics.RenderTilemap(vram, catalog.ReadTileIndices(mapIndex),
                catalog.ReadEffectiveAttributes(mapIndex), palette, map.WidthTiles, map.HeightTiles, false));
            var nativeHash = capture.GetProperty("native_rgba_sha256").GetString();
            Assert.Equal(nativeHash, Hash(Pixels(nativePaletteImage)));
            using var authoredImage = GbcRasterOracle.Image(catalog.Render(mapIndex, TestContext.Current.CancellationToken));
            Assert.Equal(capture.GetProperty("authored_rgba_sha256").GetString(), Hash(Pixels(authoredImage)));
            if (capture.GetProperty("different_rgba_channels").GetInt32() == 0)
            {
                Assert.Equal(nativeHash, Hash(Pixels(authoredImage)));
            }
            else
            {
                Assert.NotEqual(nativeHash, Hash(Pixels(authoredImage)));
                Assert.NotEqual(catalog.ReadPalette(mapIndex), palette);
            }
        }
    }

    [Fact]
    public void UnknownOwnersRuntimePalettesAndUnverifiedRomsStayUnsupported()
    {
        Assert.False(GbcThps2ScreenCatalog.IsSupported([]));
        Assert.Throws<InvalidDataException>(() => GbcThps2ScreenCatalog.Load([], TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcThps2ScreenCatalog.Load(new byte[2097152], TestContext.Current.CancellationToken));
        var rom = LoadRom();
        var catalog = GbcThps2ScreenCatalog.Load(rom, TestContext.Current.CancellationToken);
        Assert.Equal([1, 3, 4, 5, 6, 9, 14, 20], catalog.Maps.Where(map => map.MapRomOffset.HasValue
            && catalog.Screens.All(screen => screen.MapIndex != map.Index)).Select(map => map.Index));
        foreach (var map in catalog.Maps.Where(map => catalog.Screens.All(screen => screen.MapIndex != map.Index)))
        {
            Assert.Throws<InvalidDataException>(() => catalog.Render(map.Index, TestContext.Current.CancellationToken));
            Assert.Throws<InvalidDataException>(() => catalog.ReadEffectiveAttributes(map.Index));
            Assert.Equal(map.MapBytes, catalog.ReadMapSource(map.Index).Length);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.Render(45, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadMapDescriptor(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadTransferSource(7, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadUploadSource(7, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadUploadSource(7, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadCompressedSource(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadCompressedDecoded(17));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadPaletteSource(42));
        Assert.Throws<InvalidDataException>(() => catalog.ReadPaletteSource(2));
        rom[^1] ^= 1;
        Assert.False(GbcThps2ScreenCatalog.IsSupported(rom));
        Assert.Throws<InvalidDataException>(() => GbcThps2ScreenCatalog.Load(rom, TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => GbcThps2ScreenCatalog.Load(rom, new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() => catalog.Render(7, new CancellationToken(true)));
    }

    [Fact]
    public void CallerMutationsCannotAlterRawSourcesOrOwnedPixels()
    {
        var rom = LoadRom();
        var catalog = GbcThps2ScreenCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var before = GbcRasterOracle.Image(catalog.Render(7, TestContext.Current.CancellationToken));
        var originalHash = Hash(Pixels(before));
        Array.Fill(rom, (byte)0);
        byte[][] sources =
        [
            catalog.ReadTileIndices(7), catalog.ReadAttributes(7), catalog.ReadEffectiveAttributes(7),
            catalog.ReadMapDescriptor(7), catalog.ReadMapSource(7), catalog.ReadMetatileSource(7),
            catalog.ReadPalette(7),
            catalog.ReadTransferSource(7, 20), catalog.ReadUploadSource(7, 2), catalog.ReadCompressedSource(0),
            catalog.ReadCompressedDecoded(0)
        ];
        foreach (var source in sources)
        {
            Array.Fill(source, (byte)0);
        }

        using var after = GbcRasterOracle.Image(catalog.Render(7, TestContext.Current.CancellationToken));
        Assert.Equal(originalHash, Hash(Pixels(after)));
        Array.Fill(catalog.ReadEffectiveAttributes(33), (byte)0);
        Assert.All(catalog.ReadEffectiveAttributes(33), value => Assert.Equal((byte)4, value));
    }

    private byte[] LoadRom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)");
        Assert.SkipWhen(path == null, "THPS2 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private JsonDocument LoadGolden()
    {
        Assert.SkipWhen(paths.GoldenFilesDir == null, "GBC goldens unavailable");
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir, "GbcThps2Screens.json")));
    }

    private static JsonElement ScreenGolden(JsonDocument golden, int mapIndex)
    {
        return golden.RootElement.GetProperty("screens")
            .EnumerateArray().Single(record => record.GetProperty("mapIndex").GetInt32() == mapIndex);
    }

    private static IEnumerable<int> Ints(JsonElement element, string property)
    {
        return element.GetProperty(property)
            .EnumerateArray().Select(value => value.GetInt32());
    }

    private static int? NullableInt(JsonElement element, string property)
    {
        return element.GetProperty(property).ValueKind == JsonValueKind.Null
            ? null
            : element.GetProperty(property).GetInt32();
    }

    private static byte[] Pixels(Image<Rgba32> image)
    {
        var bytes = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(bytes);
        return bytes;
    }

    private static string Hash(byte[] data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }
}