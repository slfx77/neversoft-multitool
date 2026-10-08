using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core;

/// <summary>Checks actual archive occurrence ownership and source retirement without running codecs or native processes.</summary>
public sealed class ExploreArchiveOwnershipTests
{
    /// <summary>Keeps duplicate full paths as separate original entries in one cached borrowed backend.</summary>
    [Fact]
    public async Task BorrowedBackendPreservesDuplicateFullPathOccurrences()
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(TestContext.Current.CancellationToken,
            ("movies/shared.sfd", [1, 2, 3]), ("movies/shared.sfd", [4, 5]));
        await using var source = new ExploreArchiveSource(path);
        var backend = source.BorrowLegacyBackend();
        Assert.NotNull(backend);
        Assert.Same(backend, source.BorrowLegacyBackend());
        Assert.Equal(ArchiveAssetType.Wad, backend.Type);
        Assert.Equal(2, backend.Entries.Count);
        Assert.Equal(backend.Entries[0].FullName, backend.Entries[1].FullName);
        Assert.NotSame(backend.Entries[0], backend.Entries[1]);

        var first = new ArchiveAssetSource(backend, backend.Entries[0]);
        var second = new ArchiveAssetSource(backend, backend.Entries[1]);
        Assert.True(source.Owns(first));
        Assert.True(source.Owns(second));
        Assert.Equal(new byte[] { 1, 2, 3 }, first.ReadBytes());
        Assert.Equal(new byte[] { 4, 5 }, second.ReadBytes());
    }

    /// <summary>Rejects a separately opened filesystem and a fabricated entry even when all identifying metadata match.</summary>
    [Fact]
    public async Task OwnershipRequiresTheActualFilesystemAndEntryObject()
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(TestContext.Current.CancellationToken, ("movie.sfd", [11, 12]));
        await using var source = new ExploreArchiveSource(path);
        await using var other = new ExploreArchiveSource(path);
        var backend = source.BorrowLegacyBackend();
        var otherBackend = other.BorrowLegacyBackend();
        Assert.NotNull(backend);
        Assert.NotNull(otherBackend);
        var entry = Assert.Single(backend.Entries);
        var copiedEntry = new ArchiveEntry
        {
            Name = entry.Name, Directory = entry.Directory, Size = entry.Size, Offset = entry.Offset,
            IsCompressed = entry.IsCompressed, CompressedSize = entry.CompressedSize, Crc = entry.Crc
        };
        Assert.False(source.Owns(new ArchiveAssetSource(backend, copiedEntry)));
        Assert.False(source.Owns(new ArchiveAssetSource(otherBackend, Assert.Single(otherBackend.Entries))));

        var sameFilesystemAdapter = ArchiveAssetBackend.TryBorrowLegacy(backend.FileSystem);
        Assert.NotNull(sameFilesystemAdapter);
        Assert.NotSame(backend, sameFilesystemAdapter);
        Assert.Same(backend.FileSystem, sameFilesystemAdapter.FileSystem);
        Assert.True(source.Owns(new ArchiveAssetSource(sameFilesystemAdapter, entry)));
        Assert.Equal(new byte[] { 11, 12 }, backend.ReadEntryBytes(entry));
    }

    /// <summary>Keeps an accepted job independent of browsing cancellation and closes the archive after its last lease ends.</summary>
    /// <param name="cancelJob">Cancels the job separately to exercise cancellation cleanup as well as successful reading.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetiredArchiveRemainsAliveUntilTheIndependentJobFinishes(bool cancelJob)
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(TestContext.Current.CancellationToken, ("movie.sfd", [21, 22, 23]));
        await using var source = new ExploreArchiveSource(path);
        await using var session = new BrowserSession();
        await session.ReplaceAsync(source, TestContext.Current.CancellationToken);
        var previewLease = session.AcquireCurrent();
        Assert.NotNull(previewLease);
        await using var retainedPreview = previewLease;
        await using var jobLease = previewLease.Snapshot.AcquireLease();
        var backend = source.BorrowLegacyBackend();
        Assert.NotNull(backend);
        var entry = new ArchiveAssetSource(backend, Assert.Single(backend.Entries));
        using var jobCancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = ReadLeasedEntryAsync(jobLease, entry, release.Task, jobCancellation.Token);
        try
        {
            await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), TestContext.Current.CancellationToken);
            Assert.True(previewLease.Snapshot.CancellationToken.IsCancellationRequested);
            Assert.False(jobCancellation.IsCancellationRequested);
            await previewLease.DisposeAsync();
            Assert.False(job.IsCompleted);
            Assert.True(source.Owns(entry));
            Assert.Equal(new byte[] { 21, 22, 23 }, entry.ReadBytes());

            if (cancelJob)
            {
                await jobCancellation.CancelAsync();
                var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                    await job.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                Assert.Equal(jobCancellation.Token, canceled.CancellationToken);
            }
            else
            {
                release.TrySetResult();
                Assert.Equal(new byte[] { 21, 22, 23 },
                    await job.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            }
            Assert.Throws<ObjectDisposedException>(() => source.BorrowLegacyBackend());
            Assert.Throws<ObjectDisposedException>(() => source.Owns(entry));
            Assert.Throws<ObjectDisposedException>(() => entry.ReadBytes());
        }
        finally
        {
            release.TrySetResult();
            try
            {
                await job;
            }
            catch (OperationCanceledException) when (jobCancellation.IsCancellationRequested)
            {
                // The canceled task has already released its exact job lease in its asynchronous finally.
            }
        }
    }

    /// <summary>Declines a valid nonlegacy ZIP without disposing either the source or a directly borrowed filesystem.</summary>
    [Fact]
    public async Task RejectedBorrowLeavesNonlegacyArchiveReadable()
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteZipAsync(TestContext.Current.CancellationToken);
        await using var source = new ExploreArchiveSource(path);
        Assert.Null(source.BorrowLegacyBackend());
        Assert.Null(source.BorrowLegacyBackend());
        await using (var stream = await source.OpenReadAsync(new AssetReference(source.Id, "movie.sfd"),
                         TestContext.Current.CancellationToken))
        {
            var bytes = new byte[3];
            await stream.ReadExactlyAsync(bytes, TestContext.Current.CancellationToken);
            Assert.Equal(new byte[] { 71, 72, 73 }, bytes);
            Assert.Equal(0, await stream.ReadAsync(bytes, TestContext.Current.CancellationToken));
        }
        using var filesystem = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(filesystem);
        Assert.Equal(ArchiveAssetType.Zip, filesystem.Type);
        Assert.Null(ArchiveAssetBackend.TryBorrowLegacy(filesystem));
        Assert.Equal(new byte[] { 71, 72, 73 }, filesystem.ReadEntry(Assert.Single(filesystem.Entries)));
    }

    /// <summary>Retains a real source lease across an asynchronous job gate and releases it on success or caller cancellation.</summary>
    /// <param name="lease">The exact source ownership transferred to this accepted job.</param>
    /// <param name="entry">The original archive occurrence, whose read remains a legacy byte-array operation.</param>
    /// <param name="release">The test-controlled gate separating acceptance from the actual read.</param>
    /// <param name="cancellationToken">The job token, independent of browsing source retirement.</param>
    /// <returns>The original payload once the gate is released and the job remains active.</returns>
    private static async Task<byte[]> ReadLeasedEntryAsync(BrowserLease lease, ArchiveAssetSource entry,
        Task release, CancellationToken cancellationToken)
    {
        await using (lease)
        {
            await release.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return entry.ReadBytes();
        }
    }
}
