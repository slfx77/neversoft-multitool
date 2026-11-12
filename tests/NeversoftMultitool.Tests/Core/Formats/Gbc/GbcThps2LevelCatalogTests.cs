using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps2LevelCatalogTests(TestPaths paths)
{
    [Fact]
    public void SevenAuthoredRastersMatchIndependentSourceGolden()
    {
        var catalog = GbcThps2LevelCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        Assert.Equal(7, catalog.Levels.Count);
        foreach (var level in catalog.Levels)
        {
            var expected = golden.RootElement.GetProperty("stages")[level.Index];
            Assert.Equal(expected.GetProperty("group").GetInt32(), level.Group);
            Assert.Equal(expected.GetProperty("selector").GetInt32(), level.StageSelector);
            Assert.Equal(expected.GetProperty("mapIndex").GetInt32(), level.MapIndex);
            Assert.Equal(expected.GetProperty("width").GetInt32(), level.PixelWidth);
            Assert.Equal(expected.GetProperty("height").GetInt32(), level.PixelHeight);
            Assert.Equal(512, level.PixelHeight);
            using var image = GbcRasterOracle.Image(catalog.RenderBackground(level.Index, TestContext.Current.CancellationToken));
            Assert.Equal(level.PixelWidth, image.Width);
            Assert.Equal(level.PixelHeight, image.Height);
            Assert.Equal(expected.GetProperty("rgbaSha256").GetString(), Hash(Pixels(image)));
        }
    }

    [Fact]
    public void AllChunkGraphicsAndPaletteSourcesRetainExactIndependentExtents()
    {
        var catalog = GbcThps2LevelCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        var chunks = 0;
        foreach (var level in catalog.Levels)
        {
            var expected = golden.RootElement.GetProperty("stages")[level.Index];
            Assert.Equal(expected.GetProperty("descriptorOffset").GetInt32(), level.DescriptorOffset);
            Assert.Equal(expected.GetProperty("descriptorHex").GetString(), level.DescriptorHex);
            Assert.Equal(level.DescriptorHex, Convert.ToHexStringLower(catalog.ReadDescriptor(level.Index)));
            Assert.Equal(expected.GetProperty("gridOffset").GetInt32(), level.Grid.RomOffset);
            Assert.Equal(expected.GetProperty("gridBytes").GetInt32(), level.Grid.Bytes);
            Assert.Equal(expected.GetProperty("gridHex").GetString(),
                Convert.ToHexStringLower(catalog.ReadChunkGrid(level.Index)));
            Assert.Equal(expected.GetProperty("gridSha256").GetString(), level.Grid.Sha256);
            Assert.Equal(expected.GetProperty("chunkPointerOffset").GetInt32(), level.ChunkPointerOffset);
            Assert.Equal(expected.GetProperty("chunkFarTableOffset").GetInt32(), level.ChunkFarPointers.RomOffset);
            Assert.Equal(expected.GetProperty("chunkFarTableBytes").GetInt32(), level.ChunkFarPointers.Bytes);
            var pointers = catalog.ReadChunkFarPointers(level.Index);
            Assert.Equal(level.ChunkFarPointers.Sha256, Hash(pointers));
            foreach (var chunk in level.Chunks)
            {
                var source = expected.GetProperty("chunks")[chunk.Index];
                Assert.Equal(source.GetProperty("pointerOffset").GetInt32(), chunk.PointerOffset);
                Assert.Equal(source.GetProperty("pointerHex").GetString(), chunk.PointerHex);
                Assert.Equal(chunk.PointerHex, Convert.ToHexStringLower(pointers.AsSpan(chunk.Index * 3, 3)));
                AssertSource(source, chunk.Source, catalog.ReadChunk(level.Index, chunk.Index));
                Assert.Equal(512, chunk.Source.Bytes);
                Assert.Equal(256, chunk.MetatileIndices.Count);
                chunks++;
            }

            Assert.Equal(expected.GetProperty("metatilePrefixOffset").GetInt32(),
                level.MetatileDictionary.Source.RomOffset);
            Assert.Equal(expected.GetProperty("metatilePrefixBytes").GetInt32(), level.MetatileDictionary.Source.Bytes);
            Assert.Equal(expected.GetProperty("metatilePrefixSha256").GetString(),
                Hash(catalog.ReadMetatilePrefix(level.Index)));
            Assert.Equal(expected.GetProperty("tilesSha256").GetString(), Hash(catalog.ReadTileIndices(level.Index)));
            Assert.Equal(expected.GetProperty("attributesSha256").GetString(),
                Hash(catalog.ReadAttributes(level.Index)));
            Assert.Equal(expected.GetProperty("paletteIndex").GetInt32(), level.Palette.Index);
            Assert.Equal(expected.GetProperty("palettePointerOffset").GetInt32(), level.Palette.PointerOffset);
            Assert.Equal(expected.GetProperty("paletteSourceOffset").GetInt32(), level.Palette.Source.RomOffset);
            Assert.Equal(expected.GetProperty("paletteSha256").GetString(), Hash(catalog.ReadPalette(level.Index)));
            Assert.Equal(2, level.Palette.ObjectPaletteIndex);
            Assert.Equal(
                expected.GetProperty("referencedTransferIndices").EnumerateArray().Select(value => value.GetInt32()),
                level.ReferencedTransferIndices);
            Assert.Equal(5, level.Uploads.Count);
            Assert.Equal(9, level.Uploads[^1].TransferIndex);
            foreach (var upload in level.Uploads)
            {
                var source = expected.GetProperty("uploads")[upload.Order];
                Assert.Equal(source.GetProperty("index").GetInt32(), upload.TransferIndex);
                Assert.Equal(source.GetProperty("descriptorOffset").GetInt32(), upload.DescriptorOffset);
                Assert.Equal(source.GetProperty("descriptorHex").GetString(), upload.DescriptorHex);
                Assert.Equal(source.GetProperty("vramBank").GetInt32(), upload.VramBank);
                Assert.Equal(source.GetProperty("vramAddress").GetInt32(), upload.VramAddress);
                AssertSource(source, upload.Source, catalog.ReadTransferSource(level.Index, upload.Order));
            }
        }

        Assert.Equal(204, chunks);
    }

    [Fact]
    public void SourceSelectorsRetainExactTableBoundsAndNullDescriptors()
    {
        var rom = LoadRom();
        var catalog = GbcThps2LevelCatalog.Load(rom, TestContext.Current.CancellationToken);
        Assert.Equal(10, catalog.SelectorTables.Count);
        Assert.Equal(2, catalog.NullDescriptors.Count);
        var descriptors = catalog.SelectorTables
            .Where(table => table.Role.EndsWith("ScrollingDescriptors", StringComparison.Ordinal)).ToArray();
        Assert.Equal([4, 5], descriptors.Select(table => table.RecordCount));
        Assert.Equal((0x22a3d, 0x22a5d), (descriptors[0].Source.RomOffset, descriptors[0].Source.RomEndExclusive));
        Assert.Equal((0x22a5d, 0x22a85), (descriptors[1].Source.RomOffset, descriptors[1].Source.RomEndExclusive));
        foreach (var table in catalog.SelectorTables)
        {
            Assert.Equal(table.RecordBytes * table.RecordCount, table.Source.Bytes);
            Assert.Equal(table.Source.Sha256, Hash(catalog.ReadSource(table.Source)));
        }

        foreach (var descriptor in catalog.NullDescriptors)
        {
            Assert.Equal(0, descriptor.MapIndex);
            Assert.Equal("0101000001000001", descriptor.Hex);
            Assert.Equal(descriptor.Hex, Convert.ToHexStringLower(catalog.ReadSource(descriptor.Source)));
            Assert.DoesNotContain(catalog.Levels, level => level.DescriptorOffset == descriptor.Source.RomOffset);
        }

        using var golden = LoadGolden();
        foreach (var level in catalog.Levels)
        {
            foreach (var excerpt in level.Evidence)
            {
                var bytes = rom.AsSpan(excerpt.RomOffset, excerpt.Hex.Length / 2).ToArray();
                Assert.Equal(excerpt.Hex, Convert.ToHexStringLower(bytes));
                Assert.Equal(excerpt.Sha256, Hash(bytes));
            }

            foreach (var source in golden.RootElement.GetProperty("stages")[level.Index].GetProperty("evidence")
                         .EnumerateArray())
            {
                var excerpt =
                    Assert.Single(level.Evidence, value => value.Role == source.GetProperty("role").GetString());
                Assert.Equal(source.GetProperty("offset").GetInt32(), excerpt.RomOffset);
                Assert.Equal(source.GetProperty("sha256").GetString(), excerpt.Sha256);
            }
        }
    }

    [Fact]
    public void EightNativeLoaderRingsAndSevenNativePalettesMatchSourceCatalog()
    {
        var catalog = GbcThps2LevelCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        var count = 0;
        foreach (var capture in golden.RootElement.GetProperty("nativeComparison").GetProperty("loaderCaptures")
                     .EnumerateArray())
        {
            var index = capture.GetProperty("globalIndex").GetInt32();
            var level = catalog.Levels[index];
            var tiles = catalog.ReadTileIndices(index);
            var attributes = catalog.ReadAttributes(index);
            var nativeTiles = Convert.FromHexString(capture.GetProperty("nativeTileRingHex").GetString()!);
            var nativeAttributes = Convert.FromHexString(capture.GetProperty("nativeAttributeRingHex").GetString()!);
            var originY = capture.GetProperty("originY").GetInt32() / 8;
            var originX = capture.GetProperty("originX").GetInt32() / 8;
            for (var y = 0; y < 32; y++)
            {
                for (var x = 0; x < 32; x++)
                {
                    var ty = originY + y;
                    var tx = originX + x;
                    if (ty < 0 || tx < 0 || ty >= level.HeightTiles || tx >= level.WidthTiles)
                    {
                        continue;
                    }

                    var ring = ty % 32 * 32 + tx % 32;
                    Assert.Equal(nativeTiles[ring], tiles[ty * level.WidthTiles + tx]);
                    Assert.Equal(nativeAttributes[ring], attributes[ty * level.WidthTiles + tx]);
                    count++;
                }
            }

            foreach (var upload in level.Uploads)
            {
                Assert.Equal(capture.GetProperty("uploads")[upload.Order].GetProperty("nativeSha256").GetString(),
                    Hash(catalog.ReadTransferSource(index, upload.Order)));
            }

            if (capture.TryGetProperty("laterPaletteVerification", out var palette))
            {
                Assert.Equal(palette.GetProperty("nativePaletteSha256").GetString(), Hash(catalog.ReadPalette(index)));
                Assert.True(palette.GetProperty("matchesRawSource").GetBoolean());
                Assert.False(palette.GetProperty("matchesFadeRepack").GetBoolean());
            }
        }

        Assert.Equal(8192, count);
    }

    [Fact]
    public void NaturalGameplayPixelsMatchRetainedNativeFramebuffersOutsideObjectsAndHud()
    {
        var catalog = GbcThps2LevelCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        var total = 0;
        foreach (var frame in golden.RootElement.GetProperty("nativeComparison").GetProperty("naturalFrames")
                     .EnumerateArray())
        {
            using var image = GbcRasterOracle.Image(catalog.RenderBackground(frame.GetProperty("globalIndex").GetInt32(), TestContext.Current.CancellationToken));
            var oam = Convert.FromHexString(frame.GetProperty("nativeOamHex").GetString()!);
            var mask = new bool[160 * 128];
            for (var i = 0; i < 160; i += 4)
            {
                var top = oam[i] - 16;
                var left = oam[i + 1] - 8;
                for (var y = Math.Max(0, top); y < Math.Min(128, top + 16); y++)
                {
                    for (var x = Math.Max(0, left); x < Math.Min(160, left + 8); x++)
                    {
                        mask[y * 160 + x] = true;
                    }
                }
            }

            Assert.Equal(frame.GetProperty("conservativeOamMaskedPixels").GetInt32(), mask.Count(value => value));
            var cameraX = frame.GetProperty("previousCameraX").GetInt32();
            var cameraY = frame.GetProperty("previousCameraY").GetInt32();
            using var bytes = new MemoryStream();
            for (var y = 0; y < 128; y++)
            {
                for (var x = 0; x < 160; x++)
                {
                    if (mask[y * 160 + x])
                    {
                        continue;
                    }

                    var color = image[cameraX + x, cameraY + y];
                    bytes.WriteByte(color.R);
                    bytes.WriteByte(color.G);
                    bytes.WriteByte(color.B);
                    bytes.WriteByte(color.A);
                    total++;
                }
            }

            Assert.Equal(frame.GetProperty("nativeUnmaskedRgbaSha256").GetString(), Hash(bytes.ToArray()));
        }

        Assert.Equal(77312, total);
    }

    [Fact]
    public void IdentityBoundsCancellationAndSnapshotOwnershipAreEnforced()
    {
        Assert.False(GbcThps2LevelCatalog.IsSupported([]));
        Assert.Throws<InvalidDataException>(() => GbcThps2LevelCatalog.Load([], TestContext.Current.CancellationToken));
        var rom = LoadRom();
        var catalog = GbcThps2LevelCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var before = GbcRasterOracle.Image(catalog.RenderBackground(0, TestContext.Current.CancellationToken));
        var hash = Hash(Pixels(before));
        Array.Fill(rom, (byte)0);
        Assert.False(GbcThps2LevelCatalog.IsSupported(rom));
        Assert.Throws<InvalidDataException>(() => GbcThps2LevelCatalog.Load(rom, TestContext.Current.CancellationToken));
        byte[][] copies =
        [
            catalog.ReadDescriptor(0), catalog.ReadTileIndices(0), catalog.ReadAttributes(0),
            catalog.ReadChunkGrid(0), catalog.ReadChunkFarPointers(0), catalog.ReadChunk(0, 0),
            catalog.ReadMetatilePrefix(0), catalog.ReadTransferSource(0, 0), catalog.ReadPalette(0)
        ];
        foreach (var copy in copies)
        {
            Array.Fill(copy, (byte)0);
        }

        using var after = GbcRasterOracle.Image(catalog.RenderBackground(0, TestContext.Current.CancellationToken));
        Assert.Equal(hash, Hash(Pixels(after)));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderBackground(-1, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadDescriptor(7));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadChunk(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadChunk(0, catalog.Levels[0].Chunks.Count));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadTransferSource(0, 5));
        Assert.Throws<ArgumentException>(() =>
            catalog.ReadSource(catalog.Levels[0].Grid with { Sha256 = "incorrect" }));
        Assert.Throws<OperationCanceledException>(() => GbcThps2LevelCatalog.Load(rom, new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderBackground(0, new CancellationToken(true)));
    }

    private static void AssertSource(JsonElement expected, GbcThps2LevelCatalog.Source actual, byte[] bytes)
    {
        Assert.Equal(expected.GetProperty("sourceOffset").GetInt32(), actual.RomOffset);
        Assert.Equal(expected.GetProperty("bytes").GetInt32(), actual.Bytes);
        Assert.Equal(expected.GetProperty("sha256").GetString(), actual.Sha256);
        Assert.Equal(actual.Bytes, bytes.Length);
        Assert.Equal(actual.Sha256, Hash(bytes));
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
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir, "GbcThps2Levels.json")));
    }

    private static byte[] Pixels(Image<Rgba32> image)
    {
        var bytes = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(bytes);
        return bytes;
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}