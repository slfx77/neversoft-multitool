using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core;

/// <summary>Exercises the production mesh export owner without requiring a WinUI dispatcher or native picker.</summary>
public sealed class MeshExportWorkflowTests
{
    /// <summary>An admitted action retains the original input synchronously and excludes another action until release.</summary>
    [Fact]
    public async Task CapturedInputSurvivesReplacementAndConcurrentActionIsRejected()
    {
        var originalResource = new ObservedResource();
        var replacementResource = new ObservedResource();
        await using var original = new MediaInputOwner(originalResource);
        await using var replacement = new MediaInputOwner(replacementResource);
        var current = original;
        var acquisitions = 0;
        var failures = new List<Exception>();
        await using var workflow = new MeshExportWorkflow(() =>
        {
            acquisitions++;
            return current.AcquireLease();
        }, static () => { }, failures.Add, static () => { });
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = false;
        var finishedReading = false;
        var action = workflow.RunAsync(async () =>
        {
            entered = true;
            Assert.Equal(1, acquisitions);
            await release.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            Assert.False(originalResource.Disposed);
            finishedReading = true;
        });
        try
        {
            Assert.True(entered);
            Assert.True(workflow.IsBusy);
            Assert.False(action.IsCompleted);
            current = replacement;
            await original.DisposeAsync();
            Assert.False(originalResource.Disposed);
            var rejected = false;
            await workflow.RunAsync(() => { rejected = true; return Task.CompletedTask; });
            Assert.False(rejected);
            Assert.Equal(1, acquisitions);
            release.SetResult();
            await action.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            Assert.True(finishedReading);
            Assert.True(originalResource.Disposed);
            Assert.False(replacementResource.Disposed);
            Assert.False(workflow.IsBusy);
            await workflow.RunAsync(() =>
            {
                Assert.False(replacementResource.Disposed);
                return Task.CompletedTask;
            });
            Assert.Equal(2, acquisitions);
            Assert.Empty(failures);
        }
        finally
        {
            release.TrySetResult();
            await action;
        }
    }

    /// <summary>Retirement invokes the existing cancellation owner once but retains inputs until an uncooperative action returns.</summary>
    [Fact]
    public async Task DisposalCancelsOnceAndWaitsForBlockedActionBeforeReleasingInputs()
    {
        var resource = new ObservedResource();
        await using var input = new MediaInputOwner(resource);
        using var cancellation = new CancellationTokenSource();
        var cancelCalls = 0;
        var refreshes = 0;
        var failures = new List<Exception>();
        await using var workflow = new MeshExportWorkflow(input.AcquireLease, () => refreshes++, failures.Add,
            () => { cancelCalls++; cancellation.Cancel(); });
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var action = workflow.RunAsync(async () =>
        {
            await release.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            Assert.True(cancellation.IsCancellationRequested);
            Assert.False(resource.Disposed);
        });
        try
        {
            await input.DisposeAsync();
            var retirementAttempt = workflow.DisposeAsync();
            var retirement = retirementAttempt.AsTask();
            Assert.True(cancellation.IsCancellationRequested);
            Assert.Equal(1, cancelCalls);
            Assert.False(retirement.IsCompleted);
            Assert.False(resource.Disposed);
            var joinedAttempt = workflow.DisposeAsync();
            Assert.Same(retirement, joinedAttempt.AsTask());
            var rejected = false;
            await workflow.RunAsync(() => { rejected = true; return Task.CompletedTask; });
            Assert.False(rejected);
            release.SetResult();
            await action.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            await retirement.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            Assert.True(resource.Disposed);
            Assert.Equal(1, resource.Attempts);
            Assert.Equal(1, refreshes);
            Assert.Equal(1, cancelCalls);
            Assert.Empty(failures);
        }
        finally
        {
            release.TrySetResult();
            await action;
        }
    }

