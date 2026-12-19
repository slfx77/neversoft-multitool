using NeversoftMultitool.Tests.Helpers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcTextureCatalogTests(TestPaths paths)
{
    [Theory]
    [InlineData(1, 55, 391, 2352256)]
    [InlineData(2, 37, 5362, 6269837)]
    [InlineData(3, 12, 3392, 2919856)]
    public void CombinedEntriesKeepEveryBitmapAndDefaultSpritePixelWithExactMetadata(int title, int bitmapCount,
        int spriteCount, long pixelCount)
    {
        var rom = Rom(title);
        var catalog = GbcTextureCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = Golden(title);
        Assert.Equal(bitmapCount, catalog.BitmapCount);
        Assert.Equal(spriteCount, catalog.SpriteFrameCount);
        Assert.Equal(title == 3 ? 8 : 0, catalog.FontAtlasCount);
        Assert.Equal(bitmapCount + spriteCount + catalog.FontAtlasCount, catalog.Entries.Count);
        Assert.Equal(S(golden.RootElement, "formatLabel"), catalog.FormatLabel);
        Assert.Equal(catalog.FormatLabel, GbcTextureCatalog.Describe(rom));
        Assert.Equal(catalog.Entries.Count, catalog.Entries.Select(entry => entry.RelativePngPath).Distinct().Count());
        long pixels = 0;
        foreach (var entry in catalog.Entries)
        {
            var expected = golden.RootElement.GetProperty("entries")[entry.Index];
            Assert.Equal(S(expected, "kind"), entry.Kind);
            Assert.Equal(S(expected, "name"), entry.Name);
            Assert.Equal(S(expected, "relativePngPath"), entry.RelativePngPath);
            Assert.Equal(S(expected, "sourceKind"), entry.SourceKind);
            Assert.Equal(I(expected, "width"), entry.Width);
            Assert.Equal(I(expected, "height"), entry.Height);
            Assert.Equal(N(expected, "bitmapIndex"), entry.BitmapIndex);
            Assert.Equal(N(expected, "sourceMapIndex"), entry.SourceMapIndex);
            Assert.Equal(N(expected, "contextIndex"), entry.ContextIndex);
            Assert.Equal(N(expected, "frameIndex"), entry.FrameIndex);
            Assert.Equal(N(expected, "sourceFrameIndex"), entry.SourceFrameIndex);
            Assert.Equal(N(expected, "clothingIndex"), entry.ClothingIndex);
            Assert.Equal(N(expected, "minimumOamOffsetX"), entry.MinimumOamOffsetX);
            Assert.Equal(N(expected, "minimumOamOffsetY"), entry.MinimumOamOffsetY);
            Assert.Equal(N(expected, "pixelOriginOffsetX"), entry.PixelOriginOffsetX);
            Assert.Equal(N(expected, "pixelOriginOffsetY"), entry.PixelOriginOffsetY);
            Assert.Equal(N(expected, "objectAnchorX"), entry.ObjectAnchorX);
            Assert.Equal(N(expected, "objectAnchorY"), entry.ObjectAnchorY);
            Assert.Equal(N(expected, "tilemapX"), entry.TilemapX);
            Assert.Equal(N(expected, "tilemapY"), entry.TilemapY);
            Assert.Equal(N(expected, "fontSheetIndex"), entry.FontSheetIndex);
            Assert.Equal(N(expected, "paletteStyleIndex"), entry.PaletteStyleIndex);
            if (entry.Kind == "font")
            {
                Assert.True(entry.Index >= bitmapCount + spriteCount);
                Assert.Null(entry.ContextIndex);
                Assert.Null(entry.FrameIndex);
                Assert.Null(entry.ObjectAnchorX);
                Assert.Null(entry.ObjectAnchorY);
                Assert.Null(entry.PixelOriginOffsetX);
                Assert.Contains("atlas grid", entry.CoordinatePolicy);
            }

            using var image = GbcRasterOracle.Image(catalog.Render(entry.Index, TestContext.Current.CancellationToken));
            var rgba = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(rgba);
            Assert.Equal(entry.Width, image.Width);
            Assert.Equal(entry.Height, image.Height);
            Assert.Equal(S(expected, "rgbaSha256"), Hash(rgba));
            pixels += (long)image.Width * image.Height;
            if (entry.BitmapIndex is { } bitmapIndex)
            {
                var bitmap = catalog.Bitmaps.Entries[bitmapIndex];
                Assert.Equal(bitmap.Index, entry.BitmapIndex);
                Assert.Equal("bitmaps/" + bitmap.Name, entry.Name);
                Assert.Null(entry.ContextIndex);
                Assert.Null(entry.ObjectAnchorX);
            }
        }

        Assert.Equal(pixelCount, pixels);
        Assert.Throws<NotSupportedException>(() => ((IList<GbcTextureCatalog.Entry>)catalog.Entries).Clear());
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.Render(-1, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.Render(catalog.Entries.Count, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void CacheReadsOneImmutableSnapshotPerSourceAndRetriesFailedConstruction()
    {
        var rom = Rom(1);
        var source = new CountingSource(rom);
        var results = new GbcTextureCatalog[8];
        Parallel.For(0, results.Length, index => results[index] = GbcTextureSourceCache.Get(source));
        Assert.Equal(1, source.Reads);
        Assert.All(results, result => Assert.Same(results[0], result));
        source.Bytes = new byte[1048576];
        Assert.Same(results[0], GbcTextureSourceCache.Get(source, token: TestContext.Current.CancellationToken));
        Assert.Equal(1, source.Reads);
        using (var image = GbcRasterOracle.Image(results[0].Render(52, TestContext.Current.CancellationToken)))
        {
            Assert.Equal(16, image.Height);
        }

        var rescanned = new CountingSource(rom);
        Assert.NotSame(results[0], GbcTextureSourceCache.Get(rescanned, token: TestContext.Current.CancellationToken));
        Assert.Equal(1, rescanned.Reads);
        var retry = new CountingSource(rom) { Failures = 1 };
        Assert.Throws<IOException>(() => GbcTextureSourceCache.Get(retry, TestContext.Current.CancellationToken));
        Assert.Equal(446, GbcTextureSourceCache.Get(retry, TestContext.Current.CancellationToken).Entries.Count);
        Assert.Equal(2, retry.Reads);
        var cancelledSource = new CountingSource(rom);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => GbcTextureSourceCache.Get(cancelledSource, cancelled.Token));
        Assert.Equal(0, cancelledSource.Reads);
        Assert.Equal(446, GbcTextureSourceCache.Get(cancelledSource, TestContext.Current.CancellationToken).Entries.Count);
        Assert.Equal(1, cancelledSource.Reads);
    }

    [Fact]
    public void UnknownIdentityAndCancellationCannotCreateCatalogOrImage()
    {
        Assert.False(GbcTextureCatalog.IsSupported([]));
        Assert.Throws<InvalidDataException>(() => GbcTextureCatalog.Load([], TestContext.Current.CancellationToken));
        var rom = Rom(1);
        var catalog = GbcTextureCatalog.Load(rom, TestContext.Current.CancellationToken);
        rom[^1] ^= 1;
        Assert.False(GbcTextureCatalog.IsSupported(rom));
        Assert.Throws<InvalidDataException>(() => GbcTextureCatalog.Load(rom, TestContext.Current.CancellationToken));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => GbcTextureCatalog.Load([], cancelled.Token));
        Assert.Throws<OperationCanceledException>(() => catalog.Render(52, cancelled.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImageCommandExportsOriginalCartridgeWithIndependentPixelsAndKeepsSourceUnchanged(bool archived)
    {
        WithOutput((root, input, rom) =>
        {
            var token = TestContext.Current.CancellationToken;
            var source = input;
            var exportRoot = Path.Combine(root, "export");
            var output = Path.Combine(exportRoot, "source.gbc-images", "thps-gbc");
            if (archived)
            {
                source = Path.Combine(root, "retail.zip");
                using var zip = ZipFile.Open(source, ZipArchiveMode.Create);
                zip.CreateEntryFromFile(input, "rom/source.gbc", CompressionLevel.Fastest);
                output = Path.Combine(exportRoot, "retail.zip", "rom", "source.gbc-images", "thps-gbc");
            }

            var originalSource = archived ? File.ReadAllBytes(source) : rom;
            Assert.Equal(0, ImageCommand.Execute(source, exportRoot, verbose: false, token));
            using var golden = Golden(1);
            foreach (var expected in golden.RootElement.GetProperty("entries").EnumerateArray())
            {
                using var image = Image.Load<Rgba32>(Path.Combine(output, S(expected, "relativePngPath")));
                var rgba = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(rgba);
                Assert.Equal(S(expected, "rgbaSha256"), Hash(rgba));
            }

            Assert.Equal(446, Directory.GetFiles(output, "*.png", SearchOption.AllDirectories).Length);
            Assert.Equal(originalSource, File.ReadAllBytes(source));
        });
    }

    [Fact]
    public void FinalConflictAliasAndCancellationPublishNoEarlierPngs()
    {
        WithOutput((root, input, rom) =>
        {
            var catalog = GbcTextureCatalog.Load(rom);
            var output = Path.Combine(root, "conflict");
            Directory.CreateDirectory(Path.Combine(output, catalog.Entries[^1].RelativePngPath));
            Assert.Throws<InvalidDataException>(() => GbcTextureOutput.WritePngs(catalog, output, [input], TestContext.Current.CancellationToken));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            var aliasRoot = Path.Combine(root, "alias");
            var protectedPath = Path.Combine(aliasRoot, catalog.Entries[0].RelativePngPath);
            Directory.CreateDirectory(Path.GetDirectoryName(protectedPath)!);
            File.WriteAllBytes(protectedPath, rom);
            Assert.Throws<InvalidDataException>(() =>
                GbcTextureOutput.WritePngs(catalog, aliasRoot, [input, protectedPath], TestContext.Current.CancellationToken));
            Assert.Single(Directory.GetFiles(aliasRoot, "*", SearchOption.AllDirectories));
            Assert.Equal(rom, File.ReadAllBytes(protectedPath));
            var cancelledRoot = Path.Combine(root, "cancelled");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() =>
                GbcTextureOutput.WritePngs(catalog, cancelledRoot, [input], cancelled.Token));
            Assert.False(Directory.Exists(cancelledRoot));
            Assert.Equal(rom, File.ReadAllBytes(input));
            Assert.Equal(Path.Combine(root, "nested", "game.gbc-images", "thps-gbc"),
                GbcTextureOutput.GetOutputDirectory(root, "nested/game.gbc", true, catalog));
            Assert.Equal(Path.Combine(root, "game.gbc-images", "thps-gbc"),
                GbcTextureOutput.GetOutputDirectory(root, "nested/game.gbc", false, catalog));
            Assert.Equal(Path.Combine(root, "games.jar", "folder", "game.gbc-images", "thps-gbc"),
                GbcTextureOutput.GetOutputDirectory(root, "C:/inputs/games.jar::folder/game.gbc", true, catalog));
            Assert.Throws<InvalidDataException>(() =>
                GbcTextureOutput.GetOutputDirectory(root, "../game.gbc", true, catalog));
        });
    }

    [Fact]
    public void DifferentTitlesWithTheSameFlattenedBasenameHaveDisjointEveryImagePaths()
    {
        var first = GbcTextureCatalog.Load(Rom(1), TestContext.Current.CancellationToken);
        var second = GbcTextureCatalog.Load(Rom(2), TestContext.Current.CancellationToken);
        var root = Path.Combine(Path.GetTempPath(), "gbc-title-output-paths");
        var firstRoot = GbcTextureOutput.GetOutputDirectory(root, "thps1/game.gbc", false, first);
        var secondRoot = GbcTextureOutput.GetOutputDirectory(root, "thps2/game.gbc", false, second);
        Assert.Equal(Path.Combine(root, "game.gbc-images", "thps-gbc"), firstRoot);
        Assert.Equal(Path.Combine(root, "game.gbc-images", "thps2-gbc"), secondRoot);
        var firstPaths = first.Entries.Select(entry => Path.Combine(firstRoot, entry.RelativePngPath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.All(second.Entries,
            entry => Assert.DoesNotContain(Path.Combine(secondRoot, entry.RelativePngPath), firstPaths));
        Assert.NotEqual(Path.Combine(firstRoot, "bitmaps", "screen_00.png"),
            Path.Combine(secondRoot, "bitmaps", "screen_00.png"));
    }

    private JsonDocument Golden(int title)
    {
        return JsonDocument.Parse(
            File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, $"GbcThps{title}Textures.json")));
    }

    private byte[] Rom(int title)
    {
        var path = paths.FindGbcRom(title switch { 1 => "Tony Hawk's Pro Skater (2000-3, GBC - Final)", 2 => "Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)", _ => "Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)" });
        Assert.SkipWhen(path == null, $"THPS{title} GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private void WithOutput([JetBrains.Annotations.InstantHandle] Action<string, string, byte[]> action)
    {
        // The cartridge is synthetic, so the output needs no sample tree (absent on CI runners).
        var parent = paths.TestOutputDir ?? Path.GetTempPath();
        var root = Path.Combine(parent, "gbc-texture-output-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var rom = Rom(1);
            var input = Path.Combine(root, "source.gbc");
            File.WriteAllBytes(input, rom);
            action(root, input, rom);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root, parent, "gbc-texture-output-test-");
        }
    }

    private static int I(JsonElement value, string name)
    {
        return value.GetProperty(name).GetInt32();
    }

    private static int? N(JsonElement value, string name)
    {
        return value.GetProperty(name).ValueKind == JsonValueKind.Null ? null : I(value, name);
    }

    private static string S(JsonElement value, string name)
    {
        return value.GetProperty(name).GetString()!;
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private sealed class CountingSource(byte[] bytes) : AssetSource
    {
        public byte[] Bytes = bytes;
        public int Failures;
        public int Reads;
        public override string DisplayName => "counting.gbc";
        public override string EntryName => "counting.gbc";

        public override byte[] ReadBytes()
        {
            Interlocked.Increment(ref Reads);
            if (Failures-- > 0)
            {
                throw new IOException("one failed read");
            }

            return (byte[])Bytes.Clone();
        }

        public override bool CompanionExists(string nameWithExtension)
        {
            return false;
        }

        public override byte[]? TryReadCompanion(string nameWithExtension)
        {
            return null;
        }

        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null)
        {
            return null;
        }
    }
}
