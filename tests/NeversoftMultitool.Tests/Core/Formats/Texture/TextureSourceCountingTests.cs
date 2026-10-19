// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Pvr;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Texture.Pvr;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Texture;

/// <summary>Exercises the portable counter actually used by background texture discovery.</summary>
public sealed class TextureSourceCountingTests
{

    /// <summary>Exact process-first retirement and explicit cursor retry order.</summary>
    private static readonly string[] ProcessCursorRetirementOrder = ["process", "cursor", "cursor"];

    /// <summary>Exact cursor retirement and explicit retry order without a process prerequisite.</summary>
    private static readonly string[] CursorRetirementOrder = ["cursor", "cursor"];
    /// <summary>The actual GBC counting route observes cancellation raised by its byte source before admitting unsupported data.</summary>
    [Fact]
    public void GbcCountForwardsReadTimeCancellationAndDoesNotPoisonRetry()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var source = new TextureBatchExtractionTestSource("original.gbc", () =>
        {
            cancellation.Cancel();
            return [];
        });

        var failure = Assert.ThrowsAny<OperationCanceledException>(() => TextureSourceDecoding.CountTextures(
            source, TextureFileFormat.GbcImages, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(1, source.Reads);
        Assert.False(source.Disposed);
        // An uncanceled retry reaches ordinary format admission instead of retaining the earlier canceled attempt.
        Assert.Throws<InvalidDataException>(() => TextureSourceDecoding.CountTextures(
            source, TextureFileFormat.GbcImages, TestContext.Current.CancellationToken));
        Assert.Equal(2, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>PVR counting uses one original cursor and no complete encoded-array source read.</summary>
    /// <param name="seekable">Whether the original cursor permits seeking or requires bounded capture.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PvrCountUsesOriginalStreamAndRetainsSource(bool seekable)
    {
        var bytes = PvrStreamingTestData.Rectangle();
        var original = bytes.ToArray();
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 2, seekable: seekable);
        using var source = new WavePassThroughTestSource("original.pvr", () => cursor);

        var count = TextureSourceDecoding.CountTextures(source, TextureFileFormat.Pvr,
            TestContext.Current.CancellationToken);

        Assert.Equal(1, count);
        Assert.Equal(original, bytes);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Standard-image discovery and preview parsing use original fragmented cursors, retaining owned decoded pixels.</summary>
    /// <param name="seekable">Whether the original PNG cursor admits seeking or requires bounded capture.</param>
    /// <param name="countOnly">Whether to exercise discovery instead of the preview parser.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void StandardImageUsesOriginalCursorAndRetainsSource(bool seekable, bool countOnly)
    {
        var color = new Rgba32(17, 61, 123, 128);
        var bytes = CreatePng(color);
        var original = bytes.ToArray();
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3, seekable: seekable);
        using var source = new WavePassThroughTestSource("original.png", () => cursor);

        if (countOnly)
        {
            Assert.Equal(1, TextureSourceDecoding.CountTextures(source, TextureFileFormat.StandardImage,
                TestContext.Current.CancellationToken));
        }
        else
        {
            var result = TextureSourceDecoding.ParseStandardImage(source, TestContext.Current.CancellationToken);
            Assert.True(result.Success, result.ErrorMessage);
            var texture = Assert.Single(result.Textures);
            Assert.Equal((1, 1), (texture.Width, texture.Height));
            Assert.Equal(new byte[] { color.R, color.G, color.B, color.A }, texture.Pixels);
            Assert.Equal(original, bytes);
            Array.Clear(bytes);
            Assert.Equal(new byte[] { color.R, color.G, color.B, color.A }, texture.Pixels);
        }

        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Read-time cancellation escapes both standard-image discovery and preview parsing with the original token.</summary>
    /// <param name="seekable">Whether cancellation occurs during direct reads or bounded forward capture.</param>
    /// <param name="countOnly">Whether to exercise discovery instead of the preview parser.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void StandardImageCancellationRetiresCursor(bool seekable, bool countOnly)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var bytes = CreatePng(new Rgba32(17, 61, 123, 128));
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3, seekable: seekable);
        cursor.AfterRead = _ =>
        {
            if (cursor.BytesRead >= 12)
            {
                cancellation.Cancel();
            }
        };
        using var source = new WavePassThroughTestSource("original.png", () => cursor);

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            if (countOnly)
            {
                TextureSourceDecoding.CountTextures(source, TextureFileFormat.StandardImage, cancellation.Token);
            }
            else
            {
                TextureSourceDecoding.ParseStandardImage(source, cancellation.Token);
            }
        });

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A malformed standard PNG remains a zero count and its original cursor retires without a byte-array fallback.</summary>
    /// <param name="seekable">Whether malformed bytes are read directly or through bounded forward capture.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MalformedStandardImageKeepsZeroCountAndRetiresCursor(bool seekable)
    {
        byte[] bytes = [0x89, 0x50, 0x4e, 0x47];
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 1, seekable: seekable);
        using var source = new WavePassThroughTestSource("malformed.png", () => cursor);

