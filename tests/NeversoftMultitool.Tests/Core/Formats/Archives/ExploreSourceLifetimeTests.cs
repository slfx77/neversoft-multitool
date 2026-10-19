using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Exercises real source replacement and nested archive ownership independently of the Explore panes.</summary>
public sealed class ExploreSourceLifetimeTests
{
    /// <summary>Duplicate nested occurrences retain their own bytes while an accepted job outlives browsing.</summary>
    /// <param name="cancelJob">Whether the independent job finishes by cancellation rather than reading both entries.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedDuplicateEntriesSurviveReplacementUntilAcceptedJobFinishes(bool cancelJob)
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(TestContext.Current.CancellationToken,
            ("packs/shared.pre", BuildPre("images/shared.tex", [11, 12])),
            ("packs/shared.pre", BuildPre("images/shared.tex", [21, 22, 23])));
        await using var session = new BrowserSession();
        var source = new ExploreArchiveSource(path);
        await session.ReplaceAsync(source, TestContext.Current.CancellationToken);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var root = lifetime.BorrowArchive();
        Assert.NotNull(root);
        Assert.Same(source.BorrowLegacyBackend(), root);
        Assert.Same(root, lifetime.BorrowArchive(includeCut: true, includeZip: true));
        var first = lifetime.OpenNested(root, root.Entries[0], TestContext.Current.CancellationToken);
        var second = lifetime.OpenNested(root, root.Entries[1], TestContext.Current.CancellationToken);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotSame(first.FileSystem, second.FileSystem);
        Assert.Same(root.FileSystem, first.FileSystem.Parent);
        var firstInput = new ArchiveAssetSource(first, Assert.Single(first.Entries));
        var secondInput = new ArchiveAssetSource(second, Assert.Single(second.Entries));
        Assert.Equal(firstInput.EntryName, secondInput.EntryName);
        lifetime.CompleteScan();
        using var jobCancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = ReadAcceptedJobAsync(lifetime.AcquireLease(), firstInput, secondInput,
            release.Task, jobCancellation.Token);
        try
        {
            await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), TestContext.Current.CancellationToken);
            Assert.True(lifetime.Snapshot.CancellationToken.IsCancellationRequested);
            Assert.False(jobCancellation.IsCancellationRequested);
            Assert.Throws<OperationCanceledException>(() => lifetime.AcquireLease());
            await lifetime.DisposeAsync();
            Assert.False(job.IsCompleted);
            Assert.Equal([11, 12], firstInput.ReadBytes());
            Assert.Equal([21, 22, 23], secondInput.ReadBytes());
            if (cancelJob)
            {
                await jobCancellation.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await job);
            }
            else
            {
                release.SetResult();
                var payloads = await job.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                Assert.Equal([11, 12], payloads[0]);
                Assert.Equal([21, 22, 23], payloads[1]);
            }
            Assert.Throws<ObjectDisposedException>(() => source.BorrowLegacyBackend());
            Assert.Throws<ObjectDisposedException>(() => root.ReadEntryBytes(root.Entries[0]));
        }
        finally
        {
            release.TrySetResult();
            try { await job; }
            catch (OperationCanceledException) when (jobCancellation.IsCancellationRequested)
            {
                // The accepted job released its own lease in its asynchronous finally.
            }
        }
    }

    /// <summary>Partial scan cleanup and final job-lease cleanup both preserve failed children and later parents.</summary>
    /// <param name="jobRetires">Completes scanning and transfers final retirement to an admitted job lease.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedNestedRetirementKeepsOriginalSourceUntilExplicitRetry(bool jobRetires)
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(TestContext.Current.CancellationToken, ("parent.pre", [31, 32]));
        await using var session = new BrowserSession();
        var source = new ExploreArchiveSource(path);
        await session.ReplaceAsync(source, TestContext.Current.CancellationToken);
        var order = new List<string>();
        var parent = new ObservedArchive("parent", order, failures: 2);
        var child = new ObservedArchive("child", order);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current),
            (backend, _) => ArchiveAssetBackend.TryBorrowLegacy(
                ReferenceEquals(backend.FileSystem, parent) ? child : parent));
        var root = lifetime.BorrowArchive();
        Assert.NotNull(root);
        var openedParent = lifetime.OpenNested(root, Assert.Single(root.Entries), TestContext.Current.CancellationToken);
        Assert.NotNull(openedParent);
        Assert.NotNull(lifetime.OpenNested(openedParent, Assert.Single(openedParent.Entries),
            TestContext.Current.CancellationToken));
        if (jobRetires)
        {
            lifetime.CompleteScan();
        }
        await using IAsyncDisposable retiring = jobRetires ? lifetime.AcquireLease() : lifetime;
        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), TestContext.Current.CancellationToken);
        if (jobRetires)
        {
            await lifetime.DisposeAsync();
        }

        var firstFailure = await Assert.ThrowsAsync<IOException>(async () => await retiring.DisposeAsync());
        Assert.Same(parent.Failure, firstFailure);
        Assert.Equal(["child", "parent"], order);
        Assert.Equal([31, 32], root.ReadEntryBytes(Assert.Single(root.Entries)));
        var secondFailure = await Assert.ThrowsAsync<IOException>(async () => await retiring.DisposeAsync());
        Assert.Same(firstFailure, secondFailure);
        Assert.Equal(["child", "parent", "parent"], order);
        Assert.Same(root, source.BorrowLegacyBackend());
        await retiring.DisposeAsync();
        Assert.Equal(["child", "parent", "parent", "parent"], order);
        Assert.Throws<ObjectDisposedException>(() => source.BorrowLegacyBackend());
        Assert.Throws<ObjectDisposedException>(() => root.ReadEntryBytes(Assert.Single(root.Entries)));
    }

    /// <summary>Decoder resources retire before nested archives; failed cleanup keeps every later prerequisite alive.</summary>
    /// <param name="jobRetires">Transfers final retirement to a completed scan's independent job lease.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisteredResourcesRetireInReverseOrderBeforeArchivesWithRetry(bool jobRetires)
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(TestContext.Current.CancellationToken, ("child.pre", [61, 62]));
        await using var session = new BrowserSession();
        var source = new ExploreArchiveSource(path);
        await session.ReplaceAsync(source, TestContext.Current.CancellationToken);
        var order = new List<string>();
        var child = new ObservedArchive("archive", order);
        var first = new ObservedResource("first", order, failures: 2);
        var second = new ObservedResource("second", order);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current),
            (_, _) => ArchiveAssetBackend.TryBorrowLegacy(child));
        lifetime.RegisterResource(first);
        var root = lifetime.BorrowArchive();
        Assert.NotNull(root);
        Assert.NotNull(lifetime.OpenNested(root, Assert.Single(root.Entries), TestContext.Current.CancellationToken));
        lifetime.RegisterResource(second);
        if (jobRetires)
        {
            lifetime.CompleteScan();
        }
        await using IAsyncDisposable retiring = jobRetires ? lifetime.AcquireLease() : lifetime;
        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), TestContext.Current.CancellationToken);
        if (jobRetires)
        {
            await lifetime.DisposeAsync();
            Assert.Empty(order);
        }

        Assert.Same(first.Failure,
            await Assert.ThrowsAsync<IOException>(async () => await retiring.DisposeAsync()));
        Assert.Equal(["second", "first"], order);
        Assert.Equal([61, 62], root.ReadEntryBytes(Assert.Single(root.Entries)));
        Assert.Same(first.Failure,
            await Assert.ThrowsAsync<IOException>(async () => await retiring.DisposeAsync()));
        Assert.Equal(["second", "first", "first"], order);
        Assert.Same(root, source.BorrowLegacyBackend());
        await retiring.DisposeAsync();
        Assert.Equal(["second", "first", "first", "first", "archive"], order);
        Assert.Throws<ObjectDisposedException>(() => source.BorrowLegacyBackend());
    }

    /// <summary>Drained failures can join a canceled scan and block resources, nested archives, and its original source.</summary>
    [Fact]
    public async Task FailedInputsRetainedAfterCancellationRetireBeforeSourcePrerequisitesWithRetry()
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(TestContext.Current.CancellationToken, ("child.pre", [81, 82]));
        await using var session = new BrowserSession();
        var source = new ExploreArchiveSource(path);
        await session.ReplaceAsync(source, TestContext.Current.CancellationToken);
        var snapshot = Assert.IsType<BrowserSnapshot>(session.Current);
        var order = new List<string>();
        var child = new ObservedArchive("archive", order);
        var resource = new ObservedResource("resource", order);
        var failed = new ObservedResource("failed", order, failures: 1);
        var latest = new ObservedResource("latest", order);
        await using var lifetime = new ExploreSourceLifetime(snapshot,
            (_, _) => ArchiveAssetBackend.TryBorrowLegacy(child));
        var root = lifetime.BorrowArchive();
        Assert.NotNull(root);
        Assert.NotNull(lifetime.OpenNested(root, Assert.Single(root.Entries), TestContext.Current.CancellationToken));
        lifetime.RegisterResource(resource);
        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), TestContext.Current.CancellationToken);
        Assert.True(snapshot.CancellationToken.IsCancellationRequested);
        lifetime.RetainFailedInput(new ExploreArchiveOwner(failed));
        lifetime.RetainFailedInput(new ExploreArchiveOwner(latest));
        Assert.Empty(order);

        var failure = await Assert.ThrowsAsync<IOException>(async () => await lifetime.DisposeAsync());
        Assert.Same(failed.Failure, failure);
        Assert.Equal(["latest", "failed"], order);
        Assert.Same(root, source.BorrowLegacyBackend());
        Assert.Equal([81, 82], root.ReadEntryBytes(Assert.Single(root.Entries)));
        await lifetime.DisposeAsync();
        Assert.Equal(["latest", "failed", "failed", "resource", "archive"], order);
        Assert.Throws<ObjectDisposedException>(() => source.BorrowLegacyBackend());
        Assert.Throws<ObjectDisposedException>(() => root.ReadEntryBytes(Assert.Single(root.Entries)));
        await lifetime.DisposeAsync();
        Assert.Equal(["latest", "failed", "failed", "resource", "archive"], order);
    }

    /// <summary>Frozen or disposed source graphs reject failed-input transfer without cleaning up the caller's owner.</summary>
    /// <param name="disposed">Whether source retirement already began instead of successful scan publication.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedFailedInputRemainsOwnedByItsCaller(bool disposed)
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), TestContext.Current.CancellationToken);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        if (disposed)
        {
            await lifetime.DisposeAsync();
        }
        else
        {
            lifetime.CompleteScan();
        }
        var order = new List<string>();
        var rejected = new ExploreArchiveOwner(new ObservedResource("caller", order));
        if (disposed)
        {
            Assert.Throws<ObjectDisposedException>(() => lifetime.RetainFailedInput(rejected));
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => lifetime.RetainFailedInput(rejected));
        }
        Assert.Empty(order);
        await lifetime.DisposeAsync();
        Assert.Empty(order);
        await rejected.DisposeAsync();
        Assert.Equal("caller", Assert.Single(order));
    }

    /// <summary>Rejected registration never transfers ownership, including after canceled or incomplete retirement.</summary>
    /// <param name="state">The terminal registration state: completed, canceled, or disposed.</param>
    [Theory]
    [InlineData("completed")]
    [InlineData("canceled")]
    [InlineData("disposed")]
    public async Task RejectedRegistrationLeavesTheResourceWithItsCaller(string state)
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), TestContext.Current.CancellationToken);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        using var accepted = new MemoryStream();
        lifetime.RegisterResource(accepted);
        using var rejected = new MemoryStream();
        switch (state)
        {
            case "completed":
                lifetime.CompleteScan();
                // A registered lazy resource can still be populated after the ownership set is frozen.
                accepted.WriteByte(71);
                Assert.Equal(1, accepted.Length);
                Assert.Throws<InvalidOperationException>(() => lifetime.RegisterResource(rejected));
                break;
            case "canceled":
                await session.DisposeAsync();
                Assert.Throws<OperationCanceledException>(() => lifetime.RegisterResource(rejected));
                break;
            case "disposed":
                await lifetime.DisposeAsync();
                Assert.Throws<ObjectDisposedException>(() => lifetime.RegisterResource(rejected));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state));
        }
        await lifetime.DisposeAsync();
        Assert.False(accepted.CanWrite);
        Assert.True(rejected.CanWrite);
        rejected.WriteByte(72);
        Assert.Equal(1, rejected.Length);
    }

    /// <summary>A child opened just before cancellation still belongs to the partial scan's cleanup owner.</summary>
    [Fact]
    public async Task CancellationAfterNestedOpenStillRetiresTheRegisteredChild()
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(TestContext.Current.CancellationToken, ("child.pre", [41]));
        await using var session = new BrowserSession();
        var source = new ExploreArchiveSource(path);
        await session.ReplaceAsync(source, TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var order = new List<string>();
        var child = new ObservedArchive("child", order);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current), (_, _) =>
        {
            cancellation.Cancel();
            return ArchiveAssetBackend.TryBorrowLegacy(child);
        });
        var root = lifetime.BorrowArchive();
        Assert.NotNull(root);
        var failure = Assert.Throws<OperationCanceledException>(() =>
            lifetime.OpenNested(root, Assert.Single(root.Entries), cancellation.Token));
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Empty(order);
        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), TestContext.Current.CancellationToken);
        await lifetime.DisposeAsync();
        Assert.Equal("child", Assert.Single(order));
        Assert.Throws<ObjectDisposedException>(() => source.BorrowLegacyBackend());
    }

    /// <summary>Path, filesystem and entry identity guards prevent a scan from borrowing unrelated input.</summary>
    [Fact]
    public async Task ScanRejectsForeignInputsAndCannotOpenChildrenAfterPublication()
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(TestContext.Current.CancellationToken,
            ("child.pre", BuildPre("image.tex", [51])));
        await using var session = new BrowserSession();
        var source = new ExploreArchiveSource(path);
        await session.ReplaceAsync(source, TestContext.Current.CancellationToken);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        lifetime.ValidateScanSource(path, directory: false);
        Assert.Throws<ArgumentException>(() => lifetime.ValidateScanSource(fixture.DirectoryPath, directory: true));
        Assert.Throws<ArgumentException>(() => lifetime.ValidateScanSource(path + ".other", directory: false));
        var root = lifetime.BorrowArchive();
        Assert.NotNull(root);
        var original = Assert.Single(root.Entries);
        await using var foreignSource = new ExploreArchiveSource(path);
        var foreign = foreignSource.BorrowLegacyBackend();
        Assert.NotNull(foreign);
        Assert.Throws<ArgumentException>(() => lifetime.OpenNested(foreign, Assert.Single(foreign.Entries),
            TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() => lifetime.OpenNested(root,
            new ArchiveEntry { Name = original.Name, Offset = original.Offset, Size = original.Size },
            TestContext.Current.CancellationToken));
        Assert.Throws<InvalidOperationException>(() => lifetime.AcquireLease());
        lifetime.CompleteScan();
        Assert.Throws<InvalidOperationException>(() => lifetime.OpenNested(root, original,
            TestContext.Current.CancellationToken));
        Assert.Equal(BuildPre("image.tex", [51]), root.ReadEntryBytes(original));
    }

    /// <summary>Even an empty folder scan owns its source immediately and can be retired before completion.</summary>
    [Fact]
    public async Task IncompleteFolderScanRetainsSourceUntilDisposed()
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        await using var session = new BrowserSession();
        var source = new FolderAssetSource(fixture.DirectoryPath);
        await session.ReplaceAsync(source, TestContext.Current.CancellationToken);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        lifetime.ValidateScanSource(fixture.DirectoryPath, directory: true);
        await session.DisposeAsync();
        var entries = new List<AssetEntry>();
        await foreach (var entry in source.EnumerateAsync(cancellationToken: TestContext.Current.CancellationToken))
        {
            entries.Add(entry);
        }
        Assert.Empty(entries);
        await lifetime.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
        {
            await foreach (var entry in source.EnumerateAsync(cancellationToken: TestContext.Current.CancellationToken))
            {
                entries.Add(entry);
            }
        });
    }

    /// <summary>Runs an admitted read with its own token and releases all nested prerequisites on either exit path.</summary>
    private static async Task<byte[][]> ReadAcceptedJobAsync(MediaInputLease lease, ArchiveAssetSource first,
        ArchiveAssetSource second, Task release, CancellationToken cancellationToken)
    {
        await using (lease)
        {
            await release.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return [first.ReadBytes(), second.ReadBytes()];
        }
    }

    /// <summary>Authors the existing PRE v3 stored-entry layout without requiring external corpus fixtures.</summary>
    private static byte[] BuildPre(string name, byte[] payload)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0);
        writer.Write(0xABCD0003u);
        writer.Write(1);
        var nameBytes = Encoding.ASCII.GetBytes(name + "\0");
        writer.Write(payload.Length);
        writer.Write(0);
        writer.Write(checked((short)nameBytes.Length));
        writer.Write((short)0);
        writer.Write(0u);
        writer.Write(nameBytes);
        writer.Write(payload);
        writer.Write(new byte[(4 - payload.Length % 4) % 4]);
        var bytes = stream.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes, bytes.Length);
        return bytes;
    }

    /// <summary>Injects failures into ordinary resource cleanup, independently of the nested archive adapter.</summary>
    private sealed class ObservedResource(string name, List<string> order, int failures = 0) : IDisposable
    {
        private int _remainingFailures = failures;
        internal IOException Failure { get; } = new("Dependent resource cleanup failed.");

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3877",
            Justification = "Deliberately failing resource cleanup verifies that source and nested archive prerequisites remain retained for retry.")]
        public void Dispose()
        {
            order.Add(name);
            if (_remainingFailures-- > 0)
            {
                throw Failure;
            }
        }
    }

    /// <summary>Observes ordered synchronous child cleanup, including repeatable failures at the actual disposal boundary.</summary>
    private sealed class ObservedArchive(string name, List<string> order, int failures = 0) : IArchiveFileSystem
    {
        private int _remainingFailures = failures;
        internal IOException Failure { get; } = new("Nested archive cleanup failed.");
        public string DisplayPath => name;
        public string ContainerPath => name;
        public ArchiveAssetType Type => ArchiveAssetType.Pre;
        public int NestingDepth => 1;
        public IArchiveFileSystem? Parent => null;
        public IReadOnlyList<ArchiveEntry> Entries { get; } = [new() { Name = "child.pre", Size = 1 }];
        public byte[] ReadEntry(ArchiveEntry entry) => throw new NotSupportedException();
        public ArchiveEntry? FindByPath(string relativePath) => throw new NotSupportedException();
        public ArchiveEntry? FindByName(string basename) => throw new NotSupportedException();
        public IReadOnlyList<ArchiveEntry> FindAllByName(string basename) => throw new NotSupportedException();
        public IArchiveFileSystem? TryOpenNested(ArchiveEntry entry) => throw new NotSupportedException();

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3877",
            Justification = "Deliberately failing nested cleanup verifies that the production owner retains prerequisites for explicit retry.")]
        public void Dispose()
        {
            order.Add(name);
            if (_remainingFailures-- > 0)
            {
                throw Failure;
            }
        }
    }
}
