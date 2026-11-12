using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps1LevelCatalogTests(TestPaths paths)
{
    [Fact]
    public void AllFiveFullScrollingBackgroundsMatchIndependentRastersIncludingTallFinalLevel()
    {
        var catalog = GbcThps1LevelCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        long pixels = 0;
        Assert.Equal(5, catalog.Levels.Count);
        foreach (var level in catalog.Levels)
        {
            var expected = golden.RootElement.GetProperty("levels")[level.Index];
            Assert.Equal(I(expected, "mapIndex"), level.MapIndex);
            Assert.Equal(I(expected, "width"), level.PixelWidth);
            Assert.Equal(I(expected, "height"), level.PixelHeight);
            using var image = GbcRasterOracle.Image(catalog.RenderBackground(level.Index, TestContext.Current.CancellationToken));
            Assert.Equal(level.PixelWidth, image.Width);
            Assert.Equal(level.PixelHeight, image.Height);
            var rgba = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(rgba);
            Assert.Equal(S(expected, "rgbaSha256"), Hash(rgba));
            pixels += (long)image.Width * image.Height;
        }

        Assert.Equal(20185088, pixels);
        Assert.Equal(10240, catalog.Levels[4].PixelHeight);
        Assert.Equal(1280, catalog.Levels[4].HeightTiles);
    }

    [Fact]
    public void AllNativeSourceRangesChunkPointersDictionariesAndUploadsRemainExact()
    {
        var rom = Rom();
        var catalog = GbcThps1LevelCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = Golden();
        var chunks = 0;
        var transfers = 0;
        foreach (var level in catalog.Levels)
        {
            var expected = golden.RootElement.GetProperty("levels")[level.Index];
            Assert.Equal(I(expected, "descriptorOffset"), level.Descriptor.RomOffset);
            Assert.Equal(S(expected, "descriptorHex"), level.DescriptorHex);
            Assert.Equal(level.DescriptorHex, Convert.ToHexStringLower(catalog.ReadDescriptor(level.Index)));
            CheckSource(rom, level.Descriptor);
            Assert.Equal(I(expected, "gridOffset"), level.Grid.RomOffset);
            Assert.Equal(I(expected, "gridBank"), level.Grid.Bank);
            Assert.Equal(I(expected, "gridAddress"), level.Grid.Address);
            Assert.Equal(S(expected, "gridSha256"), Hash(catalog.ReadGrid(level.Index)));
            Assert.Equal(level.WidthChunks * level.HeightChunks, level.Grid.Bytes);
            CheckSource(rom, level.Grid);
            Assert.Equal(I(expected, "chunkTableOffset"), level.ChunkPointerTable.RomOffset);
            Assert.Equal(I(expected, "chunkTablePrefixBytes"), level.ChunkPointerTable.Bytes);
            Assert.Equal(S(expected, "chunkTablePrefixSha256"), Hash(catalog.ReadChunkPointerTable(level.Index)));
            CheckSource(rom, level.ChunkPointerTable);
            Assert.Equal(I(expected, "dictionaryOffset"), level.MetatileDictionary.RomOffset);
            Assert.Equal(I(expected, "dictionaryPrefixBytes"), level.MetatileDictionary.Bytes);
            Assert.Equal(S(expected, "dictionarySha256"), Hash(catalog.ReadMetatileDictionary(level.Index)));
            CheckSource(rom, level.MetatileDictionary);
            Assert.Equal(S(expected, "tilesSha256"), level.TileIndicesSha256);
            Assert.Equal(level.TileIndicesSha256, Hash(catalog.ReadTileIndices(level.Index)));
            Assert.Equal(S(expected, "attributesSha256"), level.AttributesSha256);
            Assert.Equal(level.AttributesSha256, Hash(catalog.ReadAttributes(level.Index)));
            foreach (var chunk in level.Chunks)
            {
                var reference = expected.GetProperty("chunks").EnumerateArray()
                    .Single(value => I(value, "index") == chunk.Index);
                Assert.Equal(I(reference, "pointerOffset"), chunk.Pointer.RomOffset);
                Assert.Equal(S(reference, "pointerHex"), chunk.PointerHex);
                Assert.Equal(I(reference, "bank"), chunk.Data.Bank);
                Assert.Equal(I(reference, "address"), chunk.Data.Address);
                Assert.Equal(I(reference, "romOffset"), chunk.Data.RomOffset);
                Assert.Equal(512, chunk.Data.Bytes);
                Assert.Equal(S(reference, "sha256"), Hash(catalog.ReadChunk(level.Index, chunk.Index)));
                CheckSource(rom, chunk.Pointer);
                CheckSource(rom, chunk.Data);
                chunks++;
            }

            Assert.Equal(expected.GetProperty("referencedTransfers").EnumerateArray().Select(value => value.GetInt32()),
                level.ReferencedTransferIndices);
            foreach (var transfer in level.Transfers)
            {
                var reference = expected.GetProperty("orderedTransfers")[transfers % 9];
                Assert.Equal(I(reference, "index"), transfer.Index);
                Assert.Equal(I(reference, "offset"), transfer.Descriptor.RomOffset);
                Assert.Equal(S(reference, "raw"), transfer.DescriptorHex);
                Assert.Equal(I(reference, "physical_source"), transfer.Data.RomOffset);
                Assert.Equal(I(reference, "source_address"), transfer.Data.Address);
                Assert.Equal(I(reference, "source_bank"), transfer.Data.Bank);
                Assert.Equal(I(reference, "count") * 16, transfer.Data.Bytes);
                Assert.Equal(I(reference, "destination_address"), transfer.VramAddress);
                Assert.Equal(I(reference, "bank_and_flag") >> 7, transfer.VramBank);
                Assert.Equal(rom.AsSpan(transfer.Data.RomOffset, transfer.Data.Bytes).ToArray(),
                    catalog.ReadTransferSource(level.Index, transfer.Index));
                CheckSource(rom, transfer.Descriptor);
                CheckSource(rom, transfer.Data);
                transfers++;
            }

            Assert.Equal(I(expected, "scriptPointerOffset"), level.ScriptPointer.RomOffset);
            Assert.Equal(I(expected, "scriptOffset"), level.Script.RomOffset);
            Assert.Equal(28, catalog.ReadScript(level.Index).Length);
            CheckSource(rom, level.ScriptPointer);
            CheckSource(rom, level.Script);
            Assert.Equal(12, level.SelectorEvidence.Count);
            foreach (var evidence in level.SelectorEvidence)
            {
                CheckSource(rom, evidence.Source);
                Assert.Equal(evidence.Hex,
                    Convert.ToHexStringLower(rom.AsSpan(evidence.Source.RomOffset, evidence.Source.Bytes)));
            }

            Assert.Contains("Required prefix", level.MetatileExtentPolicy);
            Assert.Contains("vertical", level.GridOrder);
        }

        Assert.Equal(160, chunks);
        Assert.Equal(45, transfers);
    }

    [Fact]
    public void InitialMapRingsAndEffectivePalettesMatchDirectNativeBytesForAllFiveContexts()
    {
        var catalog = GbcThps1LevelCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var count = 0;
        var paletteDifferences = 0;
        foreach (var expected in golden.RootElement.GetProperty("nativeInitial").EnumerateArray())
        {
            var index = I(expected, "levelIndex");
            var level = catalog.Levels[index];
            Assert.Equal(S(expected, "descriptorHex"), level.DescriptorHex);
            var nativeTiles = Convert.FromHexString(S(expected, "wramTilesHex"));
            var nativeAttributes = Convert.FromHexString(S(expected, "wramAttributesHex"));
            var tiles = catalog.ReadTileIndices(index);
            var attrs = catalog.ReadAttributes(index);
            var left = (I(expected, "cameraX") - 48) & ~15;
            var top = (I(expected, "cameraY") - 48) & ~15;
            for (var y = top; y < top + 256; y += 8)
            {
                for (var x = left; x < left + 256; x += 8)
                {
                    if (x < 0 || y < 0 || x >= level.PixelWidth || y >= level.PixelHeight)
                    {
                        continue;
                    }

                    var cell = y / 8 * level.WidthTiles + x / 8;
                    var ring = ((y / 8) & 31) * 32 + ((x / 8) & 31);
                    Assert.Equal(nativeTiles[ring], tiles[cell]);
                    Assert.Equal(nativeAttributes[ring], attrs[cell]);
                    count++;
                }
            }

            var actualPalette = catalog.ReadEffectivePalette(index);
            Assert.Equal(S(expected, "effectivePaletteHex"), Convert.ToHexStringLower(actualPalette));
            Assert.Equal(level.Palette.EffectiveSha256, Hash(actualPalette));
            var raw = catalog.ReadRawPalette(index);
            var source = golden.RootElement.GetProperty("levels")[index].GetProperty("palette");
            Assert.Equal(S(source, "source_hex"), Convert.ToHexStringLower(raw));
            Assert.Equal(S(source, "source_sha256"), level.Palette.RawSource.Sha256);
            Assert.Equal(I(source, "index"), level.Palette.Index);
            Assert.Equal(I(source, "offset"), level.Palette.Pointer.RomOffset);
            Assert.Equal(I(source, "source_offset"), level.Palette.RawSource.RomOffset);
            paletteDifferences += raw.Where((value, offset) => value != actualPalette[offset]).Count();
        }

        Assert.Equal(4096, count);
        Assert.True(paletteDifferences > 0);
    }

    [Fact]
    public void SourceAndReturnedBuffersCannotMutateCatalogAndUnsupportedCallsStayBounded()
    {
        var rom = Rom();
        var catalog = GbcThps1LevelCatalog.Load(rom, TestContext.Current.CancellationToken);
        var expectedTiles = catalog.Levels[4].TileIndicesSha256;
        Array.Fill(rom, (byte)0);
        foreach (var data in new[]
                 {
                     catalog.ReadGrid(4), catalog.ReadChunkPointerTable(4), catalog.ReadChunk(4, 0),
                     catalog.ReadMetatileDictionary(4), catalog.ReadTileIndices(4), catalog.ReadAttributes(4),
                     catalog.ReadRawPalette(4), catalog.ReadEffectivePalette(4), catalog.ReadTransferSource(4, 62),
                     catalog.ReadScript(4), catalog.ReadDescriptor(4)
                 })
        {
            Array.Fill(data, (byte)0);
        }

        Assert.Equal(expectedTiles, Hash(catalog.ReadTileIndices(4)));
        Assert.Equal(catalog.Levels[4].Palette.EffectiveSha256, Hash(catalog.ReadEffectivePalette(4)));
        Assert.Equal(catalog.Levels[4].Grid.Sha256, Hash(catalog.ReadGrid(4)));
        Assert.False(GbcThps1LevelCatalog.IsSupported(rom));
        Assert.Throws<InvalidDataException>(() => GbcThps1LevelCatalog.Load(rom, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcThps1LevelCatalog.Load([], TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderBackground(5, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadGrid(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadChunk(0, 255));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadTransferSource(4, 9));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => GbcThps1LevelCatalog.Load([], cancelled.Token));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderBackground(4, cancelled.Token));
    }

    private static void CheckSource(byte[] rom, GbcThps1LevelCatalog.Source source)
    {
        Assert.Equal(source.Bank * 16384 + source.Address - (source.Bank == 0 ? 0 : 0x4000), source.RomOffset);
        Assert.InRange(source.Address, source.Bank == 0 ? 0 : 0x4000,
            (source.Bank == 0 ? 0x4000 : 0x8000) - source.Bytes);
        Assert.Equal(Hash(rom.AsSpan(source.RomOffset, source.Bytes)), source.Sha256);
        Assert.Equal(source.RomOffset + source.Bytes, source.RomEndExclusive);
    }

    private JsonDocument Golden()
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps1Levels.json")));
    }

    private byte[] Rom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater (2000-3, GBC - Final)");
        Assert.SkipWhen(path == null, "THPS1 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private static int I(JsonElement value, string name)
    {
        return value.GetProperty(name).GetInt32();
    }

    private static string S(JsonElement value, string name)
    {
        return value.GetProperty(name).GetString()!;
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}