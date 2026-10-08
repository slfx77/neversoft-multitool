namespace NeversoftMultitool.Tests.Core;

/// <summary>Verifies archive base cleanup retries, concurrent failure observation, and synchronous reentry.</summary>
public sealed class ArchiveFileSystemRetirementTests
{
    /// <summary>Retries actual subclass cleanup after a failure and suppresses subsequent successful duplicates.</summary>
    [Fact]
    public void FailedCleanupCanBeRetriedWithoutRepeatingSuccessfulCleanup()
    {
        using var archive = new ArchiveRetirementTestFileSystem(failFirstAttempt: true);
        Assert.Same(archive.Failure, Assert.Throws<IOException>(archive.Dispose));
        Assert.Equal(1, archive.Attempts);
        Assert.Equal(0, archive.SuccessfulDisposals);
        archive.Dispose();
        archive.Dispose();
        Assert.Equal(2, archive.Attempts);
        Assert.Equal(1, archive.SuccessfulDisposals);
    }

    /// <summary>Makes concurrent synchronous callers wait for one attempt and observe the same failure or success.</summary>
    /// <param name="failFirstAttempt">Whether both callers should observe a cleanup failure before an explicit retry.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentCallersShareTheActiveAttempt(bool failFirstAttempt)
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var secondStarted = new ManualResetEventSlim();
        using var archive = new ArchiveRetirementTestFileSystem(failFirstAttempt);
        archive.OnDisposing = () =>
        {
            entered.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        };
        var first = Task.Run(() => Record.Exception(archive.Dispose), TestContext.Current.CancellationToken);
        Exception? secondFailure = null;
        var second = new Thread(() =>
        {
            secondStarted.Set();
            secondFailure = Record.Exception(archive.Dispose);
        }) { IsBackground = true };
        var secondHasStarted = false;
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            second.Start();
            secondHasStarted = true;
            Assert.True(secondStarted.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.True(SpinWait.SpinUntil(
                () => (second.ThreadState & ThreadState.WaitSleepJoin) != 0 || !second.IsAlive,
                TimeSpan.FromSeconds(10)));
            Assert.True(second.IsAlive);
            Assert.Equal(1, archive.Attempts);
        }
        finally
        {
            release.Set();
            if (secondHasStarted)
            {
                Assert.True(second.Join(TimeSpan.FromSeconds(10)));
            }
        }

        var firstFailure = await first.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Same(archive.Failure, firstFailure);
        Assert.Same(firstFailure, secondFailure);
        Assert.Equal(1, archive.Attempts);
        archive.OnDisposing = null;
        archive.Dispose();
        archive.Dispose();
        Assert.Equal(failFirstAttempt ? 2 : 1, archive.Attempts);
        Assert.Equal(1, archive.SuccessfulDisposals);
        Assert.Equal(1, archive.MaximumConcurrentAttempts);
    }

    /// <summary>Rejects a callback waiting on its own cleanup without poisoning a later explicit retry.</summary>
    [Fact]
    public void SynchronousReentryFailsAndLeavesCleanupRetryable()
    {
        using var archive = new ArchiveRetirementTestFileSystem();
        archive.OnDisposing = archive.Dispose;
        Assert.Throws<InvalidOperationException>(archive.Dispose);
        Assert.Equal(1, archive.Attempts);
        Assert.Equal(0, archive.SuccessfulDisposals);
        archive.OnDisposing = null;
        archive.Dispose();
        archive.Dispose();
        Assert.Equal(2, archive.Attempts);
        Assert.Equal(1, archive.SuccessfulDisposals);
    }
}
