using NeversoftMultitool.Core;

namespace NeversoftMultitool.Tests.Core;

public sealed class PendingResourcePublicationTests
{
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "DisposeOnUsingVariable",
        Justification = "Disposal after cancellation must not discard the resource a second time.")]
    public void CancellationBeforeEnqueue_DiscardsImmediatelyAndCannotPublish()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var discards = 0;
        using var publication = new PendingResourcePublication(() => discards++, cancellation.Token);

        Assert.Equal(1, discards);
        Assert.False(publication.TryPublish());
        publication.Dispose();
        cancellation.Cancel();
        Assert.Equal(1, discards);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "DisposeOnUsingVariable",
        Justification = "Disposal after cancellation of an accepted, unclaimed queue must not repeat the discard.")]
    public void AcceptedQueueThatNeverRuns_IsDiscardedByLifetimeCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var discards = 0;
        using var publication = new PendingResourcePublication(() => discards++, cancellation.Token);
        // The producer has handed work to a dispatcher, but no consumer claims it.
        Assert.Equal(0, discards);

        cancellation.Cancel();

        Assert.Equal(1, discards);
        Assert.False(publication.TryPublish());
        publication.Dispose();
        Assert.Equal(1, discards);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "DisposeOnUsingVariable",
        Justification = "Producer failure cleanup, cancellation, and repeated disposal must discard the pending resource exactly once.")]
    public void FailedEnqueue_DisposesPendingOwnershipWithoutWaitingForCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var discards = 0;
        using var publication = new PendingResourcePublication(() => discards++, cancellation.Token);

        publication.Dispose();

        Assert.Equal(1, discards);
        Assert.False(publication.TryPublish());
        cancellation.Cancel();
        publication.Dispose();
        Assert.Equal(1, discards);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "DisposeOnUsingVariable",
        Justification = "Producer disposal must preserve the claimed stream; explicit consumer disposal then verifies that the stream becomes unreadable.")]
    public void SuccessfulHandoff_LeavesLiveConsumerResourcesUntouchedByCancellationOrProducerDispose()
    {
        using var cancellation = new CancellationTokenSource();
        using var resource = new MemoryStream([17, 23], false);
        using var publication = new PendingResourcePublication(resource.Dispose, cancellation.Token);

        Assert.True(publication.TryPublish());
        Assert.False(publication.TryPublish());
        cancellation.Cancel();
        publication.Dispose();

        Assert.True(resource.CanRead);
        Assert.Equal(17, resource.ReadByte());
        Assert.Equal(23, resource.ReadByte());
        // Actual disposal now belongs to the consumer, after its readers finish.
        resource.Dispose();
        Assert.False(resource.CanRead);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "DisposeOnUsingVariable",
        Justification = "After the joined claim/cancellation race, disposal and repeated cancellation must preserve the exact discard count.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "AccessToModifiedClosure",
        Justification = "Each loop iteration has its own discard counter, incremented atomically and inspected after both racing tasks have completed.")]
    public async Task ConcurrentClaimAndCancellation_HaveOneWinnerAndExactlyOnceDiscardIfUnclaimed()
    {
        for (var iteration = 0; iteration < 64; iteration++)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            using var cancellation = new CancellationTokenSource();
            var discards = 0;
            using var publication = new PendingResourcePublication(
                () => Interlocked.Increment(ref discards), cancellation.Token);
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var claim = Task.Run(async () =>
            {
                await start.Task;
                return publication.TryPublish();
            }, TestContext.Current.CancellationToken);
            var cancel = Task.Run(async () =>
            {
                await start.Task;
                await cancellation.CancelAsync();
            }, TestContext.Current.CancellationToken);
            start.SetResult();

            // Join both workers before scoped resources can be disposed, even if
            // test cancellation arrives after one worker has started.
            await Task.WhenAll(claim, cancel);

            Assert.Equal(await claim ? 0 : 1, Volatile.Read(ref discards));
            Assert.False(publication.TryPublish());
            publication.Dispose();
            await cancellation.CancelAsync();
            Assert.Equal(await claim ? 0 : 1, Volatile.Read(ref discards));
        }
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "AccessToModifiedClosure",
        Justification = "The self-referential callback runs only on the explicit Dispose call after publication is assigned; CancellationToken.None cannot invoke it during construction.")]
    public void DiscardCallbackReentrancy_DoesNotRepeatCleanupOrPermitPublication()
    {
        var discards = 0;
        PendingResourcePublication? publication = null;
        publication = new PendingResourcePublication(() =>
        {
            discards++;
            publication!.Dispose();
            Assert.False(publication.TryPublish());
        }, CancellationToken.None);

        publication.Dispose();
        publication.Dispose();

        Assert.Equal(1, discards);
    }
}
