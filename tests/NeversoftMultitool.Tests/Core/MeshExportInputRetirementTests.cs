using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core;

/// <summary>Exercises action-local prepared-input retirement ahead of the original borrowed source lease.</summary>
public sealed class MeshExportInputRetirementTests
{
    private static readonly string[] ExpectedRetirement = ["prepared", "source"];

    /// <summary>Duplicate captures do not retry during processing, and failed retirement keeps the source until a later retry.</summary>
    [Fact]
    public async Task CapturedFailureRetiresOnceAfterDrainAndBeforeSourceAcrossRetries()
    {
        var order = new List<string>();
        var prepared = new MeshRetirementTestOwner("prepared", order, failures: 2);
        var source = new MeshRetirementTestOwner("source", order);
        await using var sourceOwner = new MediaInputOwner(source);
        var reports = new List<Exception>();
        var acquisitions = 0;
        await using var workflow = new MeshExportWorkflow(() =>
        {
            acquisitions++;
            return sourceOwner.AcquireLease();
        }, static () => { }, reports.Add, static () => { });
        var preparationFailure = await Assert.ThrowsAsync<IOException>(async () => await prepared.DisposeAsync());
        AttachRetirement(preparationFailure, prepared);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var action = workflow.RunAsync(async () =>
        {
            var capture = workflow.CaptureInputFailure();
            capture(preparationFailure);
            capture(preparationFailure);
            await release.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        });
        try
        {
            await sourceOwner.DisposeAsync();
            Assert.Equal(1, prepared.Attempts);
            Assert.Equal(0, source.Attempts);
            release.SetResult();
            await action.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            Assert.Equal(1, prepared.Attempts);
            Assert.Equal(0, source.Attempts);
            Assert.Empty(reports);

            var failure = await Assert.ThrowsAsync<AggregateException>(async () => await workflow.DisposeAsync());
            Assert.All(failure.Flatten().InnerExceptions, error => Assert.Same(prepared.Failure, error));
            Assert.Equal(2, prepared.Attempts);
            Assert.Equal(0, source.Attempts);
            await workflow.DisposeAsync();
            Assert.Equal(3, prepared.Attempts);
            Assert.Equal(1, source.Attempts);
            Assert.Equal(ExpectedRetirement, order);
            Assert.Equal(1, acquisitions);
        }
        finally
        {
            release.TrySetResult();
            await action;
        }
    }

    /// <summary>Original cancellation remains live-reported while its failed input and original source await explicit retirement.</summary>
    [Fact]
    public async Task CanceledActionRetainsOriginalExceptionAndSourceUntilInputRetires()
    {
        var order = new List<string>();
        var prepared = new MeshRetirementTestOwner("prepared", order);
        var source = new MeshRetirementTestOwner("source", order);
        await using var sourceOwner = new MediaInputOwner(source);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var original = new OperationCanceledException("Original preparation cancellation.", cancellation.Token);
        AttachRetirement(original, prepared);
        var reports = new List<Exception>();
        await using var workflow = new MeshExportWorkflow(sourceOwner.AcquireLease,
            static () => { }, reports.Add, static () => { });

        await workflow.RunAsync(async () =>
        {
            await sourceOwner.DisposeAsync();
            throw original;
        });

        Assert.Same(original, Assert.Single(reports));
        Assert.Equal(cancellation.Token, original.CancellationToken);
        Assert.Equal(0, prepared.Attempts);
        Assert.Equal(0, source.Attempts);
        await workflow.DisposeAsync();
        Assert.Equal(ExpectedRetirement, order);
    }

