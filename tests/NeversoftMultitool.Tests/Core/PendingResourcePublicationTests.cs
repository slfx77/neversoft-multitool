using NeversoftMultitool.Core;

namespace NeversoftMultitool.Tests.Core;

public sealed class PendingResourcePublicationTests
{
    [Fact]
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
    public void SuccessfulHandoff_LeavesLiveConsumerResourcesUntouchedByCancellationOrProducerDispose()
    {
        using var cancellation = new CancellationTokenSource();
        using var resource = new MemoryStream(new byte[] { 17, 23 }, writable: false);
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
                cancellation.Cancel();
            }, TestContext.Current.CancellationToken);
            start.SetResult();

            await Task.WhenAll(claim, cancel).WaitAsync(TestContext.Current.CancellationToken);

            Assert.Equal(await claim ? 0 : 1, Volatile.Read(ref discards));
            Assert.False(publication.TryPublish());
            publication.Dispose();
            cancellation.Cancel();
            Assert.Equal(await claim ? 0 : 1, Volatile.Read(ref discards));
        }
    }

    [Fact]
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
