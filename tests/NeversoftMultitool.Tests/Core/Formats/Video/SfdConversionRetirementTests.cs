// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks exact failed-process ownership through MP4 publication and original-source staging.</summary>
public sealed class SfdConversionRetirementTests
{
    /// <summary>A failed encoder retains its OMA and partial MP4 through cancellation and retry without replacing the destination.</summary>
    /// <param name="byteInput">True supplies borrowed bytes; false supplies the original physical path.</param>
    /// <param name="cancel">Whether the original failure is requested cancellation rather than an I/O error.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ProcessFailureRetainsGeneratedAudioAndOutput(bool byteInput, bool cancel)
    {
        using var directory = new VideoConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var input = PsmfTestBuilder.Create(2, 568, true);
        var inputPath = Path.Combine(directory.Path, "original.pmf");
        var destination = Path.Combine(directory.Path, "original.mp4");
        byte[] previous = [7, 8, 9];
        await File.WriteAllBytesAsync(inputPath, input, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(destination, previous, TestContext.Current.CancellationToken);
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCleanup = new IOException("The encoder is still draining.");
        Exception expected = cancel ? new OperationCanceledException(cancellation.Token) : new IOException("Encoder failed.");
        string? audio = null;
        string? stage = null;
        var upstream = new AudioConversionRetirementTestOwner(() =>
        {
            Assert.NotNull(audio);
            Assert.NotNull(stage);
            Assert.True(File.Exists(audio));
            Assert.True(File.Exists(stage));
            Assert.Equal(previous, File.ReadAllBytes(destination));
        }, drain.Task, firstCleanup);
        expected.Data[StreamingMediaProcess.RetirementDataKey] = upstream;
        SfdConverter.FfmpegRunner runner = (_, arguments, output, _, _, _, _) =>
        {
            audio = Assert.Single(arguments, value => value.EndsWith(".oma", StringComparison.Ordinal));
            stage = output;
            File.WriteAllBytes(output, [1, 2]);
            if (cancel)
            {
                cancellation.Cancel();
            }
            throw expected;
        };
        try
        {
            var actual = Assert.ThrowsAny<Exception>(() =>
            {
                if (byteInput)
                {
                    SfdConverter.ConvertToMp4(input, "original", directory.Path, () => "fixture-encoder",
                        _ => null, runner, cancellationToken: cancellation.Token);
                }
                else
                {
                    SfdConverter.ConvertToMp4(inputPath, directory.Path, () => "fixture-encoder",
                        _ => null, runner, cancellationToken: cancellation.Token);
                }
            });
            Assert.Same(expected, actual);
            if (actual is OperationCanceledException canceled)
            {
                Assert.Equal(cancellation.Token, canceled.CancellationToken);
            }
            Assert.Equal(stage, actual.Data["SfdConverter.StagedOutputPath"]);
            Assert.Equal(audio, actual.Data["SfdConverter.PreparedAudioPath"]);
            await ConfirmRetryAsync(actual, upstream, firstCleanup, drain,
                () => Assert.True(File.Exists(stage)),
                () =>
                {
                    Assert.False(File.Exists(stage));
                    Assert.False(File.Exists(audio));
                });
            Assert.Equal(input, await File.ReadAllBytesAsync(inputPath, TestContext.Current.CancellationToken));
            Assert.Equal(previous, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        }
        finally
        {
            await RetireFinallyAsync(expected, drain);
        }
    }

    /// <summary>An independently captured encoded source survives a marked converter failure until the upstream process retires.</summary>
    [Fact]
    public async Task EncodedInputWaitsBehindFailedProcessBeforePrivateFileDeletion()
    {
        using var directory = new VideoConversionTestDirectory();
        using var cursor = new EncodedVideoTestCursor([1, 2, 3, 4]);
        using var source = new EncodedVideoTestSource(cursor, "original.sfd");
        string? privatePath = null;
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCleanup = new IOException("The encoded input is still borrowed.");
        var expected = new IOException("Conversion failed with unfinished retirement.");
        var upstream = new AudioConversionRetirementTestOwner(() =>
        {
            Assert.True(File.Exists(privatePath));
            Assert.Equal(1, cursor.DisposalAttempts);
            Assert.Equal(0, source.Disposals);
        }, drain.Task, firstCleanup);
        expected.Data[StreamingMediaProcess.RetirementDataKey] = upstream;
        try
        {
            var actual = await Assert.ThrowsAsync<IOException>(() => VideoConversionOperation.ConvertEncodedSourceAsync(
                source, source.EntryName, directory.Path, convert: (path, _, _, _, _) =>
                {
                    privatePath = path;
                    Assert.Equal(1, cursor.DisposalAttempts);
                    throw expected;
                }, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Same(expected, actual);
            Assert.Equal(privatePath, actual.Data[VideoConversionOperation.PreparedInputPathDataKey]);
            await ConfirmRetryAsync(actual, upstream, firstCleanup, drain,
                () => Assert.True(File.Exists(privatePath)),
                () => Assert.False(File.Exists(privatePath)));
            Assert.Equal(1, source.Opens);
            Assert.Equal(0, source.ArrayReads);
            Assert.Equal(0, source.Disposals);
        }
        finally
        {
            await RetireFinallyAsync(expected, drain);
        }
    }

    /// <summary>The filename-preserving fallback retains its private directory and original cursor behind the failed process.</summary>
    [Fact]
    public async Task FilenamePreservingStageAndCursorRetireAfterProcess()
    {
        using var directory = new VideoConversionTestDirectory();
        using var cursor = new EncodedVideoTestCursor([1, 2, 3, 4]);
        using var source = new EncodedVideoTestSource(cursor, "folder/original.pmf");
        string? privatePath = null;
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCleanup = new IOException("The named input is still borrowed.");
        var expected = new IOException("Named conversion failed.");
        var upstream = new AudioConversionRetirementTestOwner(() =>
        {
            Assert.True(File.Exists(privatePath));
            Assert.Equal(0, cursor.DisposalAttempts);
            Assert.Equal(0, source.Disposals);
        }, drain.Task, firstCleanup);
        expected.Data[StreamingMediaProcess.RetirementDataKey] = upstream;
        try
        {
            var actual = Assert.Throws<IOException>(() => VideoConversionOperation.ConvertFromSource(source,
                source.EntryName, directory.Path, null, null, (path, _, _, _, _) =>
                {
                    privatePath = path;
                    Assert.Equal("original.pmf", Path.GetFileName(path));
                    throw expected;
                }, TestContext.Current.CancellationToken));
            Assert.Same(expected, actual);
            Assert.Equal(privatePath, actual.Data[VideoConversionOperation.PreparedInputPathDataKey]);
            await ConfirmRetryAsync(actual, upstream, firstCleanup, drain,
                () => Assert.Equal(0, cursor.DisposalAttempts),
                () =>
                {
                    Assert.False(File.Exists(privatePath));
                    Assert.False(Directory.Exists(Path.GetDirectoryName(privatePath)));
                    Assert.Equal(1, cursor.DisposalAttempts);
                });
            Assert.Equal(0, source.Disposals);
            Assert.Equal(0, source.ArrayReads);
        }
        finally
        {
            await RetireFinallyAsync(expected, drain);
        }
    }

    /// <summary>Proves both failed cleanup and a blocked retry retain later prerequisites before releasing them exactly once.</summary>
    /// <param name="failure">The original marked operation failure.</param>
    /// <param name="upstream">The independently controlled failed process prerequisite.</param>
    /// <param name="cleanup">The first exact cleanup failure.</param>
    /// <param name="drain">The gate allowing the process to finish.</param>
    /// <param name="assertRetained">Checks later input/output prerequisites before successful process retirement.</param>
    /// <param name="assertReleased">Checks their eventual release.</param>
    /// <returns>Completion after ordered retry and idempotent repeated disposal.</returns>
    private static async Task ConfirmRetryAsync(Exception failure, AudioConversionRetirementTestOwner upstream,
        IOException cleanup, TaskCompletionSource drain, Action assertRetained, Action assertReleased)
    {
        var owner = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.Equal(0, upstream.Attempts);
        assertRetained();
        Assert.Same(cleanup, await Assert.ThrowsAsync<IOException>(() => RetireOwnerAsync(owner)));
        assertRetained();
        var retry = RetireOwnerAsync(owner);
        Assert.False(retry.IsCompleted);
        assertRetained();
        drain.TrySetResult();
        await retry.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        assertReleased();
        await RetireOwnerAsync(owner);
        Assert.Equal(2, upstream.Attempts);
        Assert.Equal(1, upstream.Completions);
    }

    /// <summary>Unblocks only the fixture's retained owner on assertion failure and cleans its exact generated inputs.</summary>
    /// <param name="failure">The marked fixture failure retaining the ordered owner.</param>
    /// <param name="drain">The fixture's independent completion gate.</param>
    /// <returns>Completion after the owner retires; no new process is started.</returns>
    private static async Task RetireFinallyAsync(Exception failure, TaskCompletionSource drain)
    {
        drain.TrySetResult();
        if (failure.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable owner)
        {
            try
            {
                await RetireOwnerAsync(owner).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
            }
            catch (IOException)
            {
                // Each fixture can reject its first cleanup; one bounded retry releases its exact retained files.
                await RetireOwnerAsync(owner).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
            }
        }
    }

    /// <summary>Consumes one fresh disposal ValueTask for a deliberate failed-owner retry or idempotent repeat.</summary>
    /// <param name="owner">The same retained owner, which creates a new operation for each cleanup attempt.</param>
    /// <returns>The task observing only this fresh retirement attempt and its original failure.</returns>
    private static async Task RetireOwnerAsync(IAsyncDisposable owner) => await owner.DisposeAsync();
}
