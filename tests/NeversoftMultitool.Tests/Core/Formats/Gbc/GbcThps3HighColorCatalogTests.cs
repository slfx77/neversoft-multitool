using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3HighColorCatalogTests(TestPaths paths)
{
    [Fact]
    public void AllFifteenStreamsAndPaletteSchedulesMatchIndependentNativeProvenCensus()
    {
        var rom = LoadRom();
        var catalog = GbcThps3HighColorCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        Assert.Equal(3, catalog.Pictures.Count);
        foreach (var picture in catalog.Pictures)
        {
            var expected = golden.RootElement.GetProperty("bitmaps")[picture.Index];
            Assert.Equal(expected.GetProperty("descriptorOffset").GetInt32(), picture.DescriptorOffset);
            Assert.Equal(expected.GetProperty("descriptorHex").GetString(), picture.DescriptorHex);
            Assert.Equal(Convert.FromHexString(picture.DescriptorHex), catalog.ReadDescriptor(picture.Index));
            Assert.Equal(expected.GetProperty("consumedPaletteChunks").GetInt32(), picture.ConsumedPaletteChunks);
            Assert.Equal(5, picture.Streams.Count);
            for (var slot = 0; slot < 5; slot++)
            {
                AssertResource(expected.GetProperty("streams")[slot], picture.Streams[slot], rom,
                    catalog.ReadStoredStream(picture.Index, slot), catalog.ReadDecodedStream(picture.Index, slot));
            }

            Assert.Equal(144, picture.Scanlines.Count);
            foreach (var line in picture.Scanlines)
            {
                var source = expected.GetProperty("scanlines")[line.Y];
                Assert.Equal(source.GetProperty("firstHalfChunk").GetInt32(), line.FirstHalfChunk);
                Assert.Equal(source.GetProperty("secondHalfChunk").GetInt32(), line.SecondHalfChunk);
                Assert.Equal(source.GetProperty("palette0White").GetBoolean(), line.Palette0White);
            }
        }

        Assert.Contains("not yet located", catalog.Pictures[2].SelectorEvidence);
        foreach (var source in catalog.Evidence)
        {
            Assert.Equal(source.Hex, Convert.ToHexStringLower(rom.AsSpan(source.RomOffset, source.Hex.Length / 2)));
        }

        var prompt = golden.RootElement.GetProperty("prompt");
        AssertResource(prompt, catalog.Prompt.Tiles, rom, catalog.ReadPromptStored(), catalog.ReadPromptTiles());
        Assert.Equal(prompt.GetProperty("paletteSha256").GetString(), Hash(catalog.ReadPromptPalettes()));
        Assert.Equal(rom.AsSpan(0x2100, 16).ToArray(), catalog.ReadPromptPalettes());
    }

    [Fact]
    public void AllAuthoredPixelsMatchIndependentRenderingAndNativeBackgroundFrames()
    {
        var catalog = GbcBitmapCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        Assert.Equal(12, catalog.Entries.Count);
        Assert.NotNull(catalog.Thps3HighColor);
        for (var index = 0; index < 3; index++)
        {
            var entry = catalog.Entries[index + 9];
            Assert.Equal(index, entry.SourceIndex);
            Assert.Equal("high-color", entry.SourceKind);
            using var image = GbcRasterOracle.Image(catalog.Render(index + 9, TestContext.Current.CancellationToken));
            Assert.Equal(160, image.Width);
            Assert.Equal(144, image.Height);
            var pixels = new byte[160 * 144 * 4];
            image.CopyPixelDataTo(pixels);
            var expectedHash = golden.RootElement.GetProperty("bitmaps")[index].GetProperty("rgbaSha256").GetString();
            Assert.Equal(expectedHash, Hash(pixels));
            foreach (var frame in golden.RootElement.GetProperty("native")[index].GetProperty("frames")
                         .EnumerateArray())
            {
                if (!frame.GetProperty("promptVisible").GetBoolean())
                {
                    Assert.Equal(frame.GetProperty("nativeRgbaSha256").GetString(), Hash(pixels));
                }
            }

            Assert.Equal(3, golden.RootElement.GetProperty("native")[index].GetProperty("frames").GetArrayLength());
        }
    }

    [Fact]
    public void IdentityIndicesCancellationAndMutableCallerBuffersCannotChangeAssets()
    {
        var rom = LoadRom();
        var catalog = GbcThps3HighColorCatalog.Load(rom, TestContext.Current.CancellationToken);
        Assert.False(GbcThps3HighColorCatalog.IsSupported([]));
        Assert.Throws<InvalidDataException>(() => GbcThps3HighColorCatalog.Load([], TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcThps3HighColorCatalog.Load(new byte[1048576], TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderBackground(3, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadStoredStream(0, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadDecodedStream(-1, 0));
        Assert.Throws<OperationCanceledException>(() =>
            GbcThps3HighColorCatalog.Load(rom, new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderBackground(0, new CancellationToken(true)));
        Array.Fill(rom, (byte)0);
        Assert.False(GbcThps3HighColorCatalog.IsSupported(rom));
        foreach (var picture in catalog.Pictures)
        {
            Array.Fill(catalog.ReadDescriptor(picture.Index), (byte)0);
            for (var slot = 0; slot < 5; slot++)
            {
                Array.Fill(catalog.ReadStoredStream(picture.Index, slot), (byte)0);
                Array.Fill(catalog.ReadDecodedStream(picture.Index, slot), (byte)0);
                Assert.Equal(picture.Streams[slot].StoredSha256, Hash(catalog.ReadStoredStream(picture.Index, slot)));
                Assert.Equal(picture.Streams[slot].DecodedSha256, Hash(catalog.ReadDecodedStream(picture.Index, slot)));
            }
        }

        Array.Fill(catalog.ReadPromptStored(), (byte)0);
        Array.Fill(catalog.ReadPromptTiles(), (byte)0);
        Array.Fill(catalog.ReadPromptPalettes(), (byte)0);
        Assert.Equal(catalog.Prompt.Tiles.DecodedSha256, Hash(catalog.ReadPromptTiles()));
        Assert.Equal(catalog.Prompt.Tiles.StoredSha256, Hash(catalog.ReadPromptStored()));
        Assert.Equal(catalog.Prompt.PaletteSha256, Hash(catalog.ReadPromptPalettes()));
    }

    private static void AssertResource(JsonElement expected, GbcThps3HighColorCatalog.CompressedResource actual,
        byte[] rom, byte[] stored, byte[] decoded)
    {
        Assert.Equal(expected.GetProperty("bank").GetInt32(), actual.Bank);
        Assert.Equal(expected.GetProperty("address").GetInt32(), actual.Address);
        Assert.Equal(expected.GetProperty("romOffset").GetInt32(), actual.RomOffset);
        Assert.Equal(expected.GetProperty("storedBytes").GetInt32(), actual.StoredBytes);
        Assert.Equal(expected.GetProperty("decodedBytes").GetInt32(), actual.DecodedBytes);
        Assert.Equal(expected.GetProperty("storedSha256").GetString(), actual.StoredSha256);
        Assert.Equal(expected.GetProperty("decodedSha256").GetString(), actual.DecodedSha256);
        Assert.Equal(actual.StoredSha256, Hash(stored));
        Assert.Equal(actual.DecodedSha256, Hash(decoded));
        Assert.Equal(rom.AsSpan(actual.RomOffset, actual.StoredBytes).ToArray(), stored);
    }

    private byte[] LoadRom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)");
        Assert.SkipWhen(path == null, "THPS3 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private JsonDocument LoadGolden()
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3HighColor.json")));
    }

    private static string Hash(byte[] data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }
}