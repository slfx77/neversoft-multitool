using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Rle;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Texture;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Rle;

/// <summary>Pins real bitmap pixels, width-sensitive cache identity and the inherited bounded-source contract.</summary>
public sealed class BitmapBrowserThumbnailProducerTests
{
    [Fact]
    public void WidthAndOriginalOccurrenceKeepSeparatePersistentArtwork()
    {
        using var fixture = new TextureBrowserThumbnailFixture();
        var source = new TextureBrowserThumbnailFixture.Source { Primary = Bmr(31), RejectReadBytes = true };
        var producer = new BitmapBrowserThumbnailProducer(fixture.Cache);
        var first = new AssetReference("archive", "same.bmr", "entry-0");
        var second = new AssetReference("archive", "same.bmr", "entry-1");
        var token = TestContext.Current.CancellationToken;

        var square = Assert.IsType<DecodedImage>(producer.Produce(source, first, "same.bmr", 2, 4, token));
        var wide = Assert.IsType<DecodedImage>(producer.Produce(source, first, "same.bmr", 4, 4, token));
        var duplicate = Assert.IsType<DecodedImage>(producer.Produce(source, second, "same.bmr", 4, 4, token));
        var hit = Assert.IsType<DecodedImage>(producer.Produce(source, first, "same.bmr", 2, 4, token));

        Assert.Equal((4, 4), (square.Width, square.Height));
        Assert.Equal((4, 1), (wide.Width, wide.Height));
        Assert.Equal(wide.Pixels.ToArray(), duplicate.Pixels.ToArray());
        Assert.Equal(square.Pixels.ToArray(), hit.Pixels.ToArray());
        Assert.Equal(new byte[] { 248, 0, 0, 255 }, wide.Pixels.Span[..4].ToArray());
        Assert.Equal(3, fixture.StoredThumbnails());
        Assert.Equal(4, source.OpenCount);
        Assert.Equal(source.OpenCount, source.DisposedStreams);
    }

    [Fact]
    public void SameSizeAndTimestampContentChangeCannotReturnOldBitmap()
    {
        using var fixture = new TextureBrowserThumbnailFixture();
        File.WriteAllBytes(fixture.InputPath, Bmr(31));
        var timestamp = File.GetLastWriteTimeUtc(fixture.InputPath);
        var source = new FileSystemAssetSource(fixture.InputPath);
        var producer = new BitmapBrowserThumbnailProducer(fixture.Cache);
        var identity = new AssetReference("folder", "same.bmr");
        var token = TestContext.Current.CancellationToken;

        var first = producer.Produce(source, identity, "same.bmr", 4, 4, token);
        File.WriteAllBytes(fixture.InputPath, Bmr(992));
        File.SetLastWriteTimeUtc(fixture.InputPath, timestamp);
        var changed = producer.Produce(source, identity, "same.bmr", 4, 4, token);

        Assert.Equal(new byte[] { 248, 0, 0, 255 }, Assert.IsType<DecodedImage>(first).Pixels.Span[..4].ToArray());
        Assert.Equal(new byte[] { 0, 248, 0, 255 }, Assert.IsType<DecodedImage>(changed).Pixels.Span[..4].ToArray());
        Assert.Equal(2, fixture.StoredThumbnails());
    }

    [Fact]
    public void HeaderDimensionsIgnoreWidthOverridesAndRetainAlphaOnCacheHit()
    {
        using var fixture = new TextureBrowserThumbnailFixture();
        using var image = new Image<Rgba32>(2, 1, new Rgba32(20, 40, 60, 128));
        using var encoded = new MemoryStream();
        image.SaveAsPng(encoded);
        var source = new TextureBrowserThumbnailFixture.Source { Primary = encoded.ToArray(), RejectReadBytes = true };
        var producer = new BitmapBrowserThumbnailProducer(fixture.Cache);
        var identity = new AssetReference("folder", "alpha.png");
        var token = TestContext.Current.CancellationToken;

        var original = Assert.IsType<DecodedImage>(producer.Produce(source, identity, "alpha.png", 2, 2, token));
        var ignoredOverride = Assert.IsType<DecodedImage>(producer.Produce(source, identity, "alpha.png", 999, 2, token));

        Assert.Equal(new byte[] { 20, 40, 60, 128, 20, 40, 60, 128 }, original.Pixels.ToArray());
        Assert.Equal(original.Pixels.ToArray(), ignoredOverride.Pixels.ToArray());
        Assert.Equal((2, 1), (ignoredOverride.Width, ignoredOverride.Height));
        Assert.Equal(1, fixture.StoredThumbnails());
    }

    [Fact]
    public void AnimatedGifArtworkPreservesTheExistingFirstFrameBoundary()
    {
        using var image = new Image<Rgba32>(1, 1, new Rgba32(255, 0, 0, 255));
        using var nextFrame = new Image<Rgba32>(1, 1, new Rgba32(0, 255, 0, 255));
        image.Frames.AddFrame(nextFrame.Frames.RootFrame);
        using var encoded = new MemoryStream();
        image.SaveAsGif(encoded);
        var source = new TextureBrowserThumbnailFixture.Source { Primary = encoded.ToArray(), RejectReadBytes = true };
        var producer = new BitmapBrowserThumbnailProducer(null);

        var artwork = Assert.IsType<DecodedImage>(producer.Produce(source,
            new AssetReference("folder", "animated.gif"), "animated.gif", 0, 1, TestContext.Current.CancellationToken));

        Assert.Equal(new byte[] { 255, 0, 0, 255 }, artwork.Pixels.ToArray());
        using var preserved = Image.Load<Rgba32>(source.Primary);
        Assert.Equal(2, preserved.Frames.Count);
    }

