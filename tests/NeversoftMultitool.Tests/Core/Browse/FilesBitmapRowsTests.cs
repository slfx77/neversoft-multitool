// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Rle;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     B3: a Files bitmap is decoded by the Bitmaps view's own loader, at its detected width until a width is typed;
///     the typed width stays on the bitmap's row, where the tile picture reads it.
/// </summary>
/// <param name="paths">The test data locations.</param>
public sealed class FilesBitmapRowsTests(TestPaths paths)
{
    /// <summary>A raw bitmap's row detects its width once, and a typed width is clamped and wins until cleared.</summary>
    [Fact]
    public async Task RowKeepsTheTypedWidthAndDetectsOnce()
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = ReadTestFile("legal.rle");
        await using var folder = BrowseTestFolder.CreateFiles(("Rle/legal.rle", bytes),
            ("readme.txt", new byte[] { 1, 2, 3 }));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var node = tree.Find("Rle/legal.rle")!;
        var rows = new FilesBitmapRows();
        Assert.Null(rows.Find(node));
        var row = rows.Get(node, tree)!;
        Assert.NotNull(row);
        Assert.Same(row, rows.Get(node, tree));
        Assert.Same(row, rows.Find(node));
        Assert.Null(rows.Get(tree.Find("Rle")!, tree));
        Assert.False(row.HasSelfDescribedDimensions);
        Assert.Null(row.KnownWidth);

        var detected = row.DetectedWidth(token);
        Assert.Equal(BitmapPreviewLoader.DetectWidth(new FileSystemAssetSource(folder.PathOf("Rle/legal.rle")), token),
            detected);
        Assert.True(detected > 0);
        Assert.Equal(detected, row.KnownWidth);
        Assert.Equal(detected, row.EffectiveWidth(token));

        row.WidthOverride = 5000;
        Assert.Equal(FilesBitmapRow.MaximumWidth, row.WidthOverride);
        Assert.Equal(FilesBitmapRow.MaximumWidth, row.EffectiveWidth(token));
        row.WidthOverride = -3;
        Assert.Equal(FilesBitmapRow.MinimumWidth, row.WidthOverride);
        row.WidthOverride = null;
        Assert.Null(row.WidthOverride);
        Assert.Equal(detected, row.EffectiveWidth(token));
    }

    /// <summary>The loader gives the decoder's pixels as RGBA of the decoder's size, as the Bitmaps view showed them.</summary>
    /// <param name="fileName">A TestData bitmap.</param>
    [Theory]
    [InlineData("legal.rle")]
    [InlineData("loadlogo.rle")]
    [InlineData("load01.bmr")]
    [InlineData("title.bmr")]
    public void LoaderDecodesAtTheDetectedWidth(string fileName)
    {
        var token = TestContext.Current.CancellationToken;
        Assert.SkipWhen(!paths.HasTestData, "Test data not available");
        var path = Path.Combine(paths.RleDir!, fileName);
        Assert.SkipWhen(!File.Exists(path), $"Test file not found: {fileName}");
        var source = new FileSystemAssetSource(path);
        var width = BitmapPreviewLoader.DetectWidth(source, token);
        var preview = BitmapPreviewLoader.Decode(source, fileName, width, token);
        Assert.True(preview.Result.Success, preview.Result.ErrorMessage);
        var image = Assert.IsType<DecodedImage>(preview.Image);
        Assert.Equal(preview.Result.Width, image.Width);
        Assert.Equal(preview.Result.Height, image.Height);
        Assert.Null(preview.Frames);
        Assert.Null(preview.Diagnostic);
        var again = BitmapPreviewLoader.Normalize(preview.Result, token);
        Assert.Equal(image.Width, again.Width);
        Assert.Equal(image.Height, again.Height);
    }

    [Fact]
    public async Task SavePngPublishesTheCurrentManualWidthPixels()
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = ReadTestFile("legal.rle");
        await using var folder = BrowseTestFolder.CreateFiles(("legal.rle", bytes));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var node = tree.Find("legal.rle")!;
        var row = new FilesBitmapRows().Get(node, tree)!;
        var detected = row.DetectedWidth(token);
        Assert.True(detected > 1);
        row.WidthOverride = detected / 2;
        var preview = BitmapPreviewLoader.Decode(row.Source, row.FileName, row.EffectiveWidth(token), token);
        var image = Assert.IsType<DecodedImage>(preview.Image);
        Assert.Equal(detected / 2, image.Width);
        var sourcePath = BrowseAssetSources.PhysicalInputPath(node, tree);
        Assert.Equal(folder.PathOf("legal.rle"), sourcePath);
        var result = folder.PathOf("current.png");
        new FilesPngImage(image, "legal").Save(result, sourcePath, token);
        using var png = await Image.LoadAsync<Rgba32>(result, token);
        Assert.Equal((image.Width, image.Height), (png.Width, png.Height));
        var pixels = new byte[image.Pixels.Length];
        png.CopyPixelDataTo(pixels);
        Assert.Equal(image.Pixels.ToArray(), pixels);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(sourcePath!, token));
    }

    [Fact]
    public async Task SavePngProtectsTheInputAndResolvedCompanion()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] original = [13, 19, 23];
        byte[] texels = [31, 37, 41];
        await using var folder = BrowseTestFolder.CreateFiles(("texture.bin", original), ("texels.bin", texels));
        var source = folder.PathOf("texture.bin");
        var companion = folder.PathOf("texels.bin");
        var selection = new FilesPngImage(new DecodedImage(1, 1, new byte[] { 17, 45, 91, 255 }),
            "texture_000", companion);
        Assert.Throws<InvalidDataException>(() => selection.Save(source, source, token));
        Assert.Throws<InvalidDataException>(() => selection.Save(companion, source, token));
        Assert.Equal(original, await File.ReadAllBytesAsync(source, token));
        Assert.Equal(texels, await File.ReadAllBytesAsync(companion, token));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var target = folder.PathOf("canceled.png");
        Assert.ThrowsAny<OperationCanceledException>(() => selection.Save(target, source, canceled.Token));
        Assert.False(File.Exists(target));
    }

    /// <summary>Reads a TestData bitmap, or skips when the data is not present.</summary>
    /// <param name="fileName">The file's name in TestData/Rle.</param>
    /// <returns>Its bytes.</returns>
    private byte[] ReadTestFile(string fileName)
    {
        Assert.SkipWhen(!paths.HasTestData, "Test data not available");
        var path = Path.Combine(paths.RleDir!, fileName);
        Assert.SkipWhen(!File.Exists(path), $"Test file not found: {fileName}");
        return File.ReadAllBytes(path);
    }
}
