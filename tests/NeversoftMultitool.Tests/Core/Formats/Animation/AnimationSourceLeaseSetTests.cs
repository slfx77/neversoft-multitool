using NeversoftMultitool.Core.Formats.Animation;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

/// <summary>Checks deferred animation input retirement through the production Shared owner.</summary>
public sealed class AnimationSourceLeaseSetTests
{
    /// <summary>Retry resumes at the failed prerequisite and does not repeat successful cleanup or callbacks.</summary>
    [Fact]
    public async Task FailedRetirementResumesInOrderWithoutRepeatingSuccessfulPrerequisites()
    {
        var calls = new List<string>();
        var before = new ObservedResource("before", calls);
        var transient = new ObservedResource("transient", calls, failures: 1);
        var after = new ObservedResource("after", calls);
        var releases = new List<(MediaInputOwner Owner, Exception? Error)>();
        var leases = new AnimationSourceLeaseSet([before, transient, after],
            (owner, error) => releases.Add((owner, error)));

        var failure = await Assert.ThrowsAsync<IOException>(async () => await leases.DisposeAsync());

        Assert.Same(transient.Failure, failure);
        Assert.Equal(["before", "transient"], calls);
        var firstRelease = Assert.Single(releases);
        Assert.Same(failure, firstRelease.Error);
        await leases.Completion.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        await leases.DisposeAsync();
        await leases.DisposeAsync();

        Assert.Equal(["before", "transient", "transient", "after"], calls);
        Assert.Equal(2, releases.Count);
        Assert.Same(firstRelease.Owner, releases[1].Owner);
        Assert.Null(releases[1].Error);
    }

    /// <summary>Concurrent callers share cleanup, and shutdown completion follows both the owner and its callback.</summary>
    [Fact]
    public async Task ConcurrentDisposalSharesAttemptAndCompletionWaitsForReleaseAndCallback()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resource = new DeferredResource(entered, release);
        var callbacks = 0;
        var callbackFinished = false;
        AnimationSourceLeaseSet? leases = null;
        leases = new AnimationSourceLeaseSet([resource], (_, error) =>
        {
            Assert.Null(error);
            Assert.False(leases!.Completion.IsCompleted);
            Assert.True(resource.Released);
            callbacks++;
            callbackFinished = true;
        });

        var retirementAttempt = leases.DisposeAsync();
        var retirement = retirementAttempt.AsTask();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            var joinedAttempt = leases.DisposeAsync();
            var joined = joinedAttempt.AsTask();

            Assert.Same(retirement, joined);
            Assert.False(retirement.IsCompleted);
            Assert.False(leases.Completion.IsCompleted);
            Assert.Equal(0, callbacks);

            release.SetResult();
            await leases.Completion.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            Assert.True(callbackFinished);
            await retirement.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            await leases.DisposeAsync();
            Assert.Equal(1, callbacks);
            Assert.Equal(1, resource.Attempts);
        }
        finally
        {
            release.TrySetResult();
            await retirement;
        }
    }

    /// <summary>The callback retains the actual failed final lease so shutdown can retry the original input sequence.</summary>
    [Fact]
    public async Task FailedFinalMediaLeaseIsRetainedBeforeCompletionAndCanBeRetried()
    {
        var calls = new List<string>();
        var before = new ObservedResource("before", calls);
        var transient = new ObservedResource("transient", calls, failures: 1);
        var after = new ObservedResource("after", calls);
        await using var input = new MediaInputOwner(before, transient, after);
        var finalLease = input.AcquireLease();
        await input.DisposeAsync();
        Assert.Empty(calls);
        MediaInputOwner? retained = null;
        Exception? retainedFailure = null;
        AnimationSourceLeaseSet? leases = null;
        leases = new AnimationSourceLeaseSet([finalLease], (owner, error) =>
        {
            Assert.False(leases!.Completion.IsCompleted);
            retained = owner;
            retainedFailure = error;
        });

        var failure = await Assert.ThrowsAsync<IOException>(async () => await leases.DisposeAsync());
        await leases.Completion.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        Assert.Same(transient.Failure, failure);
        Assert.Same(failure, retainedFailure);
        Assert.NotNull(retained);
        Assert.Equal(["before", "transient"], calls);
        await input.DisposeAsync();
        Assert.Equal(["before", "transient"], calls);

        await retained.DisposeAsync();
        await retained.DisposeAsync();

        Assert.Equal(["before", "transient", "transient", "after"], calls);
    }

    /// <summary>Cleanup and callback failures retain both original exceptions while allowing shutdown to finish waiting.</summary>
    [Fact]
    public async Task CallbackAndCleanupFailuresPreserveBothCausesAndSignalCompletion()
    {
        var resource = new ObservedResource("input", [], failures: 1);
        var callbackFailure = new InvalidOperationException("Failed to record animation retirement.");
        var leases = new AnimationSourceLeaseSet([resource], (_, error) =>
        {
            if (error is not null)
            {
                throw callbackFailure;
            }
        });

        var failure = await Assert.ThrowsAsync<AggregateException>(async () => await leases.DisposeAsync());

        Assert.Collection(failure.InnerExceptions,
            error => Assert.Same(resource.Failure, error),
            error => Assert.Same(callbackFailure, error));
        await leases.Completion.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        await leases.DisposeAsync();
        Assert.Equal(2, resource.Attempts);
    }

    /// <summary>Records prerequisite order and an optional transient cleanup failure.</summary>
    /// <param name="name">The prerequisite label added to each observed attempt.</param>
    /// <param name="calls">The ordered record shared by the prerequisites.</param>
    /// <param name="failures">The number of initial attempts that fail before releasing the resource.</param>
    private sealed class ObservedResource(string name, List<string> calls, int failures = 0) : IAsyncDisposable
    {
        public IOException Failure { get; } = new("Synthetic animation input retirement failure.");
        public int Attempts { get; private set; }

        /// <summary>Records each attempt, failing with the same exception until the configured retries succeed.</summary>
        /// <returns>Completion or the configured original cleanup exception.</returns>
        public ValueTask DisposeAsync()
        {
            calls.Add(name);
            Attempts++;
            return Attempts <= failures ? ValueTask.FromException(Failure) : ValueTask.CompletedTask;
        }
    }

    /// <summary>Holds retirement until the test releases it without blocking the test thread.</summary>
    /// <param name="entered">Signals that cleanup has started.</param>
    /// <param name="release">Allows cleanup to complete.</param>
    private sealed class DeferredResource(TaskCompletionSource entered, TaskCompletionSource release) : IAsyncDisposable
    {
        public int Attempts { get; private set; }
        public bool Released { get; private set; }

        /// <summary>Signals entry and waits for the test's bounded release before marking the resource retired.</summary>
        /// <returns>Completion after the release signal or the test timeout.</returns>
        public async ValueTask DisposeAsync()
        {
            Attempts++;
            entered.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            Released = true;
        }
    }
}
