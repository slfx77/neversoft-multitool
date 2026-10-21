// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks complete original-ROM admission and ownership without a real-game or native-playback claim.</summary>
public sealed class N64RomAudioSourceInputTests
{
    /// <summary>The default archived session drains short reads before the independent array parser rejects the magic.</summary>
    /// <param name="seekable">Whether the original cursor exposes its remaining extent or requires Shared's disk snapshot.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SessionReadsCompleteOriginalWithoutByteFallback(bool seekable)
    {
        const int length = 65_553;
        using var cursor = new VagConversionTestStream("raw", length, seekable, maximumReadBytes: 13);
        using var source = new WavePassThroughTestSource("original.z64", () => cursor);
        using var session = new N64RomAudioSession(source);
        var expected = Assert.Throws<InvalidDataException>(() =>
            N64RomAudioCatalog.Open(new byte[64], TestContext.Current.CancellationToken));

        var actual = Assert.Throws<InvalidDataException>(() =>
            session.Enumerate(TestContext.Current.CancellationToken));

        Assert.Equal(expected.Message, actual.Message);
        Assert.Equal(length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A positioned source contributes only its original remaining range and closes before malformed-ROM rejection.</summary>
    [Fact]
    public void PositionedSourceReadsOnlyItsRemainingExtent()
    {
        using var cursor = new VagConversionTestStream("raw", 96, maximumReadBytes: 3) { Position = 32 };
        using var source = new WavePassThroughTestSource("positioned.z64", () => cursor);

        Assert.Throws<InvalidDataException>(() => N64RomAudioCatalog.Open(source, TestContext.Current.CancellationToken));

        Assert.Equal(64, cursor.BytesRead);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A failure in the final source read remains primary even though the initial bytes already contain invalid magic.</summary>
    /// <param name="seekable">Selects borrowed-range reading or forward-only capture.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LastReadFailurePrecedesMalformedRomParsing(bool seekable)
    {
        var expected = new IOException("Original ROM tail failed.");
        var reads = 0;
        using var cursor = new VagConversionTestStream("raw", 64, seekable, maximumReadBytes: 8)
        {
            AfterRead = () =>
            {
                if (++reads == 8)
                {
                    throw expected;
                }
            }
        };
        using var source = new WavePassThroughTestSource("tail.z64", () => cursor);

        var actual = Assert.Throws<IOException>(() => N64RomAudioCatalog.Open(source, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(64, cursor.BytesRead);
        Assert.True(cursor.Closed);
        Assert.Null(AudioSourceInput.GetRetirement(actual));
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>An original source cancellation keeps its exact exception and token through input cleanup.</summary>
    /// <param name="seekable">Selects borrowed-range reading or forward-only capture.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OriginalReadCancellationRetainsItsIdentity(bool seekable)
    {
        var canceled = new CancellationToken(canceled: true);
        var expected = new OperationCanceledException("Original source canceled.", canceled);
        using var cursor = new VagConversionTestStream("raw", 64, seekable, maximumReadBytes: 8)
        {
            AfterRead = () => throw expected
        };
        using var source = new WavePassThroughTestSource("canceled-read.z64", () => cursor);

        var actual = Assert.Throws<OperationCanceledException>(() =>
            N64RomAudioCatalog.Open(source, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(canceled, actual.CancellationToken);
        Assert.Equal(8, cursor.BytesRead);
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A failed close blocks parser admission and retains the single completed array until explicit cleanup succeeds.</summary>
    /// <returns>Completion after the initial close, one failed retry, successful retry and idempotent retirement.</returns>
    [Fact]
    public async Task FailedCursorClosePrecedesParserAndRetiresExplicitly()
    {
        var expected = new IOException("Original ROM close failed.");
        using var cursor = new VagConversionTestStream("raw", 64, maximumReadBytes: 8)
        {
            CloseFailure = expected,
            CloseFailuresRemaining = 2
        };
        using var source = new WavePassThroughTestSource("close.z64", () => cursor);

        var actual = Assert.Throws<IOException>(() => N64RomAudioCatalog.Open(source, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.False(cursor.Closed);
        var captured = Assert.IsType<byte[]>(actual.Data["AudioSourceInput.OperationResult"]);
        Assert.Equal(64, captured.Length);
        Assert.Equal(new byte[] { 0x0C, 0, 0x21, 0x21, 0x21, 0x21, 0x21, 0x21,
            0x21, 0x21, 0x21, 0x21, 0x21, 0x21, 0x21, 0x21 }, captured[..16]);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        Assert.Same(expected, await Assert.ThrowsAsync<IOException>(async () => await retirement.DisposeAsync()));
        Assert.False(cursor.Closed);
        await retirement.DisposeAsync();
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>The original tail failure remains primary when the same cursor also fails its first close.</summary>
    /// <returns>Completion after explicitly retiring the retained original cursor.</returns>
    [Fact]
    public async Task OriginalReadFailureRetainsIndependentCloseFailure()
    {
        var original = new IOException("Original read failed.");
        var cleanup = new IOException("Original close also failed.");
        using var cursor = new VagConversionTestStream("raw", 64, maximumReadBytes: 8)
        {
            AfterRead = () => throw original,
            CloseFailure = cleanup,
            CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("read-and-close.z64", () => cursor);

        var actual = Assert.Throws<IOException>(() => N64RomAudioCatalog.Open(source, TestContext.Current.CancellationToken));

        Assert.Same(original, actual);
        Assert.Same(cleanup, actual.Data["AudioSourceInput.InputCleanupFailure"]);
        Assert.False(cursor.Closed);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>The managed-array ceiling rejects a known oversized ROM before any body bytes or array can be allocated.</summary>
    [Fact]
    public void KnownOversizedExtentRejectsBeforeBodyReads()
    {
        using var cursor = new VagConversionTestStream("raw", Array.MaxLength + 1L) { ReadableLimit = 0 };
        using var source = new WavePassThroughTestSource("oversized.z64", () => cursor);

        var actual = Assert.Throws<IOException>(() => N64RomAudioCatalog.Open(source, TestContext.Current.CancellationToken));

        Assert.Equal($"The audio source exceeds its {Array.MaxLength}-byte input limit.", actual.Message);
        Assert.Equal(0, cursor.BytesRead);
        Assert.Equal(0, cursor.MaximumRequestedBytes);
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Both source entry points observe pre-cancellation before opening or materializing the ROM.</summary>
    [Fact]
    public void PreCanceledSourceAndSessionDoNotOpenInput()
    {
        var canceled = new CancellationToken(canceled: true);
        using var source = new WavePassThroughTestSource("unopened.z64", () =>
            throw new InvalidOperationException("Canceled request opened its ROM."));
        using var session = new N64RomAudioSession(source);

        Assert.Equal(canceled, Assert.Throws<OperationCanceledException>(() => N64RomAudioCatalog.Open(source, canceled)).CancellationToken);
        Assert.Equal(canceled, Assert.Throws<OperationCanceledException>(() => session.Enumerate(canceled)).CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Known-length streamed admission allocates one required ROM array rather than a second ROM-sized copy.</summary>
    [Fact]
    public void StreamedSourceDoesNotAllocateASecondRomSizedArray()
    {
        using (var warmCursor = new VagConversionTestStream("raw", 64))
        using (var warmSource = new WavePassThroughTestSource("warm.z64", () => warmCursor))
        {
            Assert.Throws<InvalidDataException>(() => N64RomAudioCatalog.Open(warmSource, TestContext.Current.CancellationToken));
        }
        const int length = 4 * 1024 * 1024;
        using var cursor = new VagConversionTestStream("raw", length, maximumReadBytes: 64 * 1024);
        using var source = new WavePassThroughTestSource("one-array.z64", () => cursor);
        var token = TestContext.Current.CancellationToken;
        var before = GC.GetAllocatedBytesForCurrentThread();

        var failure = Record.Exception(() => N64RomAudioCatalog.Open(source, token));

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsType<InvalidDataException>(failure);
        Assert.InRange(allocated, length, length + 256L * 1024);
        Assert.Equal(length, cursor.BytesRead);
        Assert.Equal(64 * 1024, cursor.MaximumRequestedBytes);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }
}
