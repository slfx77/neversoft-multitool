// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Pvr;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Texture.Pvr;

namespace NeversoftMultitool.Tests.Core.Formats.Texture;

/// <summary>Exercises the portable counter actually used by background texture discovery.</summary>
public sealed class TextureSourceCountingTests
{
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

    /// <summary>A canceled count cannot open, materialize or admit the GBC source cache.</summary>
    /// <param name="formatValue">An existing format taking the streamed, byte or cached route.</param>
    [Theory]
    [InlineData((int)TextureFileFormat.Pvr)]
    [InlineData((int)TextureFileFormat.N64Tex)]
    [InlineData((int)TextureFileFormat.GbcImages)]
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
}
