using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class ArchiveAnimationCatalogLeaseTests
{
    /// <summary>Verifies retained deferred archive reads and the exact asynchronous release boundary.</summary>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "DisposeOnUsingVariable",
        Justification = "Repeated owner and lease disposal verifies delayed shutdown and idempotency; scoped disposal still cleans up on assertion failure.")]
    public async Task ActiveLease_DefersCatalogShutdownAndBothDisposalsAreIdempotent()
    {
        var clipBytes = BuildUncompressedPlatformClip();
        using var fixture = WriteArchive(("anims/idle.ska.ps2", clipBytes));
        await using var catalog = new ArchiveAnimationCatalog();
        await catalog.LoadAsync(fixture.Path, 1, cancellationToken: TestContext.Current.CancellationToken);
        var probe = Assert.Single(catalog.Probes);
        await using var lease = catalog.AcquireLease();

        await catalog.DisposeAsync();
        await catalog.DisposeAsync();

        Assert.Equal(clipBytes, probe.Source.ReadBytes());

        await lease.DisposeAsync();
        await lease.DisposeAsync();

        AssertUnreadable(probe);
    }

    /// <summary>Verifies retained deferred archive reads and the exact asynchronous release boundary.</summary>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "DisposeOnUsingVariable",
        Justification = "Early owner disposal verifies acquisition rejection while an existing lease keeps the probe readable.")]
    public async Task AcquireLease_AfterDisposeIsRejectedEvenWhileExistingLeaseKeepsProbeAlive()
    {
        var clipBytes = BuildUncompressedPlatformClip();
        using var fixture = WriteArchive(("anims/idle.ska.ps2", clipBytes));
        await using var catalog = new ArchiveAnimationCatalog();
        await catalog.LoadAsync(fixture.Path, 1, cancellationToken: TestContext.Current.CancellationToken);
        var probe = Assert.Single(catalog.Probes);
        await using var existingLease = catalog.AcquireLease();

        await catalog.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => catalog.AcquireLease());
        Assert.Equal(clipBytes, probe.Source.ReadBytes());
    }

    /// <summary>Verifies retained deferred archive reads and the exact asynchronous release boundary.</summary>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "DisposeOnUsingVariable",
        Justification = "Owner disposal, repeated first-lease release, and final release verify reference counting and idempotent cleanup.")]
    public async Task MultipleLeases_KeepEveryProbeReadableUntilFinalLeaseEnds()
    {
        var firstBytes = BuildUncompressedPlatformClip(1f);
        var secondBytes = BuildUncompressedPlatformClip(2f);
        using var fixture = WriteArchive(
            ("anims/first.ska.ps2", firstBytes),
            ("anims/second.ska.ps2", secondBytes));
        await using var catalog = new ArchiveAnimationCatalog();
        await catalog.LoadAsync(fixture.Path, 1, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, catalog.Probes.Count);
        var probes = catalog.Probes.ToDictionary(
            static probe => probe.Source.EntryName,
            StringComparer.OrdinalIgnoreCase);
        await using var firstLease = catalog.AcquireLease();
        await using var secondLease = catalog.AcquireLease();

        await catalog.DisposeAsync();
        await firstLease.DisposeAsync();
        await firstLease.DisposeAsync();

        Assert.Equal(firstBytes, probes["first.ska.ps2"].Source.ReadBytes());
        Assert.Equal(secondBytes, probes["second.ska.ps2"].Source.ReadBytes());

        await secondLease.DisposeAsync();

        AssertUnreadable(probes["first.ska.ps2"]);
        AssertUnreadable(probes["second.ska.ps2"]);
    }

    /// <summary>Verifies retained deferred archive reads and the exact asynchronous release boundary.</summary>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "DisposeOnUsingVariable",
        Justification = "Early owner and lease disposal verify exactly when the nested archive probe becomes unreadable.")]
    public async Task NestedPreProbe_LeaseKeepsRootAndWeakBufferedChildAliveUntilRelease()
    {
        var clipBytes = BuildUncompressedPlatformClip();
        var nestedPre = BuildCompressedPreV3(("anims/nested.ska.ps2", clipBytes));
        using var fixture = WriteArchive(("packs/inner.pre", nestedPre));
        await using var catalog = new ArchiveAnimationCatalog();
        await catalog.LoadAsync(fixture.Path, 1, cancellationToken: TestContext.Current.CancellationToken);
        var probe = Assert.Single(catalog.Probes);
        var source = Assert.IsType<ArchiveAssetSource>(probe.Source);
        Assert.Equal(1, source.Backend.FileSystem.NestingDepth);
        await using var lease = catalog.AcquireLease();

        await catalog.DisposeAsync();

        Assert.Equal(clipBytes, probe.Source.ReadBytes());

        await lease.DisposeAsync();
        CollectWeakArchiveBuffers();

        AssertUnreadable(probe);
    }

    /// <summary>Root and final-lease cleanup retry only unfinished resources, keeping parents behind failed children.</summary>
    /// <param name="finalLease">Transfers final retirement from the catalog to an independently retained reader.</param>
    /// <param name="failRoot">Fails root cleanup instead of child cleanup.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task FailedRetirement_RetriesSameOwnerWithoutRepeatingSuccessfulChildren(bool finalLease, bool failRoot)
    {
        var order = new List<string>();
        var grandchild = new ArchiveAnimationCatalogTestArchive("grandchild", order);
        var child = new ArchiveAnimationCatalogTestArchive("child", order, failures: failRoot ? 0 : 1)
        {
            Entries = [new ArchiveEntry { Name = "grandchild.pre" }],
            OpenNested = _ => grandchild
        };
        var root = new ArchiveAnimationCatalogTestArchive("root", order, failures: failRoot ? 1 : 0)
        {
            Entries = [new ArchiveEntry { Name = "child.pre" }],
            OpenNested = _ => child
        };
        await using var catalog = new ArchiveAnimationCatalog(_ => ArchiveAssetBackend.TryBorrowLegacy(root));
        await catalog.LoadAsync("root.pre", 1, cancellationToken: TestContext.Current.CancellationToken);
        await using var lease = finalLease ? catalog.AcquireLease() : null;
        if (lease is not null)
        {
            await catalog.DisposeAsync();
            Assert.Empty(order);
        }
        var responsibleOwner = lease is null ? (IAsyncDisposable)catalog : lease;
        var failure = await Assert.ThrowsAsync<IOException>(async () => await responsibleOwner.DisposeAsync());
        Assert.Same(failRoot ? root.CleanupFailure : child.CleanupFailure, failure);
        string[] expectedFirst = failRoot ? ["grandchild", "child", "root"] : ["grandchild", "child"];
        Assert.Equal(expectedFirst, order);
        if (lease is not null)
        {
            await catalog.DisposeAsync();
            Assert.Equal(failRoot ? 3 : 2, order.Count);
        }
        await responsibleOwner.DisposeAsync();
        string[] expectedRetired = failRoot ? ["grandchild", "child", "root", "root"] :
            ["grandchild", "child", "child", "root"];
        Assert.Equal(expectedRetired, order);
        await responsibleOwner.DisposeAsync();
        Assert.Equal(4, order.Count);
    }

    /// <summary>Discovery failure preserves already opened children and does not poison independent cleanup retries.</summary>
    [Fact]
    public async Task FailedScan_RetainsOpenedChildAndAllowsCleanupRetry()
    {
        var order = new List<string>();
        var scanFailure = new InvalidDataException("Nested discovery failed.");
        var child = new ArchiveAnimationCatalogTestArchive("child", order, failures: 1);
        var root = new ArchiveAnimationCatalogTestArchive("root", order)
        {
            Entries = [new ArchiveEntry { Name = "child.pre" }, new ArchiveEntry { Name = "broken.pre" }],
            OpenNested = entry => entry.Name == "child.pre" ? child : throw scanFailure
        };
        await using var catalog = new ArchiveAnimationCatalog(_ => ArchiveAssetBackend.TryBorrowLegacy(root));
        Assert.Throws<InvalidOperationException>(() => catalog.AcquireLease());
        Assert.Same(scanFailure, await Assert.ThrowsAsync<InvalidDataException>(() => catalog.LoadAsync(
            "root.pre", 1, cancellationToken: TestContext.Current.CancellationToken)));
        Assert.Empty(catalog.Probes);
        Assert.Throws<InvalidOperationException>(() => catalog.AcquireLease());
        Assert.Empty(order);
        Assert.Same(child.CleanupFailure, await Assert.ThrowsAsync<IOException>(async () => await catalog.DisposeAsync()));
        Assert.Equal(["child"], order);
        await catalog.DisposeAsync();
        Assert.Equal(["child", "child", "root"], order);
    }

    /// <summary>Cancellation drains an in-flight nested opener and retains a child returned after cancellation.</summary>
    /// <param name="disposeDuringScan">Uses owner retirement, rather than the caller token, to cancel discovery.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanceledScan_DrainsWorkerAndSharesConcurrentRetirement(bool disposeDuringScan)
    {
        var order = new List<string>();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var child = new ArchiveAnimationCatalogTestArchive("child", order);
        var root = new ArchiveAnimationCatalogTestArchive("root", order)
        {
            Entries = [new ArchiveEntry { Name = "child.pre" }],
            OpenNested = _ =>
            {
                entered.SetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                return child;
            }
        };
        await using var catalog = new ArchiveAnimationCatalog(_ => ArchiveAssetBackend.TryBorrowLegacy(root));
        var loading = catalog.LoadAsync("root.pre", 1, cancellationToken: cancellation.Token);
        Task? retirement = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Throws<InvalidOperationException>(() => catalog.AcquireLease());
            var duplicate = Assert.Throws<InvalidOperationException>(() =>
            {
                _ = catalog.LoadAsync("other.pre", 1, cancellationToken: cancellation.Token);
            });
            Assert.Contains("already started", duplicate.Message, StringComparison.Ordinal);
            if (!disposeDuringScan) { await cancellation.CancelAsync(); }
            var firstDisposal = catalog.DisposeAsync();
            retirement = firstDisposal.AsTask();
            var concurrentDisposal = catalog.DisposeAsync();
            Assert.Same(retirement, concurrentDisposal.AsTask());
            Assert.False(retirement.IsCompleted);
            Assert.False(loading.IsCompleted);
            Assert.Empty(order);
            Assert.Throws<ObjectDisposedException>(() => catalog.AcquireLease());
            Assert.Throws<ObjectDisposedException>(() =>
            {
                _ = catalog.LoadAsync("other.pre", 1, cancellationToken: TestContext.Current.CancellationToken);
            });
        }
        finally
        {
            release.Set();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await loading);
            if (retirement is not null) { await retirement; }
        }
        Assert.Empty(catalog.Probes);
        Assert.Equal(["child", "root"], order);
        await catalog.DisposeAsync();
        Assert.Equal(["child", "root"], order);
    }

    /// <summary>Requires the original probe to fail after all archive ownership has retired.</summary>
    /// <param name="probe">The deferred probe whose backing archive was released.</param>
    private static void AssertUnreadable(AnimationProbe probe)
    {
        Assert.ThrowsAny<Exception>(() => probe.Source.ReadBytes());
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S1215",
        Justification = "Forced collection verifies that releasing a catalog lease releases its weakly held archive buffers.")]
    private static void CollectWeakArchiveBuffers()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
    }

    private static byte[] BuildUncompressedPlatformClip(float duration = 1f)
    {
        var data = new byte[0x20];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), SkaFile.FlagPlatform);
        BinaryPrimitives.WriteUInt32LittleEndian(
            data.AsSpan(8), BitConverter.SingleToUInt32Bits(duration));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 1);
        return data;
    }

    /// <summary>PRE v3 (0xABCD0003) with stored, uncompressed entries.</summary>
    private static byte[] BuildCompressedPreV3(params (string Name, byte[] Data)[] files)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0);
        writer.Write(0xABCD0003u);
        writer.Write(files.Length);

        foreach (var (name, data) in files)
        {
            var nameBytes = Encoding.ASCII.GetBytes(name + "\0");
            writer.Write(data.Length);
            writer.Write(0);
            writer.Write((short)nameBytes.Length);
            writer.Write((short)0);
            writer.Write(0u);
            writer.Write(nameBytes);
            writer.Write(data);
            writer.Write(new byte[(4 - data.Length % 4) % 4]);
        }

        var bytes = stream.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes, bytes.Length);
        return bytes;
    }

    private static ArchiveFixture WriteArchive(params (string Name, byte[] Data)[] files)
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"NsMultitool_AnimationCatalogLease_{Guid.NewGuid():N}.prx");
        File.WriteAllBytes(path, BuildCompressedPreV3(files));
        return new ArchiveFixture(path);
    }

    private sealed class ArchiveFixture(string path) : IDisposable
    {
        public string Path { get; } = path;

        public void Dispose()
        {
            if (File.Exists(Path))
            {
                File.Delete(Path);
            }
        }
    }
}
