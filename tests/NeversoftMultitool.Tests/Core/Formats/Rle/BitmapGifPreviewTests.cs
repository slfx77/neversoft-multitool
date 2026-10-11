using NeversoftMultitool.Core.Formats.Rle;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Texture;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Tests.Core.Formats.Rle;

/// <summary>Checks GIF frame pixels, compatibility, source cursors and explicit selection limits through the NMT adapter.</summary>
public sealed class BitmapGifPreviewTests
{
    /// <summary>Frame selection returns independent red/blue pixels while the original bitmap conversion remains on frame zero.</summary>
    [Fact]
    public void FirstAndSelectedFramesPreservePixelsAndLegacyDefault()
    {
        var encoded = Animation();
        var unchanged = encoded.ToArray();
        var observed = new TextureBrowserThumbnailFixture.Source { Primary = encoded, RejectReadBytes = true };
        var source = new BitmapGifPreviewTestSource(observed, "animation.GIF");
        var policy = new ImageFramePolicy(2, 2, 4, 48);
        var token = TestContext.Current.CancellationToken;

        var preview = BitmapGifPreview.ReadFirst(source, policy, token);
        var inspection = Assert.IsType<ImageFrameInspection>(preview.Frames);
        Assert.Equal((2, 1, 2), (inspection.Width, inspection.Height, inspection.FrameCount));
        Assert.True(inspection.IsComplete);
        Assert.Null(preview.Diagnostic);
        Assert.True(preview.Result.Success, preview.Result.ErrorMessage);
        Assert.Equal((2, 1), (preview.Result.Width, preview.Result.Height));
        Assert.Equal(new byte[] { 255, 0, 0, 255, 255, 0, 0, 255 }, preview.Result.RgbaPixels);

        var first = BitmapGifPreview.DecodeFrame(source, 0, policy, token);
        var second = BitmapGifPreview.DecodeFrame(source, 1, policy, token);
        var legacy = BitmapFile.Convert(encoded, "animation.gif", null);
        Assert.True(legacy.Success, legacy.ErrorMessage);
        Assert.Equal(new byte[] { 255, 0, 0, 255, 255, 0, 0, 255 }, legacy.RgbaPixels);
        Assert.Equal(unchanged, encoded);
        Assert.Equal(3, observed.OpenCount);
        Assert.Equal(3, observed.DisposedStreams);

        // Returned frame arrays must outlive every closed cursor and the encoded source storage.
        Array.Clear(encoded);
        Assert.Equal((2, 1), (first.Width, first.Height));
        Assert.Equal((2, 1), (second.Width, second.Height));
        Assert.Equal(new byte[] { 255, 0, 0, 255, 255, 0, 0, 255 }, first.Pixels.ToArray());
        Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 0, 255, 255 }, second.Pixels.ToArray());
    }

    /// <summary>The existing forward-only fallback selects a later frame and releases the request's original cursor.</summary>
    [Fact]
    public void ForwardOnlySelectionReturnsOwnedPixelsAndDisposesCursor()
    {
        var observed = new TextureBrowserThumbnailFixture.Source
        {
            Primary = Animation(), RejectReadBytes = true, ForwardOnly = true
        };
        var source = new BitmapGifPreviewTestSource(observed);

        var selected = BitmapGifPreview.DecodeFrame(source, 1, new ImageFramePolicy(2, 2, 4, 48),
            TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 0, 255, 255 }, selected.Pixels.ToArray());
        Assert.Equal(1, observed.OpenCount);
        Assert.Equal(1, observed.DisposedStreams);
        Assert.True(observed.ReadCount > 0);
    }

    /// <summary>An oversized GIF is refused before seekable reads or after bounded forward-only reads, releasing either cursor.</summary>
    [Fact]
    public void ForwardOnlyEncodedBudgetBoundsConsumptionAndDisposesCursor()
    {
        const int maximumEncodedBytes = 32;
        var encoded = Animation();
        var unchanged = encoded.ToArray();
        Assert.True(encoded.Length > maximumEncodedBytes + 1);
        var observed = new TextureBrowserThumbnailFixture.Source { Primary = encoded, RejectReadBytes = true };
        BitmapGifPreviewBudgetReadStream? counted = null;
        var source = new BitmapGifPreviewTestSource(observed,
            openRead: token => counted = new BitmapGifPreviewBudgetReadStream(observed.OpenRead(token)));

        Assert.Throws<NotSupportedException>(() => BitmapGifPreview.DecodeFrame(source, 1,
            new ImageFramePolicy(2, 2, 4, 48), TestContext.Current.CancellationToken, maximumEncodedBytes));

        var input = Assert.IsType<BitmapGifPreviewBudgetReadStream>(counted);
        Assert.InRange(input.ConsumedBytes, maximumEncodedBytes, maximumEncodedBytes + 1);
        Assert.True(input.ConsumedBytes < encoded.Length);
        Assert.InRange(input.LargestRequest, 1, maximumEncodedBytes);
        Assert.Equal(1, observed.OpenCount);
        Assert.Equal(1, observed.DisposedStreams);
        Assert.Equal(1, input.DisposeCalls);
        Assert.Equal(unchanged, encoded);

        var seekable = new TextureBrowserThumbnailFixture.Source { Primary = encoded, RejectReadBytes = true };
        Assert.Throws<NotSupportedException>(() => BitmapGifPreview.DecodeFrame(new BitmapGifPreviewTestSource(seekable), 1,
            new ImageFramePolicy(2, 2, 4, 48), TestContext.Current.CancellationToken, maximumEncodedBytes));
        Assert.Equal(0, seekable.ReadCount);
        Assert.Equal(1, seekable.OpenCount);
        Assert.Equal(1, seekable.DisposedStreams);
        Assert.Equal(unchanged, encoded);
    }

    /// <summary>Oversized optional input retains the legacy first image without advertising choices that selection would reject.</summary>
    [Fact]
    public void EncodedDiscoveryLimitPreservesFirstImageWithoutOfferingFrames()
    {
        var encoded = Animation();
        var observed = new TextureBrowserThumbnailFixture.Source { Primary = encoded, RejectReadBytes = true };
        var source = new BitmapGifPreviewTestSource(observed);

        var preview = BitmapGifPreview.ReadFirst(source, new ImageFramePolicy(2, 2, 4, 48),
            TestContext.Current.CancellationToken, 32);

        Assert.True(preview.Result.Success, preview.Result.ErrorMessage);
        Assert.Equal(new byte[] { 255, 0, 0, 255, 255, 0, 0, 255 }, preview.Result.RgbaPixels);
        Assert.Null(preview.Frames);
        Assert.False(string.IsNullOrWhiteSpace(preview.Diagnostic));
        Assert.Equal(1, observed.OpenCount);
        Assert.Equal(1, observed.DisposedStreams);
        Assert.True(observed.ReadCount > 0);
    }

    /// <summary>Already-canceled first-frame and selection requests do not open or read the source.</summary>
    [Fact]
    public void PreCanceledRequestsDoNotOpenSource()
    {
        var observed = new TextureBrowserThumbnailFixture.Source { Primary = Animation(), RejectReadBytes = true };
        var source = new BitmapGifPreviewTestSource(observed);
        var policy = new ImageFramePolicy(2, 2, 4, 48);
        var token = new CancellationToken(canceled: true);

        var first = Assert.Throws<OperationCanceledException>(() => BitmapGifPreview.ReadFirst(source, policy, token));
        var selected = Assert.Throws<OperationCanceledException>(() => BitmapGifPreview.DecodeFrame(source, 1, policy, token));

        Assert.Equal(token, first.CancellationToken);
        Assert.Equal(token, selected.CancellationToken);
        Assert.Equal(0, observed.OpenCount);
        Assert.Equal(0, observed.ReadCount);
        Assert.Equal(0, observed.DisposedStreams);
    }

    /// <summary>Cancellation caused by a real source read propagates from both entry points and closes each opened cursor.</summary>
    [Fact]
    public void CancellationDuringReadDisposesEachRequestCursor()
    {
        foreach (var selectFrame in new[] { false, true })
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var observed = new TextureBrowserThumbnailFixture.Source
            {
                Primary = Animation(), RejectReadBytes = true, OnRead = cancellation.Cancel
            };
            var source = new BitmapGifPreviewTestSource(observed);
            var policy = new ImageFramePolicy(2, 2, 4, 48);

            var error = Assert.Throws<OperationCanceledException>(() =>
            {
                if (selectFrame)
                {
                    BitmapGifPreview.DecodeFrame(source, 1, policy, cancellation.Token);
                }
                else
                {
                    BitmapGifPreview.ReadFirst(source, policy, cancellation.Token);
                }
            });

            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.Equal(1, observed.OpenCount);
            Assert.Equal(1, observed.DisposedStreams);
            Assert.True(observed.ReadCount > 0);
        }
    }

    /// <summary>Frame-count and aggregate pixel limits retain first-frame compatibility while refusing the unadmitted second frame.</summary>
    [Fact]
    public void LimitedInspectionPreservesFirstPixelsAndRejectsSecondFrame()
    {
        var cases = new[]
        {
            (Policy: new ImageFramePolicy(2, 2, 1, 48), Status: ImageFrameInspectionStatus.FrameLimit),
            (Policy: new ImageFramePolicy(2, 2, 4, 24), Status: ImageFrameInspectionStatus.MemoryLimit)
        };
        foreach (var item in cases)
        {
            var observed = new TextureBrowserThumbnailFixture.Source { Primary = Animation(), RejectReadBytes = true };
            var source = new BitmapGifPreviewTestSource(observed);
            var token = TestContext.Current.CancellationToken;

            var preview = BitmapGifPreview.ReadFirst(source, item.Policy, token);
            var inspection = Assert.IsType<ImageFrameInspection>(preview.Frames);
            Assert.True(preview.Result.Success, preview.Result.ErrorMessage);
            Assert.Equal(new byte[] { 255, 0, 0, 255, 255, 0, 0, 255 }, preview.Result.RgbaPixels);
            Assert.Equal(1, inspection.FrameCount);
            Assert.Equal(item.Status, inspection.Status);
            Assert.False(inspection.IsComplete);
            Assert.False(string.IsNullOrWhiteSpace(inspection.Diagnostic));
            Assert.Equal(new byte[] { 255, 0, 0, 255, 255, 0, 0, 255 },
                BitmapGifPreview.DecodeFrame(source, 0, item.Policy, token).Pixels.ToArray());
            if (item.Status == ImageFrameInspectionStatus.FrameLimit)
            {
                Assert.Throws<ArgumentOutOfRangeException>(() => BitmapGifPreview.DecodeFrame(source, 1, item.Policy, token));
            }
            else
            {
                Assert.Throws<NotSupportedException>(() => BitmapGifPreview.DecodeFrame(source, 1, item.Policy, token));
            }
            Assert.Equal(observed.OpenCount, observed.DisposedStreams);
        }
    }

    /// <summary>A malformed second GIF descriptor reports optional inspection failure without discarding a decodable red first frame.</summary>
    [Fact]
    public void MalformedLaterFramePreservesFirstResultAndReportsDiagnostic()
    {
        // A one-pixel red first frame followed by an invalid zero-width second descriptor.
        byte[] encoded =
        [
            71, 73, 70, 56, 57, 97, 1, 0, 1, 0, 128, 0, 0, 255, 0, 0, 0, 0, 255,
            44, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 68, 1, 0,
            44, 0, 0, 0, 0, 0, 0, 1, 0, 0, 2, 2, 76, 1, 0, 59
        ];
        var observed = new TextureBrowserThumbnailFixture.Source { Primary = encoded, RejectReadBytes = true };
        var source = new BitmapGifPreviewTestSource(observed);
        var policy = new ImageFramePolicy(1, 1, 4, 24);
        var token = TestContext.Current.CancellationToken;

        var preview = BitmapGifPreview.ReadFirst(source, policy, token);

        Assert.True(preview.Result.Success, preview.Result.ErrorMessage);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, preview.Result.RgbaPixels);
        Assert.Null(preview.Frames);
        Assert.False(string.IsNullOrWhiteSpace(preview.Diagnostic));
        Assert.Throws<InvalidDataException>(() => BitmapGifPreview.DecodeFrame(source, 1, policy, token));
        Assert.Equal(2, observed.OpenCount);
        Assert.Equal(2, observed.DisposedStreams);
    }

    /// <summary>GIF selection rejects a wrong filename route and valid PNG bytes under a GIF name instead of using format autodetection.</summary>
    [Fact]
    public void WrongExtensionAndNonGifContentAreRejected()
    {
        var policy = new ImageFramePolicy(2, 2, 4, 48);
        var token = TestContext.Current.CancellationToken;
        var wrongRoute = new TextureBrowserThumbnailFixture.Source { Primary = Animation(), RejectReadBytes = true };
        var pngName = new BitmapGifPreviewTestSource(wrongRoute, "animation.png");

        Assert.Throws<NotSupportedException>(() => BitmapGifPreview.ReadFirst(pngName, policy, token));
        Assert.Throws<NotSupportedException>(() => BitmapGifPreview.DecodeFrame(pngName, 0, policy, token));
        Assert.Equal(0, wrongRoute.OpenCount);

        using var image = new Image<Rgba32>(1, 1, new Rgba32(255, 0, 0, 255));
        using var encoded = new MemoryStream();
        image.SaveAsPng(encoded);
        var wrongContent = new TextureBrowserThumbnailFixture.Source { Primary = encoded.ToArray(), RejectReadBytes = true };
        var gifName = new BitmapGifPreviewTestSource(wrongContent);
        var preview = BitmapGifPreview.ReadFirst(gifName, policy, token);

        Assert.False(preview.Result.Success);
        Assert.NotNull(preview.Result.ErrorMessage);
        Assert.Null(preview.Frames);
        Assert.Throws<NotSupportedException>(() => BitmapGifPreview.DecodeFrame(gifName, 0, policy, token));
        Assert.Equal(2, wrongContent.OpenCount);
        Assert.Equal(2, wrongContent.DisposedStreams);
    }

    /// <summary>First-frame pixels and the optional complete census share one fully read source which the caller still owns.</summary>
    /// <param name="seekable">Whether the original archive-style cursor exposes its extent.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadFirst_CompleteSnapshotPreservesCensusAndSourceOwnership(bool seekable)
    {
        var encoded = Animation();
        var unchanged = encoded.ToArray();
        var input = new BinkProbeTestStream(encoded, encoded.Length, maximumRead: 17, seekable: seekable);
        using var source = new WavePassThroughTestSource("animation.GIF", () => input);

        var actual = BitmapGifPreview.ReadFirst(source, new ImageFramePolicy(2, 2, 4, 48),
            TestContext.Current.CancellationToken);

        Assert.True(actual.Result.Success, actual.Result.ErrorMessage);
        Assert.Equal(new byte[] { 255, 0, 0, 255, 255, 0, 0, 255 }, actual.Result.RgbaPixels);
        var frames = Assert.IsType<ImageFrameInspection>(actual.Frames);
        Assert.True(frames.IsComplete);
        Assert.Equal((2, 1, 2), (frames.Width, frames.Height, frames.FrameCount));
        Assert.Null(actual.Diagnostic);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(encoded.Length, input.BytesRead);
        Assert.InRange(input.MaximumRequested, 1, 64 * 1024);
        Assert.Equal(1, input.DisposeCount);
        Assert.Equal(unchanged, encoded);
        Array.Clear(encoded);
        Assert.Equal(new byte[] { 255, 0, 0, 255, 255, 0, 0, 255 }, actual.Result.RgbaPixels);
    }

    /// <summary>An original GIF suffix-read error propagates before a decodable first frame or optional census can be published.</summary>
    /// <param name="seekable">Whether the original source reports its extent.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadFirst_LateOriginalInputFaultRemainsOperational(bool seekable)
    {
        var expected = new IOException("Original GIF suffix failure.");
        var input = new BinkProbeTestStream(Animation(), 8192, maximumRead: 128, seekable: seekable)
        {
            ReadFailure = expected,
            FailAfterBytes = 6144
        };
        using var source = new WavePassThroughTestSource("animation.gif", () => input);

        var actual = Assert.Throws<IOException>(() => BitmapGifPreview.ReadFirst(source,
            new ImageFramePolicy(2, 2, 4, 48), TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(6144, input.BytesRead);
        Assert.Equal(1, input.DisposeCount);
        Assert.False(source.Disposed);
    }

    /// <summary>Source-close failure cannot be converted into a first-frame result or an optional GIF diagnostic.</summary>
    [Fact]
    public void ReadFirst_OriginalCloseFaultPrecedesCodecAndCensus()
    {
        var encoded = Animation();
        var expected = new IOException("Original GIF source close failure.");
        var input = new BinkProbeTestStream(encoded, encoded.Length) { CloseFailure = expected };
        using var source = new WavePassThroughTestSource("animation.gif", () => input);

        var actual = Assert.Throws<IOException>(() => BitmapGifPreview.ReadFirst(source,
            new ImageFramePolicy(2, 2, 4, 48), TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(encoded.Length, input.BytesRead);
        Assert.Equal(1, input.DisposeCount);
        Assert.False(source.Disposed);
    }

    /// <summary>Encodes two authored canvases: opaque red/red first, followed by opaque red/blue.</summary>
    /// <returns>A two-frame GIF whose expected pixels are independent of the preview adapter.</returns>
    private static byte[] Animation()
    {
        using var image = new Image<Rgba32>(2, 1, new Rgba32(255, 0, 0, 255));
        using var next = new Image<Rgba32>(2, 1, new Rgba32(255, 0, 0, 255));
        next[1, 0] = new Rgba32(0, 0, 255, 255);
        image.Frames.AddFrame(next.Frames.RootFrame);
        using var encoded = new MemoryStream();
        image.SaveAsGif(encoded);
        return encoded.ToArray();
    }
}
