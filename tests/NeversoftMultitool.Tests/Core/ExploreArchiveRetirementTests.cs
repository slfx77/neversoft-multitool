using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core;

/// <summary>Verifies retryable native archive retirement through source admission, sessions, and final leases.</summary>
public sealed class ExploreArchiveRetirementTests
{
    /// <summary>Keeps source admission closed after a failure while allowing the actual base cleanup hook to retry.</summary>
    [Fact]
    public async Task FailedSourceCleanupClosesAdmissionAndCanBeRetried()
    {
        using var archive = new ArchiveRetirementTestFileSystem(failFirstAttempt: true);
        await using var source = new ExploreArchiveSource(archive.ContainerPath, archive);
        var reference = source.GetReference(archive, archive.Entries[0]);
        var failure = await Assert.ThrowsAsync<IOException>(async () => await source.DisposeAsync());
        Assert.Same(archive.Failure, failure);
        Assert.Equal(1, archive.Attempts);
        Assert.Equal(0, archive.SuccessfulDisposals);
        await AssertClosedAsync(source, archive, reference);
        await source.DisposeAsync();
        await source.DisposeAsync();
        Assert.Equal(2, archive.Attempts);
        Assert.Equal(1, archive.SuccessfulDisposals);
    }

    /// <summary>Shares one blocked native cleanup across source callers, including its failure before a later retry.</summary>
    /// <param name="failFirstAttempt">Whether the shared first attempt fails.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentSourceDisposalsShareTheActualArchiveAttempt(bool failFirstAttempt)
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var archive = new ArchiveRetirementTestFileSystem(failFirstAttempt);
        await using var source = new ExploreArchiveSource(archive.ContainerPath, archive);
        archive.OnDisposing = () =>
        {
            entered.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        };
        var first = Task.Run(async () => await Record.ExceptionAsync(async () => await source.DisposeAsync()),
            TestContext.Current.CancellationToken);
        Task<Exception?> second;
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            second = Record.ExceptionAsync(async () => await source.DisposeAsync()).AsTask();
            Assert.False(second.IsCompleted);
            Assert.Throws<ObjectDisposedException>(() => source.BorrowFileSystem());
            Assert.Equal(1, archive.Attempts);
        }
        finally
        {
            release.Set();
        }

        var failures = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10),
            TestContext.Current.CancellationToken);
        Assert.All(failures, failure => Assert.Same(archive.Failure, failure));
        Assert.Equal(1, archive.Attempts);
        archive.OnDisposing = null;
        await source.DisposeAsync();
        await source.DisposeAsync();
        Assert.Equal(failFirstAttempt ? 2 : 1, archive.Attempts);
        Assert.Equal(1, archive.SuccessfulDisposals);
        Assert.Equal(1, archive.MaximumConcurrentAttempts);
    }

    /// <summary>Rejects synchronous source reentry without falsely recording a successful archive cleanup.</summary>
    [Fact]
    public async Task SynchronousSourceReentryLeavesAnExplicitRetryAvailable()
    {
        using var archive = new ArchiveRetirementTestFileSystem();
        await using var source = new ExploreArchiveSource(archive.ContainerPath, archive);
        archive.OnDisposing = () => source.DisposeAsync().AsTask().GetAwaiter().GetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await source.DisposeAsync());
        Assert.Equal(1, archive.Attempts);
        Assert.Equal(0, archive.SuccessfulDisposals);
        Assert.Throws<ObjectDisposedException>(() => source.BorrowFileSystem());
        archive.OnDisposing = null;
        await source.DisposeAsync();
        await source.DisposeAsync();
        Assert.Equal(2, archive.Attempts);
        Assert.Equal(1, archive.SuccessfulDisposals);
    }

    /// <summary>Retains failed cleanup ownership in the exact final lease until its explicit retry succeeds.</summary>
    [Fact]
    public async Task FinalLeaseRetryReachesTheActualArchiveCleanupHook()
    {
        using var archive = new ArchiveRetirementTestFileSystem(failFirstAttempt: true);
        await using var source = new ExploreArchiveSource(archive.ContainerPath, archive);
        await using var session = new BrowserSession();
        await session.ReplaceAsync(source, TestContext.Current.CancellationToken);
        var lease = session.AcquireCurrent();
        Assert.NotNull(lease);
        await using var retainedLease = lease;
        using var replacementArchive = new ArchiveRetirementTestFileSystem();
        await using var replacement = new ExploreArchiveSource(
            Path.Combine(Path.GetTempPath(), "replacement.wad"), replacementArchive);
        await session.ReplaceAsync(replacement, TestContext.Current.CancellationToken);
        Assert.True(lease.Snapshot.CancellationToken.IsCancellationRequested);
        Assert.Equal(0, archive.Attempts);
        Assert.Same(archive, source.BorrowFileSystem());
        Assert.Equal(new byte[] { 7 }, archive.ReadEntry(archive.Entries[0]));

        var failure = await Assert.ThrowsAsync<IOException>(async () => await lease.DisposeAsync());
        Assert.Same(archive.Failure, failure);
        Assert.Equal(1, archive.Attempts);
        Assert.Throws<ObjectDisposedException>(() => source.BorrowFileSystem());
        Assert.Throws<InvalidOperationException>(() => lease.Snapshot.AcquireLease());
        await lease.DisposeAsync();
        await lease.DisposeAsync();
        await session.DisposeAsync();
        Assert.Equal(2, archive.Attempts);
        Assert.Equal(1, archive.SuccessfulDisposals);
        Assert.Equal(1, replacementArchive.SuccessfulDisposals);
    }

    /// <summary>Retries failed current-source cleanup through the closed browser session itself.</summary>
    [Fact]
    public async Task SessionDisposalRetryReachesTheActualArchiveCleanupHook()
    {
        using var archive = new ArchiveRetirementTestFileSystem(failFirstAttempt: true);
        await using var source = new ExploreArchiveSource(archive.ContainerPath, archive);
        await using var session = new BrowserSession();
        await session.ReplaceAsync(source, TestContext.Current.CancellationToken);
        var failure = await Assert.ThrowsAsync<IOException>(async () => await session.DisposeAsync());
        Assert.Same(archive.Failure, failure);
        Assert.Equal(1, archive.Attempts);
        Assert.Throws<ObjectDisposedException>(() => session.AcquireCurrent());
        Assert.Throws<ObjectDisposedException>(() => source.BorrowFileSystem());
        await session.DisposeAsync();
        await session.DisposeAsync();
        Assert.Equal(2, archive.Attempts);
        Assert.Equal(1, archive.SuccessfulDisposals);
    }

    /// <summary>Leaves a preopened archive with its caller if path validation rejects the source before ownership transfer.</summary>
    [Fact]
    public void InvalidSourcePathDoesNotTakeArchiveOwnership()
    {
        using var archive = new ArchiveRetirementTestFileSystem();
        Assert.Throws<ArgumentException>(() => new ExploreArchiveSource("", archive));
        Assert.Equal(0, archive.Attempts);
        Assert.Equal(new byte[] { 7 }, archive.ReadEntry(archive.Entries[0]));
    }

    /// <summary>Checks every public read and internal borrowing route after the first retirement attempt.</summary>
    /// <param name="source">The permanently closed source.</param>
    /// <param name="archive">Its originally owned filesystem.</param>
    /// <param name="reference">An exact reference captured before retirement.</param>
    /// <returns>A task that completes once all admission checks have rejected the closed source.</returns>
    private static async Task AssertClosedAsync(ExploreArchiveSource source, ArchiveRetirementTestFileSystem archive,
        AssetReference reference)
    {
        Assert.Throws<ObjectDisposedException>(() => source.BorrowFileSystem());
        Assert.Throws<ObjectDisposedException>(() => source.BorrowLegacyBackend());
        Assert.Throws<ObjectDisposedException>(() => source.BorrowEntryIndex(archive));
        Assert.Throws<ObjectDisposedException>(() => source.GetReference(archive, archive.Entries[0]));
        var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
        Assert.NotNull(backend);
        var entrySource = new ArchiveAssetSource(backend, archive.Entries[0]);
        Assert.Throws<ObjectDisposedException>(() => source.Owns(entrySource));
        Assert.Throws<ObjectDisposedException>(() => source.GetReference(entrySource));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            await source.OpenReadAsync(reference, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
        {
            await foreach (var entry in source.EnumerateAsync(cancellationToken: TestContext.Current.CancellationToken))
            {
                Assert.Fail($"Closed source admitted {entry.Reference.Path}.");
            }
        });
    }
}
