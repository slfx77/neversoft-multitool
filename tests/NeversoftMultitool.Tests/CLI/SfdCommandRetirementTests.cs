// SPDX-License-Identifier: 0BSD

using System.CommandLine;
using System.CommandLine.Invocation;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks failed encoder retirement at the actual SFD command boundary before reporting or another input.</summary>
public sealed class SfdCommandRetirementTests
{
    private static readonly byte[] FirstInput = [1, 2];
    private static readonly byte[] SecondInput = [3, 4];
    private static readonly byte[] PreviousOutput = [7, 8];

    /// <summary>A first marked conversion failure keeps its exact exception/token, retires once and never admits another file.</summary>
    /// <param name="cancel">Whether the first conversion failure carries requested caller cancellation.</param>
    /// <param name="failCleanup">Whether CLI retirement initially fails and requires a later explicit retry.</param>
    /// <returns>Completion after original files and destination are checked and any pending owner is explicitly retired.</returns>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ExecutePreservesOriginalFailureAndStopsLaterAdmission(bool cancel, bool failCleanup)
    {
        using var directory = new AudioConversionTestDirectory();
        var (input, output) = await PrepareInputsAsync(directory);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var cleanup = new IOException("The command's encoder is still retiring.");
        var order = new List<string>();
        var owner = new AudioCommandRetirementTestOwner(order,
            failCleanup ? Task.FromException(cleanup) : Task.CompletedTask);
        Exception expected = cancel ? new OperationCanceledException(cancellation.Token) : new IOException("Encoding failed.");
        expected.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        var calls = 0;
        try
        {
            var actual = Assert.ThrowsAny<Exception>(() => SfdCommand.Execute(input, output, true,
                (_, _, token) =>
                {
                    calls++;
                    Assert.Equal(cancellation.Token, token);
                    if (cancel)
                    {
                        cancellation.Cancel();
                    }
                    throw expected;
                }, cancellation.Token));

            Assert.Same(expected, actual);
            if (actual is OperationCanceledException canceled)
            {
                Assert.Equal(cancellation.Token, canceled.CancellationToken);
            }
            Assert.Equal(1, calls);
            Assert.Equal(1, owner.Attempts);
            Assert.Equal(failCleanup ? 0 : 1, owner.SuccessfulDisposals);
            if (failCleanup)
            {
                Assert.Same(cleanup, actual.Data[SfdCommand.RetirementCleanupDataKey]);
                var pending = Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data[SfdCommand.PendingRetirementDataKey]);
                Assert.Same(pending, VideoConversionOperation.GetRetirement(actual));
                await RetireAsync(pending);
                Assert.Equal(2, owner.Attempts);
                Assert.Equal(1, owner.SuccessfulDisposals);
                Assert.Same(cleanup, actual.Data[SfdCommand.RetirementCleanupDataKey]);
            }
            else
            {
                Assert.Null(actual.Data[SfdCommand.PendingRetirementDataKey]);
                Assert.Null(actual.Data[SfdCommand.RetirementCleanupDataKey]);
            }
            Assert.Equal(1, calls);
            await AssertOriginalFilesAsync(input, output);
        }
        finally
        {
            if (VideoConversionOperation.GetRetirement(expected) is { } pending)
            {
                await RetireAsync(pending);
            }
        }
    }

    /// <summary>The actual command cannot propagate its first conversion error while ordered process retirement remains held.</summary>
    /// <returns>Completion after the held owner is released and the same original error is reported.</returns>
    [Fact]
    public async Task ExecuteWaitsForRetirementBeforeItsFailureEscapes()
    {
        using var directory = new AudioConversionTestDirectory();
        var (input, output) = await PrepareInputsAsync(directory);
        var order = new List<string>();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = new AudioCommandRetirementTestOwner(order, completion.Task);
        var expected = new IOException("The encoder has not drained.");
        expected.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        var calls = 0;
        var reported = Task.Run(() =>
        {
            var actual = Assert.Throws<IOException>(() => SfdCommand.Execute(input, output, true,
                (_, _, _) =>
                {
                    calls++;
                    throw expected;
                }, TestContext.Current.CancellationToken));
            Assert.Same(expected, actual);
            order.Add("reported");
        }, CancellationToken.None);
        try
        {
            await owner.Started.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(reported.IsCompleted);
            Assert.Equal(1, calls);
            Assert.Equal("retire", Assert.Single(order));
            Assert.Equal(0, owner.SuccessfulDisposals);
        }
        finally
        {
            completion.TrySetResult();
            await reported.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
        Assert.Equal(1, calls);
        Assert.Equal(1, owner.SuccessfulDisposals);
        Assert.Equal(2, order.Count);
        Assert.Equal("reported", order[1]);
        await AssertOriginalFilesAsync(input, output);
    }

    /// <summary>The actual verbose completed-item probe retains its exact failed owner and independent cleanup diagnostics.</summary>
    /// <returns>Completion after a later explicit retry retires the original probe failure's owner.</returns>
    /// <remarks>The metadata adapter is injected; no actual FFprobe process or codec-fidelity coverage is claimed.</remarks>
    [Fact]
    public async Task VerboseProbeFailureRetainsOriginalOwnerAndCleanupDiagnostics()
    {
        using var directory = new AudioConversionTestDirectory();
        var (input, output) = await PrepareInputsAsync(directory);
        var cleanup = new IOException("The reporting probe did not retire.");
        var previousCleanup = new IOException("An earlier independent cleanup failed.");
        var order = new List<string>();
        var owner = new AudioCommandRetirementTestOwner(order, Task.FromException(cleanup));
        var expected = new IOException("The completed-item observer failed.");
        expected.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        expected.Data[SfdCommand.RetirementCleanupDataKey] = previousCleanup;
        var calls = 0;
        var probes = 0;
        var command = SfdCommand.Create((_, _, _) =>
            {
                calls++;
                return new SfdConvertResult { Success = true };
            }, (_, _) =>
            {
                probes++;
                throw expected;
            });
        try
        {
            var parsed = command.Parse([input, "-o", output, "-v"]);
            Assert.Empty(parsed.Errors);
            var actual = await Assert.ThrowsAsync<IOException>(() => parsed.InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = false }, TestContext.Current.CancellationToken));
            Assert.Same(expected, actual);
            Assert.Equal(1, calls);
            Assert.Equal(1, probes);
            Assert.Equal(1, owner.Attempts);
            var failures = Assert.IsType<AggregateException>(actual.Data[SfdCommand.RetirementCleanupDataKey]);
            Assert.Collection(failures.InnerExceptions,
                failure => Assert.Same(previousCleanup, failure), failure => Assert.Same(cleanup, failure));
            var pending = Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data[SfdCommand.PendingRetirementDataKey]);
            Assert.Same(pending, VideoConversionOperation.GetRetirement(actual));
            await RetireAsync(pending);
            Assert.Equal(2, owner.Attempts);
            Assert.Equal(1, owner.SuccessfulDisposals);
            Assert.Equal(1, calls);
            Assert.Equal(1, probes);
            await AssertOriginalFilesAsync(input, output);
        }
        finally
        {
            if (VideoConversionOperation.GetRetirement(expected) is { } pending)
            {
                await RetireAsync(pending);
            }
        }
    }

    /// <summary>A reused command retains failed cleanup across default exception reporting and fences the next invocation.</summary>
    /// <returns>Completion after cancellation rejects admission and a later held cleanup permits the next batch.</returns>
    [Fact]
    public async Task SameCommandKeepsPendingOwnerAcrossNormalizedFailureAndNextInvocation()
    {
        using var directory = new AudioConversionTestDirectory();
        var (input, output) = await PrepareInputsAsync(directory);
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checks = 0;
        var cleanup = new IOException("The previous encoder still owns its inputs.");
        var owner = new AudioConversionRetirementTestOwner(() =>
        {
            if (Interlocked.Increment(ref checks) == 2)
            {
                retryStarted.TrySetResult();
            }
        }, drain.Task, cleanup);
        var expected = new IOException("The first invocation failed.");
        expected.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        var calls = 0;
        var command = SfdCommand.Create((_, _, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw expected;
            }
            return new SfdConvertResult { Success = true };
        }, null);
        Task<int>? nextInvocation = null;
        try
        {
            var firstExit = await command.Parse([input, "-o", output]).InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = true }, TestContext.Current.CancellationToken);
            Assert.NotEqual(0, firstExit);
            Assert.Equal(1, calls);
            Assert.Equal(1, owner.Attempts);
            Assert.Equal(0, owner.Completions);

            using var canceledAdmission = new CancellationTokenSource();
            await canceledAdmission.CancelAsync();
            var canceledParse = command.Parse([input, "-o", output]);
            var action = Assert.IsAssignableFrom<AsynchronousCommandLineAction>(canceledParse.CommandResult.Command.Action);
            var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                action.InvokeAsync(canceledParse, canceledAdmission.Token));
            Assert.Equal(canceledAdmission.Token, canceled.CancellationToken);
            Assert.Equal(1, calls);
            Assert.Equal(1, owner.Attempts);

            nextInvocation = command.Parse([input, "-o", output]).InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = true }, TestContext.Current.CancellationToken);
            await retryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(nextInvocation.IsCompleted);
            Assert.Equal(1, calls);
            Assert.Equal(2, owner.Attempts);
            Assert.Equal(0, owner.Completions);
            drain.TrySetResult();
            Assert.Equal(0, await nextInvocation.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Equal(3, calls);
            Assert.Equal(1, owner.Completions);
            await AssertOriginalFilesAsync(input, output);
        }
        finally
        {
            drain.TrySetResult();
            if (nextInvocation is not null)
            {
                await nextInvocation.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
            }
            if (VideoConversionOperation.GetRetirement(expected) is { } pending)
            {
                try { await RetireAsync(pending); }
                catch (IOException) { await RetireAsync(pending); }
            }
        }
    }

    /// <summary>Creates two independent inputs and a preexisting output without needing FFmpeg or private fixtures.</summary>
    /// <param name="directory">The existing guarded owner of this test's temporary subtree.</param>
    /// <returns>The exact input and output directories passed to the production CLI command.</returns>
    private static async Task<(string Input, string Output)> PrepareInputsAsync(AudioConversionTestDirectory directory)
    {
        var input = Path.Combine(directory.Path, "input");
        var output = Path.Combine(directory.Path, "output");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        await File.WriteAllBytesAsync(Path.Combine(input, "first.sfd"), FirstInput, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(input, "second.sfd"), SecondInput, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(output, "existing.mp4"), PreviousOutput, TestContext.Current.CancellationToken);
        return (input, output);
    }

    /// <summary>Checks the command neither removes original files nor replaces prior successful outputs during failed retirement.</summary>
    /// <param name="input">The exact borrowed source directory.</param>
    /// <param name="output">The destination containing the original output sentinel.</param>
    /// <returns>Completion after all three original byte sequences are checked.</returns>
    private static async Task AssertOriginalFilesAsync(string input, string output)
    {
        Assert.Equal(FirstInput, await File.ReadAllBytesAsync(Path.Combine(input, "first.sfd"), TestContext.Current.CancellationToken));
        Assert.Equal(SecondInput, await File.ReadAllBytesAsync(Path.Combine(input, "second.sfd"), TestContext.Current.CancellationToken));
        Assert.Equal(PreviousOutput, await File.ReadAllBytesAsync(Path.Combine(output, "existing.mp4"), TestContext.Current.CancellationToken));
    }

    /// <summary>Consumes one fresh ValueTask for a deliberate retirement retry without reusing an earlier operation.</summary>
    /// <param name="owner">The existing projected owner of the original failed inputs.</param>
    /// <returns>Completion of only this fresh retry attempt.</returns>
    private static async Task RetireAsync(IAsyncDisposable owner) => await owner.DisposeAsync();
}
