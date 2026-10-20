using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks original encoded DSP staging and pre-player validation through the actual retained preparation owner.</summary>
public sealed class DspPlaybackPreparationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ForwardOnlyShortReadsKeepOriginalEncodedBytesAndBorrowSourceLifetime()
    {
        var bytes = DspAudioSourceTests.BuildData();
        using var input = new DspAudioSourceTests.ObservedStream(bytes) { ExposeSeek = false, MaximumRead = 3 };
        using var source = new WavePassThroughTestSource("nested/fallwater", () => input);
        await using var prepared = await DspPlaybackPreparation.TryPrepareAsync(source, source.EntryName,
            bytes.LongLength, Token);

        Assert.NotNull(prepared);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.True(input.Closed);
        Assert.Equal(bytes.Length, input.BytesRead);
        Assert.Equal(1, input.EofReads);
        Assert.InRange(input.MaximumRequest, 1, 65536);
        Assert.Equal(".bin", Path.GetExtension(prepared.FilePath));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(prepared.FilePath, Token));
        var path = prepared.FilePath;
        await prepared.DisposeAsync();
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task LateMalformedPredictorFailsBeforePreparedFileCanReachNativePlayback()
    {
        var bytes = DspAudioSourceTests.BuildData();
        bytes[112] = 0x80;
        using var input = new DspAudioSourceTests.ObservedStream(bytes) { ExposeSeek = false, MaximumRead = 3 };
        using var source = new WavePassThroughTestSource("fallwater", () => input);

        var failure = await Assert.ThrowsAsync<InvalidDataException>(() => DspPlaybackPreparation.TryPrepareAsync(
            source, source.EntryName, bytes.LongLength, Token));

        Assert.True(input.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(0, source.Reads);
        Assert.False(failure.Data.Contains(AudioPlaybackPreparation.RetirementDataKey));
    }

    [Fact]
    public async Task ChangedNonDspContentReturnsFallbackOnlyAfterCleanRetirement()
    {
        using var input = new DspAudioSourceTests.ObservedStream(new byte[96]) { ExposeSeek = false };
        using var source = new WavePassThroughTestSource("stale.dsp", () => input);

        var prepared = await DspPlaybackPreparation.TryPrepareAsync(source, source.EntryName, 96, Token);

        Assert.Null(prepared);
        Assert.True(input.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
    }

    [Fact]
    public async Task MidCopyCancellationRetainsOriginalTokenAndRetiresOriginalCursor()
    {
        var bytes = DspAudioSourceTests.BuildData();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var input = new DspAudioSourceTests.ObservedStream(bytes)
        {
            ExposeSeek = false,
            MaximumRead = 3,
            AfterRead = cancellation.Cancel
        };
        using var source = new WavePassThroughTestSource("fallwater", () => input);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DspPlaybackPreparation.TryPrepareAsync(
            source, source.EntryName, bytes.LongLength, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.True(input.Closed);
        Assert.False(source.Disposed);
    }

    [Fact]
    public async Task FailedOriginalCloseRetainsPreparedFileUntilExplicitRetry()
    {
        var bytes = DspAudioSourceTests.BuildData();
        var close = new IOException("original DSP cursor cannot close yet");
        using var input = new DspAudioSourceTests.ObservedStream(bytes) { ExposeSeek = false, CloseFailure = close };
        using var source = new WavePassThroughTestSource("fallwater", () => input);

        var failure = await Assert.ThrowsAsync<IOException>(() => DspPlaybackPreparation.TryPrepareAsync(
            source, source.EntryName, bytes.LongLength, Token));

        Assert.Same(close, failure);
        Assert.False(input.Closed);
        Assert.False(source.Disposed);
        var path = Assert.IsType<string>(failure.Data[AudioPlaybackPreparation.PreparedFilePathDataKey]);
        Assert.True(File.Exists(path));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path, Token));
        var retained = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[AudioPlaybackPreparation.RetirementDataKey]);
        input.CloseFailure = null;
        await retained.DisposeAsync();
        Assert.True(input.Closed);
        Assert.False(File.Exists(path));
        Assert.False(source.Disposed);
    }

    [Fact]
    public async Task PreCanceledPreparationDoesNotOpenOriginalSource()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        // Pre-cancel synchronously so admission observes cancellation before any source open.
        cancellation.Cancel();
        using var source = new WavePassThroughTestSource("fallwater", () => throw new InvalidOperationException("unexpected open"));

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DspPlaybackPreparation.TryPrepareAsync(
            source, source.EntryName, 120, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }
}
