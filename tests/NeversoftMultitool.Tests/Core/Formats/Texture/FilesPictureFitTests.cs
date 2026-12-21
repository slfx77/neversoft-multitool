// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Texture;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Texture;

public sealed class FilesPictureFitTests
{
    [Theory]
    [InlineData(8, 32, 208, 8, 32)]
    [InlineData(32, 8, 312, 32, 8)]
    [InlineData(416, 208, 208, 208, 104)]
    public async Task PicturesKeepNativeDimensionsUpToTheSliderBound(int width, int height, int limit,
        int expectedWidth, int expectedHeight)
    {
        var token = TestContext.Current.CancellationToken;
        var source = new BufferedAssetSource("picture", "sample.psx", [1]);
        var image = new DecodedImage(width, height, new byte[width * height * 4]);
        await using var producer = TextureBrowserThumbnailProducer.ForFiles();
        var output = producer.Produce(source, "sample", 0, limit, false, (_, _, _) => image, token);
        Assert.NotNull(output);
        Assert.Equal((expectedWidth, expectedHeight), (output.Width, output.Height));
        if (width <= limit && height <= limit)
        {
            Assert.Same(image, output);
        }
    }
}
