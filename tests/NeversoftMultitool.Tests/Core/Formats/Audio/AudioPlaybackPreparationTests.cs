using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Exercises the actual portable staging boundary without native playback or codec assumptions.</summary>
public sealed class AudioPlaybackPreparationTests
{
    /// <summary>Admission uses detected format labels, never a misleading game-container filename.</summary>
    [Fact]
    public void CandidateLabelsKeepOrdinaryStreamsSeparateFromGameAndSynthesizedAudio()
    {
        foreach (var format in new[] { "WAV", "WMA", "MP3", "AMR", "OGG", "AT3" })
        {
            Assert.True(AudioPlaybackPreparation.IsNativeCandidate(format));
        }
        foreach (var format in new[] { "VID", "PS3 MP3", "MIDI", "SMAF", "FSB3", "N64 ROM", "VAB", ".ogg", "Unknown" })
        {
            Assert.False(AudioPlaybackPreparation.IsNativeCandidate(format));
        }
    }

    /// <summary>Short nonseekable reads preserve encoded bytes and duplicate names receive independent storage.</summary>
    [Fact]
    public async Task PreparationStreamsExactBytesAndRetiresEachCursorBeforeReturning()
    {
        const int length = 196623;
        using var firstStream = new AudioPlaybackTestStream(length);
        using var secondStream = new AudioPlaybackTestStream(31);
        var firstSource = new AudioPlaybackTestSource(firstStream);
        await using var first = await AudioPlaybackPreparation.PrepareAsync(firstSource, "music/duplicate.wav", length,
            TestContext.Current.CancellationToken);
        await using var second = await AudioPlaybackPreparation.PrepareAsync(new AudioPlaybackTestSource(secondStream),
            "duplicate.wav", 31, TestContext.Current.CancellationToken);
        Assert.Equal(1, firstSource.OpenCount);
        Assert.True(firstStream.IsDisposed);
        Assert.True(secondStream.IsDisposed);
        Assert.Equal(length, firstStream.BytesRead);
        Assert.InRange(firstStream.MaximumRequest, 1, 65536);
        Assert.NotEqual(first.FilePath, second.FilePath);
        Assert.Equal(".wav", Path.GetExtension(first.FilePath));
        var expected = Enumerable.Range(0, length).Select(static index => (byte)(index % 251)).ToArray();
        Assert.Equal(expected, await File.ReadAllBytesAsync(first.FilePath, TestContext.Current.CancellationToken));
        await first.DisposeAsync();
        Assert.False(File.Exists(first.FilePath));
        Assert.True(File.Exists(second.FilePath));
    }

    /// <summary>Cancellation prevents opening an already-obsolete input and retires a partially consumed cursor.</summary>
    [Fact]
    public async Task CancellationBeforeAndDuringStagingDoesNotTransferAFile()
    {
        using var preCanceled = new CancellationTokenSource();
        await preCanceled.CancelAsync();
        using var unopenedStream = new AudioPlaybackTestStream(100);
        var unopened = new AudioPlaybackTestSource(unopenedStream);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AudioPlaybackPreparation.PrepareAsync(unopened, "first.mp3", 100, preCanceled.Token));
        Assert.Equal(0, unopened.OpenCount);
        Assert.False(unopenedStream.IsDisposed);

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var partial = new AudioPlaybackTestStream(int.MaxValue) { AfterRead = cancellation.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AudioPlaybackPreparation.PrepareAsync(
            new AudioPlaybackTestSource(partial), "second.mp3", int.MaxValue, cancellation.Token));
        Assert.InRange(partial.BytesRead, 1, 8191);
        Assert.True(partial.IsDisposed);
    }

    /// <summary>Declared lengths are checked against actual EOF even when the input has no Length property.</summary>
    /// <param name="expectedLength">A size shorter or longer than the actual encoded stream.</param>
    [Theory]
    [InlineData(99)]
    [InlineData(101)]
    public async Task SizeMismatchRetiresTheCursorWithoutReturningPartialOutput(int expectedLength)
    {
        using var input = new AudioPlaybackTestStream(100);
        var failure = await Record.ExceptionAsync(() => AudioPlaybackPreparation.PrepareAsync(
            new AudioPlaybackTestSource(input), "mismatch.wma", expectedLength, TestContext.Current.CancellationToken));
        Assert.NotNull(failure);
        if (expectedLength < 100)
        {
            Assert.IsType<InvalidDataException>(failure);
        }
        else
        {
            Assert.IsType<EndOfStreamException>(failure);
        }
        Assert.True(input.IsDisposed);
        Assert.False(failure.Data.Contains(AudioPlaybackPreparation.RetirementDataKey));
    }

    /// <summary>A failed cursor release retains the complete file and blocks source-lease retirement until explicit retry.</summary>
    [Fact]
    public async Task FailedRetirementKeepsThePreparedFileAndDependentLeaseReachable()
    {
        using var input = new AudioPlaybackTestStream(100) { DisposeFailures = 2 };
        var failure = await Assert.ThrowsAsync<IOException>(() => AudioPlaybackPreparation.PrepareAsync(
            new AudioPlaybackTestSource(input), "retained.ogg", 100, TestContext.Current.CancellationToken));
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[AudioPlaybackPreparation.RetirementDataKey]);
        var path = Assert.IsType<string>(failure.Data[AudioPlaybackPreparation.PreparedFilePathDataKey]);
        using var sourceLease = new AudioPlaybackTestStream(0);
        await using var owner = new MediaInputOwner(retirement, sourceLease);
        Assert.Equal(1, input.DisposeAttempts);
        Assert.True(File.Exists(path));
        await Assert.ThrowsAsync<IOException>(async () => await owner.DisposeAsync());
        Assert.True(File.Exists(path));
        Assert.False(sourceLease.IsDisposed);
        await owner.DisposeAsync();
        Assert.True(input.IsDisposed);
        Assert.True(sourceLease.IsDisposed);
        Assert.False(File.Exists(path));
    }

    /// <summary>A cleanup failure stays secondary to the original size error and exposes a retryable cursor owner.</summary>
    [Fact]
    public async Task StagingFailureRemainsPrimaryWhenCursorCleanupAlsoFails()
    {
        using var input = new AudioPlaybackTestStream(100) { DisposeFailures = 1 };
        var failure = await Assert.ThrowsAsync<EndOfStreamException>(() => AudioPlaybackPreparation.PrepareAsync(
            new AudioPlaybackTestSource(input), "short.at3", 101, TestContext.Current.CancellationToken));
        Assert.IsType<IOException>(failure.Data[AudioPlaybackPreparation.CleanupFailureDataKey]);
        Assert.False(input.IsDisposed);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[AudioPlaybackPreparation.RetirementDataKey]);
        await retirement.DisposeAsync();
        Assert.True(input.IsDisposed);
    }
}
