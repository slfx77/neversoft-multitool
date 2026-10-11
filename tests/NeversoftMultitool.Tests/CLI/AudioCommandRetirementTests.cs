using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks the CLI's production retirement boundary before ordinary reporting or further batch admission.</summary>
public sealed class AudioCommandRetirementTests
{
    /// <summary>A marked mobile-style I/O failure cannot reach ordinary reporting while its process owner is pending.</summary>
    [Fact]
    public async Task MarkedIoFailureWaitsForRetirementBeforeReporting()
    {
        var order = new List<string>();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = new AudioCommandRetirementTestOwner(order, completion.Task);
        var failure = new IOException("Mobile audio decoder failed.");
        failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        var reported = Task.Run(() =>
        {
            var actual = Assert.Throws<IOException>(() => AudioCommand.ExecuteWithInputRetirement<int>(() => throw failure));
            Assert.Same(failure, actual);
            Assert.Null(actual.Data[AudioCommand.PendingRetirementDataKey]);
            order.Add("reported");
            return new AudioConvertResult { ErrorMessage = actual.Message };
        }, TestContext.Current.CancellationToken);
        try
        {
            await owner.Started.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(reported.IsCompleted);
            Assert.Single(order);
            Assert.Equal("retire", order[0]);
            Assert.Equal(0, owner.SuccessfulDisposals);
        }
        finally
        {
            completion.TrySetResult();
            await reported.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        var result = await reported.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(failure.Message, result.ErrorMessage);
        Assert.False(result.Success);
        Assert.Equal(2, order.Count);
        Assert.Equal("reported", order[1]);
        Assert.Equal(1, owner.SuccessfulDisposals);
    }

    /// <summary>Marked cancellation retires the owner before propagating the same exception and caller token.</summary>
    [Fact]
    public async Task MarkedCancellationPreservesOriginalExceptionAndTokenAfterRetirement()
    {
        var order = new List<string>();
        var owner = new AudioCommandRetirementTestOwner(order);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var failure = new OperationCanceledException(cancellation.Token);
        failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;

        var actual = Assert.Throws<OperationCanceledException>(() =>
            AudioCommand.ExecuteWithInputRetirement<int>(() => throw failure));

        Assert.Same(failure, actual);
        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Null(actual.Data[AudioCommand.PendingRetirementDataKey]);
        Assert.Equal(1, owner.SuccessfulDisposals);
        Assert.Equal("retire", Assert.Single(order));
    }

    /// <summary>A failed explicit retry preserves the primary failure and blocks observers and the next shared batch input.</summary>
    [Fact]
    public async Task FailedRetirementStopsBatchAndRetainsOwnerForLaterSuccess()
    {
        var order = new List<string>();
        var cleanup = new IOException("Process retirement is still pending.");
        var owner = new AudioCommandRetirementTestOwner(order, Task.FromException(cleanup));
        var failure = new IOException("Mobile audio decoding failed.");
        failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        var admitted = new List<string>();
        var completed = 0;
        var handler = new AudioCommandConversionOperation((request, _) =>
        {
            admitted.Add(request.InputPath);
            return AudioCommand.ExecuteWithInputRetirement<AudioConvertResult>(() => throw failure);
        });
        var operation = new SequentialOperation<AudioCommandConversionRequest, AudioConvertResult>(handler);
        var midi = new MidiRenderOptions(null, null);
        AudioCommandConversionRequest[] requests =
        [
            new("first.amr", "first", "output", 0, midi),
            new("second.amr", "second", "output", 0, midi)
        ];
        var batch = new SequentialOperationRequest<AudioCommandConversionRequest, AudioConvertResult>(requests,
            completed: _ => completed++);

        var actual = await Assert.ThrowsAsync<IOException>(() =>
            operation.ExecuteAsync(batch, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Same(cleanup, actual.Data[AudioCommand.RetirementCleanupDataKey]);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data[AudioCommand.PendingRetirementDataKey]);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));
        Assert.Equal("first.amr", Assert.Single(admitted));
        Assert.Equal(0, completed);
        Assert.Equal(0, owner.SuccessfulDisposals);
        await retirement.DisposeAsync();

        Assert.Equal(2, owner.Attempts);
        Assert.Equal(1, owner.SuccessfulDisposals);
        Assert.Equal(0, completed);
        Assert.Equal("first.amr", Assert.Single(admitted));
        Assert.Same(cleanup, actual.Data[AudioCommand.RetirementCleanupDataKey]);
    }

    /// <summary>Unmarked results and exceptions pass through without introducing a retirement receipt or changed identity.</summary>
    [Fact]
    public void UnmarkedConversionBehaviorRemainsUnchanged()
    {
        var result = new AudioConvertResult { Success = true, SamplesWritten = 2 };
        Assert.Same(result, AudioCommand.ExecuteWithInputRetirement(() => result));
        var failure = new IOException("Original unmarked source failure.");

        var actual = Assert.Throws<IOException>(() => AudioCommand.ExecuteWithInputRetirement<int>(() => throw failure));

        Assert.Same(failure, actual);
        Assert.Empty(actual.Data);
    }
}
