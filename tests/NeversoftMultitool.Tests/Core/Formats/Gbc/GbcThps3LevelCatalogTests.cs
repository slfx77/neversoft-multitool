using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed partial class GbcThps3LevelCatalogTests(TestPaths paths)
{
    [Fact]
    public void AllNineBackgroundsAndNativeCollisionDiagnosticRastersMatchIndependentGolden()
    {
        var catalog = GbcThps3LevelCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        Assert.Equal(9, catalog.Levels.Count);
        foreach (var level in catalog.Levels)
        {
            var expected = golden.RootElement.GetProperty("levels")[level.Index];
            Assert.Equal(expected.GetProperty("name").GetString(), level.Name);
            Assert.Equal(expected.GetProperty("menuIndex").GetInt32(), level.MenuIndex);
            Assert.Equal(expected.GetProperty("pixelWidth").GetInt32(), level.PixelWidth);
            Assert.Equal(expected.GetProperty("pixelHeight").GetInt32(), level.PixelHeight);
            Assert.Equal(expected.GetProperty("tileCount").GetInt32(), level.TileCount);
            using var background = GbcRasterOracle.Image(catalog.RenderBackground(level.Index, TestContext.Current.CancellationToken));
            Assert.Equal(level.PixelWidth, background.Width);
            Assert.Equal(level.PixelHeight, background.Height);
            Assert.Equal(expected.GetProperty("backgroundRgbaSha256").GetString(), Hash(Pixels(background)));
            using var collision = GbcRasterOracle.Image(catalog.RenderCollisionDiagnostic(level.Index, TestContext.Current.CancellationToken));
            Assert.Equal(expected.GetProperty("diagnosticRgbaSha256").GetString(), Hash(Pixels(collision)));
        }
    }

    [Fact]
    public void AllStreamsAndDictionaryPrefixesMatchIndependentlyDecodedSourceBounds()
    {
        var catalog = GbcThps3LevelCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        var streamCount = 0;
        foreach (var level in catalog.Levels)
        {
            var expected = golden.RootElement.GetProperty("levels")[level.Index];
            Assert.Equal(expected.GetProperty("descriptorOffset").GetInt32(), level.DescriptorOffset);
            Assert.Equal(expected.GetProperty("descriptorHex").GetString(), level.DescriptorHex);
            Assert.Equal(level.DescriptorHex, Convert.ToHexStringLower(catalog.ReadDescriptor(level.Index)));
            foreach (var stream in level.Streams)
            {
                var source = expected.GetProperty("streams")[stream.Slot];
                Assert.Equal(source.GetProperty("role").GetString(), stream.Role);
                Assert.Equal(source.GetProperty("descriptorOffset").GetInt32(), stream.DescriptorOffset);
                Assert.Equal(source.GetProperty("bank").GetInt32(), stream.Bank);
                Assert.Equal(source.GetProperty("cpuAddress").GetInt32(), stream.Address);
                Assert.Equal(source.GetProperty("romOffset").GetInt32(), stream.RomOffset);
                Assert.Equal(source.GetProperty("romEndExclusive").GetInt32(), stream.RomEndExclusive);
                Assert.Equal(source.GetProperty("bytes").GetInt32(), stream.StoredBytes);
                Assert.Equal(source.GetProperty("decodedBytes").GetInt32(), stream.DecodedBytes);
                Assert.Equal(source.GetProperty("sha256").GetString(), stream.StoredSha256);
                Assert.Equal(source.GetProperty("decodedSha256").GetString(), stream.DecodedSha256);
                Assert.Equal(stream.StoredSha256, Hash(catalog.ReadStoredStream(level.Index, stream.Slot)));
                Assert.Equal(stream.DecodedSha256, Hash(catalog.ReadDecodedStream(level.Index, stream.Slot)));
                var stats = source.GetProperty("tokenKinds");

                int Count(string name)
                {
                    return stats.TryGetProperty(name, out var value) ? value.GetInt32() : 0;
                }

                Assert.Equal(Count("literal"), stream.LiteralCount);
                Assert.Equal(Count("short"), stream.ShortCopyCount);
                Assert.Equal(Count("long") + Count("extended"), stream.LongCopyCount);
                Assert.Equal(Count("extended"), stream.ExtendedCopyCount);
                streamCount++;
            }

            CheckDictionary(expected.GetProperty("visualDictionary"), level.VisualDictionary,
                catalog.ReadVisualDictionary(level.Index));
            CheckDictionary(expected.GetProperty("collisionDictionary"), level.CollisionDictionary,
                catalog.ReadCollisionDictionary(level.Index));
            Assert.Equal(expected.GetProperty("palette").GetProperty("sha256").GetString(),
                Hash(catalog.ReadPalette(level.Index)));
            Assert.Equal(expected.GetProperty("visualMapSha256").GetString(),
                Hash(LittleEndian(catalog.ReadVisualMap(level.Index))));
            Assert.Equal(expected.GetProperty("collisionMapSha256").GetString(),
                Hash(catalog.ReadCollisionMap(level.Index)));
        }

        Assert.Equal(72, streamCount);
        Assert.Equal(992, catalog.ReadCollisionMasks().Length);
        Assert.Equal(64, catalog.ReadCollisionDiagnosticPalette().Length);
        Assert.Contains("not a collision simulation", GbcThps3LevelCatalog.CollisionPolicy);
        Assert.Contains("trailing", GbcThps3LevelCatalog.DictionaryExtentPolicy);
    }

    [Fact]
    public void ConditionalPlacementExtentsAndFieldsMatchNativeSetupRecords()
    {
        var catalog = GbcThps3LevelCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        var count = 0;
        foreach (var level in catalog.Levels)
        {
            var expected = golden.RootElement.GetProperty("levels")[level.Index].GetProperty("setup");
            var setup = level.Setup;
            Assert.Equal(expected.GetProperty("romOffset").GetInt32(), setup.RomOffset);
            Assert.Equal(expected.GetProperty("romEndExclusive").GetInt32(), setup.RomOffset + setup.Bytes);
            Assert.Equal(expected.GetProperty("rawHeader33Hex").GetString(), setup.Header33Hex);
            Assert.Equal(expected.GetProperty("spawnXStored").GetInt32(), setup.SpawnXStored);
            Assert.Equal(expected.GetProperty("spawnYStoredBeforeAdd13").GetInt32(), setup.SpawnYStoredBeforeAdd13);
            Assert.Equal(expected.GetProperty("terminatorOffset").GetInt32(), setup.TerminatorOffset);
            var raw = catalog.ReadSetup(level.Index);
            Assert.Equal(setup.Bytes, raw.Length);
            Assert.Equal(255, raw[^1]);
            Assert.Equal(expected.GetProperty("records").GetArrayLength(), setup.Placements.Count);
            for (var index = 0; index < setup.Placements.Count; index++)
            {
                var record = expected.GetProperty("records")[index];
                var placement = setup.Placements[index];
                Assert.Equal(record.GetProperty("rawHex").GetString(), placement.RawHex);
                Assert.Equal(record.GetProperty("selectorByte").GetInt32(), placement.SelectorByte);
                Assert.Equal(record.GetProperty("variantByte").GetInt32(), placement.VariantByte);
                Assert.Equal(record.GetProperty("xStored").GetInt32(), placement.XStored);
                Assert.Equal(record.GetProperty("yStored").GetInt32(), placement.YStored);
                count++;
            }

            Assert.Contains("D4B7", setup.Applicability);
        }

        Assert.Equal(36, count);
    }

    [Fact]
    public void SourceAndReturnedBufferMutationsCannotChangeLevelImagesOrRawMaps()
    {
        var rom = LoadRom();
        var catalog = GbcThps3LevelCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var before = GbcRasterOracle.Image(catalog.RenderBackground(1, TestContext.Current.CancellationToken));
        var expected = Hash(Pixels(before));
        var mapHash = Hash(LittleEndian(catalog.ReadVisualMap(1)));
        Array.Fill(rom, (byte)0);
        Array.Fill(catalog.ReadVisualMap(1), (ushort)0);
        foreach (var bytes in new[]
                 {
                     catalog.ReadVisualDictionary(1), catalog.ReadCollisionDictionary(1),
                     catalog.ReadCollisionMap(1), catalog.ReadDescriptor(1), catalog.ReadSetup(1),
                     catalog.ReadPalette(1), catalog.ReadCollisionMasks(), catalog.ReadCollisionDiagnosticPalette()
                 })
        {
            Array.Fill(bytes, (byte)0);
        }

        for (var slot = 0; slot < 8; slot++)
        {
            Array.Fill(catalog.ReadStoredStream(1, slot), (byte)0);
            Array.Fill(catalog.ReadDecodedStream(1, slot), (byte)0);
        }

        using var after = GbcRasterOracle.Image(catalog.RenderBackground(1, TestContext.Current.CancellationToken));
        Assert.Equal(expected, Hash(Pixels(after)));
        Assert.Equal(mapHash, Hash(LittleEndian(catalog.ReadVisualMap(1))));
    }

    [Fact]
    public void CartridgeIdentityIndicesAndCancellationAreBounded()
    {
        Assert.False(GbcThps3LevelCatalog.IsSupported([]));
        Assert.Throws<InvalidDataException>(() => GbcThps3LevelCatalog.Load(new byte[100], TestContext.Current.CancellationToken));
        var rom = LoadRom();
        var catalog = GbcThps3LevelCatalog.Load(rom, TestContext.Current.CancellationToken);
        rom[^1] ^= 1;
        Assert.False(GbcThps3LevelCatalog.IsSupported(rom));
        Assert.Throws<InvalidDataException>(() => GbcThps3LevelCatalog.Load(rom, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderBackground(9, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderCollisionDiagnostic(-1, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadDecodedStream(0, 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadVisualMap(9));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadCollisionDictionary(-1));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => GbcThps3LevelCatalog.Load(rom, cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderBackground(0, cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderCollisionDiagnostic(0, cancellation.Token));
    }

    private static void CheckDictionary(JsonElement expected, GbcThps3LevelCatalog.DictionarySource dictionary,
        byte[] data)
    {
        Assert.Equal(expected.GetProperty("romOffset").GetInt32(), dictionary.Source.RomOffset);
        Assert.Equal(expected.GetProperty("romEndExclusive").GetInt32(), dictionary.Source.RomEndExclusive);
        Assert.Equal(expected.GetProperty("bytes").GetInt32(), dictionary.Source.Bytes);
        Assert.Equal(expected.GetProperty("sha256").GetString(), Hash(data));
        Assert.Equal(expected.GetProperty("referencedPrefixRecords").GetInt32(), dictionary.ReferencedPrefixRecords);
        Assert.Equal(expected.GetProperty("referencedDistinctRecords").GetInt32(),
            dictionary.ReferencedDistinctRecords);
        Assert.Equal(
            expected.GetProperty("unreferencedIndicesWithinPrefix").EnumerateArray().Select(value => value.GetInt32()),
            dictionary.UnreferencedIndicesWithinPrefix);
    }

    private JsonDocument LoadGolden()
    {
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "GbcThps3Levels.json")));
    }

    private byte[] LoadRom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)");
        Assert.SkipWhen(path == null, "THPS3 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private static byte[] LittleEndian(ushort[] values)
    {
        var bytes = new byte[values.Length * 2];
        for (var index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(index * 2, 2), values[index]);
        }

        return bytes;
    }

    private static byte[] Pixels(Image<Rgba32> image)
    {
        var pixels = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(pixels);
        return pixels;
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }
}
