// SPDX-License-Identifier: 0BSD

using System.CommandLine;
using System.CommandLine.Invocation;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks STR command retirement through actual batch/invocation paths without launching a codec.</summary>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class StrCommandRetirementTests
{
    private static readonly byte[] FirstInput = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];
    private static readonly byte[] SecondInput = [16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1];
    private static readonly byte[] PreviousOutput = [7, 8];

    /// <summary>A marked first error or requested cancellation keeps its identity while retirement prevents later file admission.</summary>
    /// <param name="cancel">Whether the original converter failure carries requested caller cancellation.</param>
    /// <returns>Completion after the exact source and prior-output bytes have been checked.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteRetiresOriginalFailureBeforeAnotherInput(bool cancel)
    {
        using var directory = new AudioConversionTestDirectory();
        var (input, output) = await PrepareInputsAsync(directory);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var order = new List<string>();
        var owner = new AudioCommandRetirementTestOwner(order, Task.CompletedTask);
        Exception expected = cancel ? new OperationCanceledException(cancellation.Token) : new IOException("STR conversion failed.");
        expected.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        var calls = 0;
        var actual = Assert.ThrowsAny<Exception>(() => StrCommand.Execute(input, output, false,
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
        Assert.Equal(1, owner.SuccessfulDisposals);
        Assert.Equal("retire", Assert.Single(order));
        Assert.Null(actual.Data[StrCommand.PendingRetirementDataKey]);
        Assert.Null(actual.Data[StrCommand.RetirementCleanupDataKey]);
        await AssertOriginalFilesAsync(input, output);
    }

    /// <summary>The synchronous command cannot report its first failed item while that item's ordered cleanup remains held.</summary>
    /// <returns>Completion after the held owner releases and the same original error escapes.</returns>
    [Fact]
    public async Task ExecuteWaitsForRetirementBeforeReportingFailure()
    {
        using var directory = new AudioConversionTestDirectory();
        var (input, output) = await PrepareInputsAsync(directory);
        var order = new List<string>();
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = new AudioCommandRetirementTestOwner(order, drain.Task);
        var expected = new IOException("STR retirement is still pending.");
        expected.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        var calls = 0;
        var reported = Task.Run(() =>
        {
            var actual = Assert.Throws<IOException>(() => StrCommand.Execute(input, output, false,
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
            drain.TrySetResult();
            await reported.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
        Assert.Equal(1, calls);
        Assert.Equal(1, owner.SuccessfulDisposals);
        Assert.Equal(2, order.Count);
        Assert.Equal("reported", order[1]);
        await AssertOriginalFilesAsync(input, output);
    }

    /// <summary>The same command retains failed cleanup across default error reporting and fences its next invocation before source admission.</summary>
    /// <returns>Completion after canceled admission and a later held cleanup permit the original two-file batch.</returns>
    [Fact]
    public async Task SameCommandRetriesNormalizedFailureBeforeNextInput()
    {
        using var directory = new AudioConversionTestDirectory();
        var (input, output) = await PrepareInputsAsync(directory);
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checks = 0;
        var cleanup = new IOException("The old STR encoder is still retiring.");
        var owner = new AudioConversionRetirementTestOwner(() =>
        {
            if (Interlocked.Increment(ref checks) == 2)
            {
                retryStarted.TrySetResult();
            }
        }, drain.Task, cleanup);
        var expected = new IOException("The first STR invocation failed.");
        expected.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        var calls = 0;
        var command = StrCommand.Create((_, _, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw expected;
            }
            return new SfdConvertResult { Success = true };
        });
        Task<int>? nextInvocation = null;
        try
        {
            var firstExit = await command.Parse([input, "-o", output]).InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = true }, TestContext.Current.CancellationToken);
            Assert.NotEqual(0, firstExit);
            Assert.Equal(1, calls);
            Assert.Equal(1, owner.Attempts);
            Assert.Equal(0, owner.Completions);
            Assert.Same(cleanup, expected.Data[StrCommand.RetirementCleanupDataKey]);
            var pending = Assert.IsAssignableFrom<IAsyncDisposable>(expected.Data[StrCommand.PendingRetirementDataKey]);
            Assert.Same(pending, VideoConversionOperation.GetRetirement(expected));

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
                try
                {
                    await RetireAsync(pending);
                }
                catch (IOException)
                {
                    await RetireAsync(pending);
                }
            }
        }
    }

    /// <summary>Creates two minimally eligible STR command inputs and a prior destination under an existing guarded test directory.</summary>
    /// <param name="directory">The caller-owned existing temporary directory fixture.</param>
    /// <returns>The exact source and output directories used by the actual command.</returns>
    private static async Task<(string Input, string Output)> PrepareInputsAsync(AudioConversionTestDirectory directory)
    {
        var input = Path.Combine(directory.Path, "input");
        var output = Path.Combine(directory.Path, "output");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        await File.WriteAllBytesAsync(Path.Combine(input, "first.str"), FirstInput, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(input, "second.str"), SecondInput, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(output, "existing.mp4"), PreviousOutput, TestContext.Current.CancellationToken);
        return (input, output);
    }

    /// <summary>Checks original inputs and a prior successful output survive operation and retirement failures unchanged.</summary>
    /// <param name="input">The borrowed input directory containing both independent original byte sequences.</param>
    /// <param name="output">The output directory holding the original destination sentinel.</param>
    /// <returns>Completion after all three exact byte sequences are checked.</returns>
    private static async Task AssertOriginalFilesAsync(string input, string output)
    {
        Assert.Equal(FirstInput, await File.ReadAllBytesAsync(Path.Combine(input, "first.str"), TestContext.Current.CancellationToken));
        Assert.Equal(SecondInput, await File.ReadAllBytesAsync(Path.Combine(input, "second.str"), TestContext.Current.CancellationToken));
        Assert.Equal(PreviousOutput, await File.ReadAllBytesAsync(Path.Combine(output, "existing.mp4"), TestContext.Current.CancellationToken));
    }

    /// <summary>Consumes one fresh disposal ValueTask when explicitly retrying a retained owner.</summary>
    /// <param name="owner">The exact existing projected owner of the failed process prerequisites.</param>
    /// <returns>The task observing only this new retirement attempt.</returns>
    private static async Task RetireAsync(IAsyncDisposable owner) => await owner.DisposeAsync();
}
