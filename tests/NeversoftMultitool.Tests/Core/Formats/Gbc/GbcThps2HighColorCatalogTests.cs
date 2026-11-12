using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps2HighColorCatalogTests(TestPaths paths)
{
    [Fact]
    public void ExactSourceExtentsAndCompleteTileOwnersMatchIndependentCensus()
    {
        var rom = LoadRom();
        var catalog = GbcThps2HighColorCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        var expected = golden.RootElement;
        Assert.Equal(expected.GetProperty("romSha256").GetString(), catalog.RomSha256);
        AssertRegion(expected.GetProperty("rows"), catalog.RowOffsetTable, catalog.ReadRowOffsets());
        AssertRegion(expected.GetProperty("tileMap"), catalog.TileMapSource, catalog.ReadTileIndices());
        AssertRegion(expected.GetProperty("attributes"), catalog.AttributeSource, catalog.ReadAttributes());
        AssertRegion(expected.GetProperty("paletteStream"), catalog.PaletteStreamSource, catalog.ReadPaletteStream());
        Assert.Equal(0x6407F, catalog.RowOffsetTable.RomOffset + catalog.RowOffsetTable.Bytes);
        Assert.Equal(catalog.AttributeSource.RomOffset, catalog.TileMapSource.RomOffset + catalog.TileMapSource.Bytes);
        Assert.Equal(catalog.PaletteStreamSource.RomOffset,
            catalog.AttributeSource.RomOffset + catalog.AttributeSource.Bytes);
        Assert.Equal(0x653CF, catalog.PaletteStreamSource.RomOffset + catalog.PaletteStreamSource.Bytes);
        var rows = catalog.ReadRowOffsets();
        for (var row = 0; row < 18; row++)
        {
            Assert.Equal(expected.GetProperty("rowDestinationOffsets")[row].GetInt32(),
                BinaryPrimitives.ReadUInt16LittleEndian(rows.AsSpan(row * 2, 2)));
        }

        Assert.Equal([90, 91, 92], catalog.Transfers.Select(transfer => transfer.Index));
        Assert.Equal([128, 128, 104], catalog.Transfers.Select(transfer => transfer.ReferencedTileCount));
        Assert.Equal(360, catalog.Transfers.Sum(transfer => transfer.ReferencedTileCount));
        foreach (var transfer in catalog.Transfers)
        {
            var source = expected.GetProperty("uploads").EnumerateArray()
                .Single(item => item.GetProperty("index").GetInt32() == transfer.Index);
            AssertTransfer(source, transfer, catalog.ReadTransferSource(transfer.Index));
        }

        foreach (var evidence in catalog.Evidence)
        {
            Assert.Equal(evidence.Hex,
                Convert.ToHexStringLower(rom.AsSpan(evidence.RomOffset, evidence.Hex.Length / 2)));
        }

        foreach (var excerpt in expected.GetProperty("sourceExcerpts").EnumerateArray())
        {
            var evidence =
                Assert.Single(catalog.Evidence, item => item.RomOffset == excerpt.GetProperty("offset").GetInt32());
            Assert.Equal(excerpt.GetProperty("bytes").GetInt32(), evidence.Hex.Length / 2);
            Assert.Equal(excerpt.GetProperty("sha256").GetString(), Hash(Convert.FromHexString(evidence.Hex)));
        }
    }

    [Fact]
    public void AllPaletteChunksAndOneHundredFortyFourScanlinesMatchNativeProvenSchedule()
    {
        var catalog = GbcThps2HighColorCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        var stream = catalog.ReadPaletteStream();
        Assert.Equal(4224, stream.Length);
        Assert.Equal(132, catalog.PaletteChunks.Count);
        foreach (var chunk in catalog.PaletteChunks)
        {
            var expected = golden.RootElement.GetProperty("paletteChunks")[chunk.Index];
            Assert.Equal(expected.GetProperty("offset").GetInt32(), chunk.RomOffset);
            Assert.Equal(expected.GetProperty("bytes").GetInt32(), chunk.Bytes);
            Assert.Equal(expected.GetProperty("firstPaletteSlot").GetInt32(), chunk.FirstPaletteSlot);
            Assert.Equal(expected.GetProperty("sha256").GetString(), chunk.Sha256);
            Assert.Equal(chunk.Sha256, Hash(stream.AsSpan(chunk.Index * 32, 32).ToArray()));
        }

        Assert.Equal(144, catalog.Scanlines.Count);
        foreach (var line in catalog.Scanlines)
        {
            var expected = golden.RootElement.GetProperty("scanlinePaletteSchedule")[line.Y];
            Assert.Equal(expected.GetProperty("slots0Through3Chunk").GetInt32(), line.FirstHalfChunk);
            Assert.Equal(expected.GetProperty("slots4Through7Chunk").GetInt32(), line.SecondHalfChunk);
            var palette = new byte[64];
            stream.AsSpan(line.FirstHalfChunk * 32, 32).CopyTo(palette);
            stream.AsSpan(line.SecondHalfChunk * 32, 32).CopyTo(palette.AsSpan(32));
            Assert.Equal(expected.GetProperty("effectivePaletteSha256").GetString(), Hash(palette));
        }

        Assert.Equal((0, 1), (catalog.Scanlines[0].FirstHalfChunk, catalog.Scanlines[0].SecondHalfChunk));
        Assert.Equal((2, 1), (catalog.Scanlines[1].FirstHalfChunk, catalog.Scanlines[1].SecondHalfChunk));
        Assert.Equal((2, 3), (catalog.Scanlines[2].FirstHalfChunk, catalog.Scanlines[2].SecondHalfChunk));
        Assert.All(catalog.Scanlines.Skip(130),
            line => Assert.Equal((130, 131), (line.FirstHalfChunk, line.SecondHalfChunk)));
    }

    [Fact]
    public void AuthoredRasterEqualsIndependentPixelsAndFourOriginalNativeFramebuffers()
    {
        var catalog = GbcThps2HighColorCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        using var image = GbcRasterOracle.Image(catalog.RenderBackground(TestContext.Current.CancellationToken));
        Assert.Equal(160, image.Width);
        Assert.Equal(144, image.Height);
        var actualHash = Hash(Pixels(image));
        Assert.Equal(golden.RootElement.GetProperty("backgroundRgbaSha256").GetString(), actualHash);
        var nativeFrames = golden.RootElement.GetProperty("captureComparisons").EnumerateArray()
            .Where(frame => !frame.GetProperty("promptVisible").GetBoolean()).ToArray();
        Assert.Equal(4, nativeFrames.Length);
        foreach (var frame in nativeFrames)
        {
            Assert.Equal(frame.GetProperty("nativeRgbaSha256").GetString(), actualHash);
            Assert.Equal(0, frame.GetProperty("mapAndAttributeDifferences").GetInt32());
            Assert.All(frame.GetProperty("uploads").EnumerateArray(),
                upload => Assert.True(upload.GetProperty("exact").GetBoolean()));
            Assert.True(frame.GetProperty("nativeFinalBackgroundPaletteMatchesSource").GetBoolean());
        }

        var withPrompt = Assert.Single(golden.RootElement.GetProperty("captureComparisons").EnumerateArray()
, frame => frame.GetProperty("promptVisible").GetBoolean());
        Assert.NotEqual(withPrompt.GetProperty("nativeRgbaSha256").GetString(), actualHash);
        Assert.Equal(664, withPrompt.GetProperty("backgroundOnlyDifferentPixels").GetInt32());
    }

    [Fact]
    public void SeparatePromptKeepsItsSourceTablePaletteAndUnmodifiedUpload()
    {
        var catalog = GbcThps2HighColorCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        var expected = golden.RootElement.GetProperty("prompt");
        var prompt = catalog.Prompt;
        Assert.Equal(9, prompt.SpriteCount);
        Assert.Equal(8, prompt.SpriteWidth);
        Assert.Equal(16, prompt.SpriteHeight);
        Assert.Equal(0x90, prompt.BaseOamY);
        Assert.Equal(0x34, prompt.BaseOamX);
        Assert.Equal(18, prompt.PaletteIndex);
        Assert.Equal(expected.GetProperty("palettePointerOffset").GetInt32(), prompt.PalettePointerOffset);
        AssertRegion(expected.GetProperty("table"), prompt.ObjectTable, catalog.ReadPromptObjectTable());
        AssertRegion(expected.GetProperty("palette"), prompt.Palette, catalog.ReadPromptPalette());
        var transfer = golden.RootElement.GetProperty("uploads").EnumerateArray()
            .Single(item => item.GetProperty("index").GetInt32() == 45);
        AssertTransfer(transfer, prompt.Transfer, catalog.ReadPromptTransferSource());
        Assert.DoesNotContain(catalog.Transfers, item => item.Index == 45);
        Assert.Contains("sourceMetadataOnly", prompt.Status, StringComparison.Ordinal);
        Assert.Equal(0, prompt.Transfer.ReferencedTileCount);
    }

    [Fact]
    public void UnverifiedInputsAndUnknownTransferSelectorsAreRejected()
    {
        Assert.False(GbcThps2HighColorCatalog.IsSupported([]));
        Assert.Throws<InvalidDataException>(() => GbcThps2HighColorCatalog.Load([], TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcThps2HighColorCatalog.Load(new byte[2097152], TestContext.Current.CancellationToken));
        var rom = LoadRom();
        var catalog = GbcThps2HighColorCatalog.Load(rom, TestContext.Current.CancellationToken);
        Assert.True(GbcThps2HighColorCatalog.IsSupported(rom));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadTransferSource(45));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadTransferSource(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadTransferSource(93));
        rom[0x6434F] ^= 1;
        Assert.False(GbcThps2HighColorCatalog.IsSupported(rom));
        Assert.Throws<InvalidDataException>(() => GbcThps2HighColorCatalog.Load(rom, TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() =>
            GbcThps2HighColorCatalog.Load(rom, new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderBackground(new CancellationToken(true)));
    }

    [Fact]
    public void CallerMutationsCannotChangeSourceMetadataOrTitlePixels()
    {
        var rom = LoadRom();
        var catalog = GbcThps2HighColorCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var before = GbcRasterOracle.Image(catalog.RenderBackground(TestContext.Current.CancellationToken));
        var originalHash = Hash(Pixels(before));
        Array.Fill(rom, (byte)0);
        byte[][] sources =
        [
            catalog.ReadTileIndices(), catalog.ReadAttributes(), catalog.ReadRowOffsets(),
            catalog.ReadPaletteStream(), catalog.ReadTransferSource(90), catalog.ReadPromptObjectTable(),
            catalog.ReadPromptPalette(), catalog.ReadPromptTransferSource()
        ];
        foreach (var source in sources)
        {
            Array.Fill(source, (byte)0);
        }

        using var after = GbcRasterOracle.Image(catalog.RenderBackground(TestContext.Current.CancellationToken));
        Assert.Equal(originalHash, Hash(Pixels(after)));
        Assert.Equal(catalog.TileMapSource.Sha256, Hash(catalog.ReadTileIndices()));
        Assert.Equal(catalog.PaletteStreamSource.Sha256, Hash(catalog.ReadPaletteStream()));
    }

    private static void AssertRegion(JsonElement expected, GbcThps2HighColorCatalog.SourceRegion actual, byte[] source)
    {
        Assert.Equal(expected.GetProperty("offset").GetInt32(), actual.RomOffset);
        Assert.Equal(expected.GetProperty("bytes").GetInt32(), actual.Bytes);
        Assert.Equal(expected.GetProperty("sha256").GetString(), actual.Sha256);
        Assert.Equal(actual.Bytes, source.Length);
        Assert.Equal(actual.Sha256, Hash(source));
    }

    private static void AssertTransfer(JsonElement expected, GbcThps2HighColorCatalog.Transfer actual, byte[] source)
    {
        Assert.Equal(expected.GetProperty("descriptorOffset").GetInt32(), actual.DescriptorOffset);
        Assert.Equal(expected.GetProperty("descriptorHex").GetString(), actual.DescriptorHex);
        Assert.Equal(expected.GetProperty("bank").GetInt32(), actual.Bank);
        Assert.Equal(expected.GetProperty("address").GetInt32(), actual.Address);
        Assert.Equal(expected.GetProperty("sourceOffset").GetInt32(), actual.RomOffset);
        Assert.Equal(expected.GetProperty("bytes").GetInt32(), actual.Bytes);
        Assert.Equal(expected.GetProperty("vramBank").GetInt32(), actual.VramBank);
        Assert.Equal(expected.GetProperty("vramAddress").GetInt32(), actual.VramAddress);
        Assert.Equal(expected.GetProperty("sha256").GetString(), actual.Sha256);
        Assert.Equal(actual.Bytes, source.Length);
        Assert.Equal(actual.Sha256, Hash(source));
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
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir, "GbcThps2HighColor.json")));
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