    /// <summary>Shutdown waits for an admitted worker, and a captured receiver never attaches failures to a replacement action.</summary>
    [Fact]
    public async Task ShutdownDrainsWorkerBeforeRetirementAndCaptureDoesNotRebind()
    {
        var order = new List<string>();
        var prepared = new MeshRetirementTestOwner("prepared", order);
        var source = new MeshRetirementTestOwner("source", order);
        await using var sourceOwner = new MediaInputOwner(source);
        var reports = new List<Exception>();
        var cancellationCalls = 0;
        await using var workflow = new MeshExportWorkflow(sourceOwner.AcquireLease,
            static () => { }, reports.Add, () => cancellationCalls++);
        Action<Exception>? oldCapture = null;
        await workflow.RunAsync(() =>
        {
            oldCapture = workflow.CaptureInputFailure();
            return Task.CompletedTask;
        });
        var failure = new IOException("Prepared input could not retire.");
        AttachRetirement(failure, prepared);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var action = workflow.RunAsync(async () =>
        {
            var capture = workflow.CaptureInputFailure();
            Assert.NotSame(oldCapture, capture);
            Assert.Throws<InvalidOperationException>(() => oldCapture!(failure));
            await Task.Run(() => capture(failure), TestContext.Current.CancellationToken);
            await release.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        });
        try
        {
            await sourceOwner.DisposeAsync();
            var retirement = workflow.DisposeAsync().AsTask();
            Assert.False(retirement.IsCompleted);
            Assert.Equal(1, cancellationCalls);
            Assert.Empty(order);
            release.SetResult();
            await action.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            await retirement.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            Assert.Equal(ExpectedRetirement, order);
            Assert.Equal(1, prepared.Attempts);
            Assert.Equal(1, source.Attempts);
            Assert.Empty(reports);
        }
        finally
        {
            release.TrySetResult();
            await action;
        }
    }

    /// <summary>A failed action remains observable on first shutdown without poisoning later successful input retirement.</summary>
    [Fact]
    public async Task ShutdownActionFailureDoesNotPoisonSuccessfulInputRetirementRetry()
    {
        var order = new List<string>();
        var prepared = new MeshRetirementTestOwner("prepared", order, failures: 2);
        var source = new MeshRetirementTestOwner("source", order);
        await using var sourceOwner = new MediaInputOwner(source);
        var reports = new List<Exception>();
        var cancellationCalls = 0;
        var acquisitions = 0;
        await using var workflow = new MeshExportWorkflow(() =>
        {
            acquisitions++;
            return sourceOwner.AcquireLease();
        }, static () => { }, reports.Add, () => cancellationCalls++);
        var preparationFailure = await Assert.ThrowsAsync<IOException>(async () => await prepared.DisposeAsync());
        var original = new IOException("Model conversion failed while retiring.");
        AttachRetirement(original, prepared);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var action = workflow.RunAsync(async () =>
        {
            workflow.CaptureInputFailure()(original);
            await release.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            throw original;
        });
        try
        {
            await sourceOwner.DisposeAsync();
            var retirement = workflow.DisposeAsync().AsTask();
            Assert.False(retirement.IsCompleted);
            Assert.Equal(1, cancellationCalls);
            Assert.Equal(1, prepared.Attempts);
            Assert.Equal(0, source.Attempts);
            release.SetResult();
            await action.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            var failure = await Assert.ThrowsAsync<AggregateException>(async () =>
                await retirement.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
            var errors = failure.Flatten().InnerExceptions;
            Assert.Contains(errors, error => ReferenceEquals(error, original));
            Assert.Contains(errors, error => ReferenceEquals(error, preparationFailure));
            Assert.Equal(2, prepared.Attempts);
            Assert.Equal(0, source.Attempts);
            Assert.Empty(order);
            Assert.Empty(reports);

            await workflow.DisposeAsync();
            Assert.Equal(ExpectedRetirement, order);
            Assert.Equal(3, prepared.Attempts);
            Assert.Equal(1, source.Attempts);
            await workflow.DisposeAsync();
            Assert.Equal(3, prepared.Attempts);
            Assert.Equal(1, source.Attempts);
            var reopened = false;
            await workflow.RunAsync(() =>
            {
                reopened = true;
                return Task.CompletedTask;
            });
            Assert.False(reopened);
            Assert.Equal(1, acquisitions);
            Assert.Equal(1, cancellationCalls);
        }
        finally
        {
            release.TrySetResult();
            await action;
        }
    }

    /// <summary>Uses the real cache failure channel consumed by the production retirement projector.</summary>
    /// <param name="failure">The original preparation or cancellation exception.</param>
    /// <param name="owner">The already failed prerequisite retained by that exception.</param>
    private static void AttachRetirement(Exception failure, IDisposable owner) =>
        failure.Data["DdxCompanionTextureCache.InputRetirement"] = new List<IDisposable> { owner };
}