    [Theory]
    [InlineData("bad.bin", 2)]
    [InlineData("bad.bmr", 0)]
    [InlineData("bad.bmr", 8193)]
    public void UnsupportedRouteOrWidthIsExplicitBeforeReading(string name, int width)
    {
        var source = new TextureBrowserThumbnailFixture.Source();
        var producer = new BitmapBrowserThumbnailProducer(null);

        Assert.Throws<NotSupportedException>(() => producer.Produce(source,
            new AssetReference("folder", name), name, width, 4, TestContext.Current.CancellationToken));
        Assert.Equal(0, source.OpenCount);
    }

    [Fact]
    public void CanceledCaptureAndOversizedSourceNeverPersistArtwork()
    {
        using var fixture = new TextureBrowserThumbnailFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var producer = new BitmapBrowserThumbnailProducer(fixture.Cache);
        var identity = new AssetReference("folder", "image.bmr");
        var canceled = new TextureBrowserThumbnailFixture.Source { Primary = Bmr(31), OnRead = cancellation.Cancel };

        Assert.Throws<OperationCanceledException>(() => producer.Produce(canceled, identity,
            "image.bmr", 2, 4, cancellation.Token));

        var oversized = new TextureBrowserThumbnailFixture.Source { DeclaredLength = 64 * 1024 * 1024 + 1L };
        Assert.Throws<NotSupportedException>(() => producer.Produce(oversized, identity,
            "image.bmr", 2, 4, TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.StoredThumbnails());
        Assert.Equal(1, canceled.DisposedStreams);
        Assert.Equal(1, oversized.DisposedStreams);
        Assert.Equal(0, oversized.ReadCount);
    }

    [Fact]
    public void InvalidImageKeepsDecoderFailureExplicit()
    {
        var source = new TextureBrowserThumbnailFixture.Source { Primary = [0, 1, 2, 3] };
        var producer = new BitmapBrowserThumbnailProducer(null);

        var error = Assert.Throws<InvalidDataException>(() => producer.Produce(source,
            new AssetReference("folder", "broken.png"), "broken.png", 0, 4, TestContext.Current.CancellationToken));
        Assert.Contains(".png", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Failed thumbnail input cleanup retains its original source lease until a later successful explicit retry.</summary>
    /// <param name="closeFailures">One failed capture close, optionally followed by one failed owner-retirement attempt.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task FailedCursorRetirementKeepsTheSourceLeaseUntilExplicitRetry(int closeFailures)
    {
        using var fixture = new TextureBrowserThumbnailFixture();
        var failure = new IOException("Original bitmap cursor close failed.");
        using var cursor = new AudioRetirementTestStream(Bmr(31))
        {
            CloseFailure = failure,
            CloseFailuresRemaining = closeFailures,
            BeforeClose = () => Assert.Equal(0, fixture.StoredThumbnails())
        };
        using var source = new WavePassThroughTestSource("original.bmr", () => cursor);
        await using var producer = new BitmapBrowserThumbnailProducer(fixture.Cache);
        await using var sourceOwner = new MediaInputOwner(new ExploreArchiveOwner(source));
        await using var lease = sourceOwner.AcquireLease();
        await sourceOwner.DisposeAsync();
        var identity = new AssetReference("archive", "original.bmr", "entry-0");
        var token = TestContext.Current.CancellationToken;

        Assert.Same(failure, Assert.Throws<IOException>(() => producer.Produce(source, identity,
            "original.bmr", 2, 4, token)));
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.False(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Throws<IOException>(() => producer.Produce(source, identity, "original.bmr", 2, 4, token));
        Assert.Equal(1, source.Opens);

        // This is the same dependency order retained on failed loader construction, and used by its disposal.
        var retained = new RetainedAsyncDisposal();
        await using var retirement = retained.Own(new MediaInputOwner(producer, lease))!;
        Assert.True(retained.HasPending);
        if (closeFailures == 2)
        {
            var cleanup = await Assert.ThrowsAsync<AggregateException>(async () => await retirement.DisposeAsync());
            Assert.Contains(failure, cleanup.Flatten().InnerExceptions);
            Assert.True(retained.HasPending);
            Assert.Equal(2, cursor.DisposeAttempts);
            Assert.False(cursor.Closed);
            Assert.False(source.Disposed);
            await retained.RetryFailedAsync();
        }
        else
        {
            await retirement.DisposeAsync();
        }

        Assert.False(retained.HasPending);
        Assert.True(cursor.Closed);
        Assert.True(source.Disposed);
        Assert.Equal(closeFailures + 1, cursor.DisposeAttempts);
        await retirement.DisposeAsync();
        Assert.Equal(closeFailures + 1, cursor.DisposeAttempts);
        Assert.Throws<ObjectDisposedException>(() => producer.Produce(source, identity, "original.bmr", 2, 4, token));
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.Equal(0, fixture.StoredThumbnails());
    }

    /// <summary>Four opaque BGR555 pixels followed by the format's eight padding bytes.</summary>
    private static byte[] Bmr(ushort firstColor) =>
        [(byte)firstColor, (byte)(firstColor >> 8), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
}