    /// <summary>Cleanup retries reuse the final lease and resume the original prerequisite sequence after its failed resource.</summary>
    [Fact]
    public async Task FailedFinalLeaseIsRetainedAcrossRetirementRetriesWithoutReacquiringInput()
    {
        var before = new ObservedResource();
        var transient = new ObservedResource(failures: 2);
        var after = new ObservedResource();
        await using var input = new MediaInputOwner(before, transient, after);
        var acquisitions = 0;
        var cancelCalls = 0;
        var failures = new List<Exception>();
        await using var workflow = new MeshExportWorkflow(() =>
        {
            acquisitions++;
            return input.AcquireLease();
        }, static () => { }, failures.Add, () => cancelCalls++);
        await workflow.RunAsync(async () => await input.DisposeAsync());
        Assert.Same(transient.Failure, Assert.Single(failures));
        Assert.True(before.Disposed);
        Assert.False(transient.Disposed);
        Assert.False(after.Disposed);
        Assert.Equal(1, transient.Attempts);
        await input.DisposeAsync();
        Assert.Equal(1, transient.Attempts);
        var retryFailure = await Assert.ThrowsAsync<AggregateException>(async () => await workflow.DisposeAsync());
        Assert.All(retryFailure.Flatten().InnerExceptions, error => Assert.Same(transient.Failure, error));
        Assert.Equal(2, transient.Attempts);
        Assert.False(after.Disposed);
        await workflow.DisposeAsync();
        Assert.True(transient.Disposed);
        Assert.True(after.Disposed);
        Assert.Equal(1, before.Attempts);
        Assert.Equal(3, transient.Attempts);
        Assert.Equal(1, after.Attempts);
        Assert.Equal(1, acquisitions);
        Assert.Equal(1, cancelCalls);
    }

    /// <summary>Processing and final-input failures remain identifiable through live reporting or shutdown aggregation.</summary>
    /// <param name="retireWhileBlocked">Begins shutdown before the failing action returns instead of reporting to a live pane.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActionAndCleanupFailuresPreserveBothOriginalExceptions(bool retireWhileBlocked)
    {
        var resource = new ObservedResource(failures: 1);
        await using var input = new MediaInputOwner(resource);
        var actionFailure = new InvalidDataException("Mesh conversion failed.");
        var reports = new List<Exception>();
        var workflow = new MeshExportWorkflow(input.AcquireLease, static () => { }, reports.Add, static () => { });
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var action = workflow.RunAsync(async () =>
        {
            await release.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            throw actionFailure;
        });
        Task? retirement = null;
        try
        {
            await input.DisposeAsync();
            if (retireWhileBlocked)
            {
                var retirementAttempt = workflow.DisposeAsync();
                retirement = retirementAttempt.AsTask();
            }
            release.SetResult();
            await action.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            AggregateException failure;
            if (retirement is not null)
            {
                failure = await Assert.ThrowsAsync<AggregateException>(async () => await retirement);
                Assert.Empty(reports);
            }
            else
            {
                failure = Assert.IsType<AggregateException>(Assert.Single(reports));
                await workflow.DisposeAsync();
            }
            var causes = failure.Flatten().InnerExceptions;
            Assert.Equal(2, causes.Count);
            Assert.Contains(causes, error => ReferenceEquals(error, actionFailure));
            Assert.Contains(causes, error => ReferenceEquals(error, resource.Failure));
            Assert.True(resource.Disposed);
            Assert.Equal(2, resource.Attempts);
        }
        finally
        {
            release.TrySetResult();
            await action;
            try
            {
                if (retirement is null)
                {
                    var finalAttempt = workflow.DisposeAsync();
                    retirement = finalAttempt.AsTask();
                }
                await retirement;
            }
            catch (AggregateException) when (retireWhileBlocked)
            {
                // Shutdown has already reported the original action failure after retrying input cleanup.
            }
        }
    }

    /// <summary>Records retirement attempts and optionally fails before releasing its synthetic resource.</summary>
    /// <param name="failures">The number of initial attempts that throw the same recorded cleanup failure.</param>
    private sealed class ObservedResource(int failures = 0) : IAsyncDisposable
    {
        public IOException Failure { get; } = new("Synthetic input cleanup failure.");
        public int Attempts { get; private set; }
        public bool Disposed { get; private set; }

        /// <summary>Releases the resource only after its configured transient failures have occurred.</summary>
        /// <returns>Completion after the resource retires, or the original synthetic cleanup exception.</returns>
        public ValueTask DisposeAsync()
        {
            Attempts++;
            if (Attempts <= failures)
            {
                return ValueTask.FromException(Failure);
            }
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
