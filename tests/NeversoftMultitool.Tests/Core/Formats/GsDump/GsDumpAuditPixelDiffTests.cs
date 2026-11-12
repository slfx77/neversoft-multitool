using NeversoftMultitool.Core.Formats.GsDump;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace NeversoftMultitool.Tests.Core.Formats.GsDump;

public sealed class GsDumpAuditPixelDiffTests
{
    [Fact]
    public void CompareAgainstPixels_FullImageRegionUsesRawDifferences()
    {
        byte[] renderPixels = [255, 255, 255, 255];
        byte[] referencePixels = [0, 0, 0, 255];

        var stats = GsDumpAuditPixelDiff.CompareAgainstPixels(
            renderPixels,
            1,
            1,
            referencePixels,
            1,
            1,
            null);

        Assert.Equal(255d, stats.MeanAbsoluteError);
        Assert.Equal(255, stats.MaxChannelDifference);
        var region = Assert.Single(stats.TopMismatchRegions);
        Assert.Equal(255d, region.MeanAbsoluteError);
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(4, 1)]
    public void CompareAgainstPngPreservesDecodedSamplesAndExistingResize(int width, int height)
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAABGdBTUEAAYagMeiWXwAAABpJREFUeJxj4BKRYxDRsGlg+M/A8J+RifkfABw3BDcoe7yyAAAAAElFTkSuQmCC");
        var directory = Directory.CreateTempSubdirectory("nmt-gs-reference-");
        try
        {
            var path = Path.Combine(directory.FullName, "reference.png");
            File.WriteAllBytes(path, png);
            using var legacy = Image.Load<Rgba32>(png);
            if (legacy.Width != width || legacy.Height != height) legacy.Mutate(context => context.Resize(width, height));
            var expected = new byte[width * height * 4];
            legacy.CopyPixelDataTo(expected);

            var result = GsDumpAuditPixelDiff.CompareAgainstPng(expected, width, height, path, diffPath: null);

            Assert.Equal(0d, result.MeanAbsoluteError);
            Assert.Equal(0d, result.RootMeanSquareError);
            Assert.Equal(0, result.MaxChannelDifference);
            Assert.Equal(png, File.ReadAllBytes(path));
        }
        finally { directory.Delete(recursive: true); }
    }

}