using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps1ScreenCatalogTests(TestPaths paths)
{
    [Fact]
    public void StaticMapExtentAndAllExpandedRectanglesMatchIndependentReference()
    {
        var catalog = GbcThps1ScreenCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        Assert.Equal(58, catalog.Maps.Count);
        Assert.Equal(53, catalog.Maps.Count(map => map.MapRomOffset.HasValue));
        Assert.Equal([0, 1, 23, 25, 26],
            catalog.Maps.Where(map => !map.MapRomOffset.HasValue).Select(map => map.Index));
        foreach (var map in catalog.Maps)
        {
            var expected = golden.RootElement.GetProperty("maps")[map.Index];
            Assert.Equal(expected.GetProperty("descriptorHex").GetString(), map.DescriptorHex);
            Assert.Equal(expected.GetProperty("widthTiles").GetInt32(), map.WidthTiles);
            Assert.Equal(expected.GetProperty("heightTiles").GetInt32(), map.HeightTiles);
            Assert.Equal(expected.GetProperty("mapSha256").GetString(), map.MapSha256);
            Assert.Equal(expected.GetProperty("tilesSha256").GetString(), map.TilesSha256);
            Assert.Equal(expected.GetProperty("attributesSha256").GetString(), map.AttributesSha256);
            if (!map.MapRomOffset.HasValue)
            {
                continue;
            }

            Assert.Equal(map.TilesSha256, Hash(catalog.ReadTileIndices(map.Index)));
            Assert.Equal(map.AttributesSha256, Hash(catalog.ReadAttributes(map.Index)));
        }

        // 7:4522 is consumed by 0CAF as a different scrolling-map layout.
        Assert.Equal(0x1C522, catalog.Maps[^1].DescriptorOffset + 8);
    }

    [Fact]
    public void FiftyTwoSourceBoundBackgroundsMatchIndependentRgbaAndOwnership()
    {
        var catalog = GbcThps1ScreenCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        Assert.Equal(52, catalog.Screens.Count);
        foreach (var screen in catalog.Screens)
        {
            var expected = golden.RootElement.GetProperty("screens").EnumerateArray()
                .Single(record => record.GetProperty("mapIndex").GetInt32() == screen.MapIndex);
            Assert.Equal(NullableInt(expected, "mapCommandOffset"), screen.MapCommandOffset);
            Assert.Equal(NullableInt(expected, "transferCommandOffset"), screen.TransferCommandOffset);
            Assert.Equal(NullableInt(expected, "paletteCommandOffset"), screen.PaletteCommandOffset);
            Assert.Equal(expected.GetProperty("bgPaletteIndex").GetInt32(), screen.Palette.Index);
            Assert.Equal(expected.GetProperty("transferIndices").EnumerateArray().Select(value => value.GetInt32()),
                screen.Transfers.Select(transfer => transfer.Index));
            Assert.Equal(expected.GetProperty("usedTransferIndices").EnumerateArray().Select(value => value.GetInt32()),
                screen.ReferencedTransferIndices);
            foreach (var transfer in screen.Transfers)
            {
                Assert.Equal(transfer.Sha256, Hash(catalog.ReadTransferSource(screen.MapIndex, transfer.Index)));
            }

            Assert.Equal(screen.Palette.Sha256, Hash(catalog.ReadPalette(screen.MapIndex)));
            using var image = GbcRasterOracle.Image(catalog.Render(screen.MapIndex, TestContext.Current.CancellationToken));
            Assert.Equal(expected.GetProperty("width").GetInt32(), image.Width);
            Assert.Equal(expected.GetProperty("height").GetInt32(), image.Height);
            Assert.Equal(expected.GetProperty("rgbaSha256").GetString(), Hash(Pixels(image)));
        }

        Assert.Equal([23, 24, 118],
            catalog.Screens.Single(screen => screen.MapIndex == 5).ReferencedTransferIndices);
        Assert.Equal([133, 134],
            catalog.Screens.Single(screen => screen.MapIndex == 29).ReferencedTransferIndices);
    }

    [Fact]
    public void AllNativeSelectionContextsArePreservedAndHaveEqualReferencedContent()
    {
        var rom = LoadRom();
        var catalog = GbcThps1ScreenCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        Assert.Equal(103, catalog.Screens.Sum(screen => screen.SelectorContexts.Count));
        foreach (var screen in catalog.Screens)
        {
            var expected = golden.RootElement.GetProperty("screens").EnumerateArray()
                .Single(record => record.GetProperty("mapIndex").GetInt32() == screen.MapIndex)
                .GetProperty("selectorContexts");
            Assert.Equal(expected.GetArrayLength(), screen.SelectorContexts.Count);
            for (var index = 0; index < screen.SelectorContexts.Count; index++)
            {
                var context = screen.SelectorContexts[index];
                var source = expected[index];
                Assert.Equal(source.GetProperty("kind").GetString(), context.Kind);
                Assert.Equal(NullableInt(source, "scriptRootOffset"), context.ScriptRootOffset);
                Assert.Equal(NullableInt(source, "outerSelector"), context.OuterSelector);
                Assert.Equal(NullableInt(source, "innerSelector"), context.InnerSelector);
                Assert.Equal(source.GetProperty("transferIndices").EnumerateArray().Select(value => value.GetInt32()),
                    context.Transfers.Select(transfer => transfer.Index));
                Assert.Equal(
                    source.GetProperty("usedTransferIndices").EnumerateArray().Select(value => value.GetInt32()),
                    context.ReferencedTransferIndices);
                Assert.Equal(source.GetProperty("bgPaletteIndex").GetInt32(), context.Palette.Index);
                Assert.Equal(source.GetProperty("referencedContentSha256").GetString(),
                    context.ReferencedContentSha256);
                Assert.Equal(screen.SelectorContexts[0].ReferencedContentSha256, context.ReferencedContentSha256);
                foreach (var evidence in context.Evidence)
                {
                    Assert.Equal(evidence.Hex,
                        Convert.ToHexStringLower(rom.AsSpan(evidence.RomOffset, evidence.Hex.Length / 2)));
                }
            }
        }

        // Different native contexts keep their additional sprite transfers;
        // these must not silently disappear when background pixels are equal.
        var modeSelect = catalog.Screens.Single(screen => screen.MapIndex == 33);
        Assert.Equal(2, modeSelect.SelectorContexts.Count);
        Assert.Contains(modeSelect.SelectorContexts,
            context => context.Transfers.Any(transfer => transfer.Index == 25));
        Assert.Contains(modeSelect.SelectorContexts,
            context => context.Transfers.All(transfer => transfer.Index != 25));
    }

    [Fact]
    public void UnknownOwnershipNullMapsAndUnverifiedCartridgesCannotRender()
    {
        Assert.False(GbcThps1ScreenCatalog.IsSupported([]));
        Assert.Throws<InvalidDataException>(() => GbcThps1ScreenCatalog.Load([], TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcThps1ScreenCatalog.Load(new byte[1048576], TestContext.Current.CancellationToken));
        var rom = LoadRom();
        var catalog = GbcThps1ScreenCatalog.Load(rom, TestContext.Current.CancellationToken);
        Assert.Equal([2], catalog.Maps.Where(map => map.MapRomOffset.HasValue
                                                            && catalog.Screens.All(screen => screen.MapIndex != map.Index))
            .Select(map => map.Index));
        foreach (var map in catalog.Maps.Where(map => catalog.Screens.All(screen => screen.MapIndex != map.Index)))
        {
            Assert.Throws<InvalidDataException>(() => catalog.Render(map.Index, TestContext.Current.CancellationToken));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.Render(58, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadMapDescriptor(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadTransferSource(5, 133));
        rom[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => GbcThps1ScreenCatalog.Load(rom, TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => GbcThps1ScreenCatalog.Load(rom, new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() => catalog.Render(5, new CancellationToken(true)));
    }

    [Fact]
    public void CallerMutationsCannotAlterAuthoredBackground()
    {
        var rom = LoadRom();
        var catalog = GbcThps1ScreenCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var before = GbcRasterOracle.Image(catalog.Render(5, TestContext.Current.CancellationToken));
        var hash = Hash(Pixels(before));
        Array.Fill(rom, (byte)0);
        Array.Fill(catalog.ReadTileIndices(5), (byte)0);
        Array.Fill(catalog.ReadAttributes(5), (byte)0);
        Array.Fill(catalog.ReadMapDescriptor(5), (byte)0);
        Array.Fill(catalog.ReadPalette(5), (byte)0);
        Array.Fill(catalog.ReadTransferSource(5, 118), (byte)0);
        using var after = GbcRasterOracle.Image(catalog.Render(5, TestContext.Current.CancellationToken));
        Assert.Equal(hash, Hash(Pixels(after)));
    }

    private byte[] LoadRom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater (2000-3, GBC - Final)");
        Assert.SkipWhen(path == null, "THPS1 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private JsonDocument LoadGolden()
    {
        Assert.SkipWhen(paths.GoldenFilesDir == null, "GBC goldens unavailable");
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir, "GbcThps1Screens.json")));
    }

    private static byte[] Pixels(Image<Rgba32> image)
    {
        var bytes = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(bytes);
        return bytes;
    }

    private static int? NullableInt(JsonElement element, string property)
    {
        return element.GetProperty(property).ValueKind == JsonValueKind.Null
            ? null
            : element.GetProperty(property).GetInt32();
    }

    private static string Hash(byte[] data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }
}