        Assert.Equal(0, TextureSourceDecoding.CountTextures(source, TextureFileFormat.StandardImage,
            TestContext.Current.CancellationToken));

        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Original image read errors and cleanup faults remain retryable, with marked dependents retired before the cursor.</summary>
    /// <param name="marked">Whether the read error carries an existing generic streaming prerequisite.</param>
    /// <returns>Completion after explicit ordered retries release the exact original cursor.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StandardImageReadFailureRetainsOriginalErrorAndOrderedRetry(bool marked)
    {
        var order = new List<string>();
        var prerequisite = new AssetInputRetirementFixture("process", order);
        var failure = new IOException("Original PNG read failed.");
        var cleanup = new IOException("Original PNG cursor close failed.");
        if (marked)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = prerequisite;
        }
        using var cursor = new AudioRetirementTestStream(CreatePng(new Rgba32(17, 61, 123, 128)))
        {
            ReadFailure = failure,
            CloseFailure = cleanup,
            CloseFailuresRemaining = 1,
            BeforeClose = () => order.Add("cursor")
        };
        using var source = new WavePassThroughTestSource("failed.png", () => cursor);

        var actual = Assert.Throws<IOException>(() => TextureSourceDecoding.ParseStandardImage(
            source, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.False(cursor.Closed);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(TextureSourceDecoding.GetInputRetirement(actual));
        Assert.Same(retirement, PvrFileDecoder.GetInputRetirement(actual));
        if (marked)
        {
            Assert.Equal(0, cursor.DisposeAttempts);
            Assert.Equal(0, prerequisite.Attempts);
            Assert.Same(cleanup, await Assert.ThrowsAsync<IOException>(async () => await retirement.DisposeAsync()));
            Assert.False(cursor.Closed);
            Assert.Equal(1, prerequisite.SuccessfulDisposals);
        }
        else
        {
            Assert.Equal(1, cursor.DisposeAttempts);
            Assert.Same(cleanup, actual.Data["StandardImageFile.InputCleanupFailure"]);
        }
        await retirement.DisposeAsync();

        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Equal(marked ? ProcessCursorRetirementOrder : CursorRetirementOrder, order);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A canceled count cannot open, materialize or admit the GBC source cache.</summary>
    /// <param name="formatValue">An existing format taking the streamed, byte or cached route.</param>
    [Theory]
    [InlineData((int)TextureFileFormat.Pvr)]
    [InlineData((int)TextureFileFormat.N64Tex)]
    [InlineData((int)TextureFileFormat.GbcImages)]
    [InlineData((int)TextureFileFormat.StandardImage)]
    public void PreCanceledCountDoesNotReadInput(int formatValue)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        using var source = new WavePassThroughTestSource("original.pvr", () =>
            throw new InvalidOperationException("A canceled count opened its input."));

        var actual = Assert.ThrowsAny<OperationCanceledException>(() => TextureSourceDecoding.CountTextures(
            source, (TextureFileFormat)formatValue, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>The decoder's recovered malformed-container result remains a zero count.</summary>
    [Fact]
    public void MalformedPvrKeepsZeroCountAndRetiresCursor()
    {
        var bytes = PvrStreamingTestData.Malformed();
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 1, seekable: false);
        using var source = new WavePassThroughTestSource("malformed.pvr", () => cursor);

        var count = TextureSourceDecoding.CountTextures(source, TextureFileFormat.Pvr,
            TestContext.Current.CancellationToken);

        Assert.Equal(0, count);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Counting cancellation is preserved through real fragmented input decoding and cleanup.</summary>
    [Fact]
    public void CancellationDuringPvrReadEscapesInsteadOfReturningZero()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var bytes = PvrStreamingTestData.Twiddled();
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 2, seekable: false);
        cursor.AfterRead = _ =>
        {
            if (cursor.BytesRead >= 12)
            {
                cancellation.Cancel();
            }
        };
        using var source = new WavePassThroughTestSource("original.pvr", () => cursor);

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            TextureSourceDecoding.CountTextures(source, TextureFileFormat.Pvr, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A failed original-input close cannot be normalized into a zero count or lose its retry owner.</summary>
    /// <returns>Completion after the exact pending cursor retires successfully.</returns>
    [Fact]
    public async Task InputCloseFailureRetainsOriginalFailureAndRetryOwner()
    {
        var failure = new IOException("PVR count input close failed.");
        using var cursor = new AudioRetirementTestStream(PvrStreamingTestData.Rectangle())
        {
            CloseFailure = failure,
            CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("original.pvr", () => cursor);

        var actual = Assert.Throws<IOException>(() => TextureSourceDecoding.CountTextures(
            source, TextureFileFormat.Pvr, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.False(cursor.Closed);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(PvrFileDecoder.GetInputRetirement(actual));
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Non-PVR formats retain the existing byte-reader contract and its original failures.</summary>
    [Fact]
    public void NonPvrCountPreservesExistingByteReaderFailure()
    {
        using var source = new WavePassThroughTestSource("original.tex.n64", () =>
            throw new InvalidOperationException("The byte-based route unexpectedly opened a stream."));

        Assert.Throws<InvalidOperationException>(() => TextureSourceDecoding.CountTextures(
            source, TextureFileFormat.N64Tex, TestContext.Current.CancellationToken));

        Assert.Equal(1, source.Reads);
        Assert.Equal(0, source.Opens);
        Assert.False(source.Disposed);
    }

    /// <summary>Encodes a known pixel as a valid PNG for the actual source-opening discovery and preview routes.</summary>
    /// <param name="color">The literal expected decoded RGBA pixel.</param>
    /// <returns>A complete PNG with valid container checksums.</returns>
    private static byte[] CreatePng(Rgba32 color)
    {
        using var image = new Image<Rgba32>(1, 1, color);
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }
}
