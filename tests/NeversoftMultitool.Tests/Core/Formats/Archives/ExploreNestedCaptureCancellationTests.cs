using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.ArchiveFs;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Exercises real bounded nested-JAR capture through both Explore admission routes and independent job leases.</summary>
public sealed class ExploreNestedCaptureCancellationTests
{
    private static readonly byte[] Payload = [7, 19, 31, 43, 55];

    /// <summary>Request and generation cancellation interrupt an actual source copy while retaining failed original cleanup.</summary>
    /// <param name="throughBackend">Uses the legacy adapter route rather than the complete filesystem route.</param>
    /// <param name="replaceSource">Cancels by replacing the browsing generation rather than canceling the request.</param>
    /// <param name="failClose">Makes the original cursor's first retirement fail and requires one explicit retry.</param>
    /// <returns>Completion after the bounded copy worker and any retained original owner drain.</returns>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    public async Task CancellationDuringCaptureRetainsOriginalOwnership(bool throughBackend, bool replaceSource,
        bool failClose)
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        var package = JarArchiveTests.Package(("asset.bin", Payload));
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var input = new NestedJarCapturedInputTests.ObservedInput(package)
        {
            CloseFailures = failClose ? 1 : 0,
            AfterRead = () =>
            {
                entered.Set();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            }
        };
        var entry = new ArchiveEntry { Name = "child.jar", Size = package.Length };
        var parent = new NestedJarCapturedInputTests.StreamingParent([entry], _ => input);
        var source = new ExploreArchiveSource(Path.Combine(fixture.DirectoryPath, "outer.pre"), parent);
        await using var session = new BrowserSession();
        await session.ReplaceAsync(source, TestContext.Current.CancellationToken);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var backend = lifetime.BorrowArchive();
        Assert.NotNull(backend);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var opening = Task.Run(() => Open(lifetime, backend, entry, throughBackend, request.Token),
            TestContext.Current.CancellationToken);
        try
        {
            try
            {
                Assert.True(entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                if (replaceSource)
                {
                    await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), TestContext.Current.CancellationToken);
                    Assert.False(request.IsCancellationRequested);
                }
                else
                {
                    await request.CancelAsync();
                    Assert.False(lifetime.Snapshot.CancellationToken.IsCancellationRequested);
                }
                Assert.False(parent.WasDisposed);
            }
            finally
            {
                release.Set();
            }

            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await opening.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.True(parent.LastOpenToken.IsCancellationRequested);
            Assert.Equal(parent.LastOpenToken, failure.CancellationToken);
            Assert.InRange(input.BytesRead, 1, 17);
            Assert.InRange(input.MaximumRequest, 1, 64 * 1024);
            Assert.Equal(1, input.ReleaseAttempts);
            Assert.False(parent.WasDisposed);
            Assert.Same(parent, source.BorrowFileSystem());
            if (failClose)
            {
                Assert.Same(input.CloseFailure, failure.Data["JarArchiveFileSystem.NestedCleanupFailure"]);
                Assert.True(input.CanRead);
            }
            else
            {
                Assert.False(input.CanRead);
                Assert.Null(failure.Data[StreamingMediaProcess.RetirementDataKey]);
            }
        }
        finally
        {
            release.Set();
            await DrainOpeningAsync(opening);
        }
        Assert.Equal(failClose ? 2 : 1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
        if (!replaceSource)
        {
            await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), TestContext.Current.CancellationToken);
        }
        Assert.False(parent.WasDisposed);
        await RetireAsync(lifetime);
        Assert.True(parent.WasDisposed);
    }

    /// <summary>A successful capture belongs to the admitted job after both admission tokens are canceled.</summary>
    /// <param name="throughBackend">Uses the compatibility backend admission route.</param>
    /// <returns>Completion after the independent job lease retires the child and original source.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdmittedChildSurvivesRequestAndGenerationCancellation(bool throughBackend)
    {
        using var fixture = new ExploreArchiveOwnershipFixture();
        var package = JarArchiveTests.Package(("asset.bin", Payload));
        using var input = new NestedJarCapturedInputTests.ObservedInput(package);
        var entry = new ArchiveEntry { Name = "child.jar", Size = package.Length };
        var parent = new NestedJarCapturedInputTests.StreamingParent([entry], _ => input);
        var source = new ExploreArchiveSource(Path.Combine(fixture.DirectoryPath, "outer.pre"), parent);
        await using var session = new BrowserSession();
        await session.ReplaceAsync(source, TestContext.Current.CancellationToken);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var backend = lifetime.BorrowArchive();
        Assert.NotNull(backend);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var child = Open(lifetime, backend, entry, throughBackend, request.Token);
        Assert.NotNull(child);
        var member = child.FindByPath("asset.bin");
        Assert.NotNull(member);
        lifetime.CompleteScan();
        await using var job = lifetime.AcquireLease();

        await request.CancelAsync();
        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), TestContext.Current.CancellationToken);
        await RetireAsync(lifetime);

        Assert.True(request.IsCancellationRequested);
        Assert.True(lifetime.Snapshot.CancellationToken.IsCancellationRequested);
        Assert.False(parent.LastOpenToken.IsCancellationRequested);
        Assert.False(parent.WasDisposed);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.Equal(Payload, child.ReadEntry(member));
        using (var cursor = child.OpenRead(member, TestContext.Current.CancellationToken))
        {
            var actual = new byte[Payload.Length];
            await cursor.ReadExactlyAsync(actual, TestContext.Current.CancellationToken);
            Assert.Equal(Payload, actual);
            Assert.Equal(-1, cursor.ReadByte());
        }
        await RetireAsync(job);
        Assert.True(parent.WasDisposed);
        Assert.Throws<ObjectDisposedException>(() => child.ReadEntry(member));
    }

    /// <summary>Calls one production Explore route without replacing its nested opener.</summary>
    /// <param name="lifetime">The source owner performing admission.</param>
    /// <param name="backend">The original borrowed root backend.</param>
    /// <param name="entry">The selected original child occurrence.</param>
    /// <param name="throughBackend">Selects the compatibility adapter route.</param>
    /// <param name="cancellationToken">The request token supplied to Explore.</param>
    /// <returns>The child filesystem owned by the lifetime, or null after ordinary format rejection.</returns>
    private static IArchiveFileSystem? Open(ExploreSourceLifetime lifetime, ArchiveAssetBackend backend,
        ArchiveEntry entry, bool throughBackend, CancellationToken cancellationToken)
        => throughBackend
            ? lifetime.OpenNested(backend, entry, cancellationToken)?.FileSystem
            : lifetime.OpenNested(backend.FileSystem, entry, cancellationToken);

    /// <summary>Drains the copy before owner teardown even when cancellation or an assertion skipped failure inspection.</summary>
    /// <param name="opening">The existing worker, whose normal result or failure is asserted by the test body.</param>
    /// <returns>Completion after the worker and any marked failed source retirement finish.</returns>
    private static async Task DrainOpeningAsync(Task<IArchiveFileSystem?> opening)
    {
        try
        {
#pragma warning disable xUnit1051 // Cleanup must finish after test cancellation before its borrowed input and source owners retire.
            await opening.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
#pragma warning restore xUnit1051
        }
        catch (Exception failure) when (failure is not TimeoutException)
        {
            if (failure.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable pending)
            {
                await RetireAsync(pending);
            }
        }
    }

    /// <summary>Consumes one explicit retirement attempt through an ordinary Task boundary.</summary>
    /// <param name="owner">The existing retryable resource or lease.</param>
    /// <returns>Completion of that one retirement attempt.</returns>
    private static async Task RetireAsync(IAsyncDisposable owner) => await owner.DisposeAsync();
}
