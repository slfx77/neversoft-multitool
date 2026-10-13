using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Tests.Core.Formats.Animation;
using NeversoftMultitool.Tests.Core.Formats.ArchiveFs;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Exercises catalog adoption of failed nested admission before parent archive retirement.</summary>
public sealed class CatalogAdmissionRetirementTests
{
    private static readonly byte[] Payload = [7, 19, 31];
    private static readonly string[] FirstPendingAttempt = ["pending"];
    private static readonly string[] FirstChildAttempt = ["pending", "pending", "child"];
    private static readonly string[] CompletedOrder = ["pending", "pending", "child", "child", "root"];
    private static readonly string[] FirstRootAttempt = ["root"];
    private static readonly string[] RetriedRoot = ["root", "root"];

    /// <summary>A real fragmented JAR read or cancellation keeps its original cursor ahead of the catalog root.</summary>
    /// <param name="route">The catalog entry point under test.</param>
    /// <param name="cancel">Whether cancellation interrupts the first fragment instead of an I/O error at the tail.</param>
    /// <returns>Discovery failure followed by explicit failed and successful retirement attempts.</returns>
    [Theory]
    [InlineData("animation", false)]
    [InlineData("animation", true)]
    [InlineData("rig", false)]
    [InlineData("rig", true)]
    [InlineData("script", false)]
    [InlineData("script", true)]
    public async Task ActualNestedCaptureRetainsCursorBeforeParent(string route, bool cancel)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var original = new IOException("Original nested member read failure.");
        var package = JarArchiveTests.Package(("asset.bin", Payload));
        using var input = new NestedJarCapturedInputTests.ObservedInput(package)
        {
            ReadFailure = cancel ? null : original,
            FailureOffset = 37,
            CloseFailures = 2,
            AfterRead = cancel ? cancellation.Cancel : null
        };
        var entry = new ArchiveEntry { Name = "child.jar", Size = package.Length };
        using var root = new NestedJarCapturedInputTests.StreamingParent([entry], _ => input);
        var animation = CreateAnimationCatalog(route, root);
        Exception? failure = null;
        try
        {
            failure = await CaptureFailureAsync(route, root, animation, cancellation.Token);
            var retained = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
            var owner = (IAsyncDisposable?)animation ?? retained;
            if (cancel)
            {
                var canceled = Assert.IsAssignableFrom<OperationCanceledException>(failure);
                Assert.Equal(root.LastOpenToken, canceled.CancellationToken);
                Assert.True(canceled.CancellationToken.IsCancellationRequested);
                Assert.Equal(17, input.BytesRead);
            }
            else
            {
                Assert.Same(original, failure);
                Assert.InRange(input.BytesRead, 37, 53);
            }
            Assert.Equal(1, root.OpenCalls);
            Assert.Equal(1, input.ReleaseAttempts);
            Assert.False(root.WasDisposed);

            Assert.Same(input.CloseFailure, await Assert.ThrowsAsync<IOException>(() => RetireOwnerAsync(owner)));
            Assert.False(root.WasDisposed);
            Assert.Equal(2, input.ReleaseAttempts);
            await owner.DisposeAsync();
            Assert.Equal(3, input.ReleaseAttempts);
            Assert.False(input.CanRead);
            Assert.True(root.WasDisposed);
            await retained.DisposeAsync();
            if (animation is not null) { await animation.DisposeAsync(); }
            Assert.Equal(3, input.ReleaseAttempts);
        }
        finally
        {
            await DrainAsync((IAsyncDisposable?)animation ??
                failure?.Data[StreamingMediaProcess.RetirementDataKey] as IAsyncDisposable);
        }
    }

    /// <summary>A never-published child prerequisite must retire before returned children, each successful stage only once.</summary>
    /// <param name="route">The catalog entry point under test.</param>
    /// <returns>Three explicit retirement attempts through the original catalog or failure owner.</returns>
    [Theory]
    [InlineData("animation")]
    [InlineData("rig")]
    [InlineData("script")]
    public async Task MarkedAdmissionPrecedesReturnedChildrenAndRoot(string route)
    {
        var releaseOrder = new List<string>();
        var prerequisite = new ArchiveAnimationCatalogTestArchive("pending", releaseOrder, failures: 1);
        var original = new IOException("Nested child never published.");
        original.Data["SeekableInputSnapshot.InputRetirement"] = new MediaInputOwner(new ExploreArchiveOwner(prerequisite));
        var child = new ArchiveAnimationCatalogTestArchive("child", releaseOrder, failures: 1)
        {
            Entries = [new ArchiveEntry { Name = "broken.jar" }],
            OpenNested = _ => throw original
        };
        var root = new ArchiveAnimationCatalogTestArchive("root", releaseOrder)
        {
            Entries = [new ArchiveEntry { Name = "child.pre" }],
            OpenNested = _ => child
        };
        var animation = CreateAnimationCatalog(route, root);
        try
        {
            var failure = await CaptureFailureAsync(route, root, animation, TestContext.Current.CancellationToken);
            Assert.Same(original, failure);
            var retained = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
            var owner = (IAsyncDisposable?)animation ?? retained;
            Assert.Empty(releaseOrder);
            Assert.Same(prerequisite.CleanupFailure, await Assert.ThrowsAsync<IOException>(() => RetireOwnerAsync(owner)));
            Assert.Equal(FirstPendingAttempt, releaseOrder);
            Assert.Same(child.CleanupFailure, await Assert.ThrowsAsync<IOException>(() => RetireOwnerAsync(owner)));
            Assert.Equal(FirstChildAttempt, releaseOrder);
            await owner.DisposeAsync();
            Assert.Equal(CompletedOrder, releaseOrder);
            await retained.DisposeAsync();
            if (animation is not null) { await animation.DisposeAsync(); }
            Assert.Equal(CompletedOrder, releaseOrder);
        }
        finally
        {
            await DrainAsync((IAsyncDisposable?)animation ??
                original.Data[StreamingMediaProcess.RetirementDataKey] as IAsyncDisposable);
        }
    }

    /// <summary>Ordinary failed discovery keeps its primary error even when immediate parent cleanup itself fails.</summary>
    /// <param name="route">One of the two synchronous catalog factories.</param>
    /// <returns>Explicit retry of the failed parent cleanup attached to the primary failure.</returns>
    [Theory]
    [InlineData("rig")]
    [InlineData("script")]
    public async Task ImmediateCleanupFailurePreservesOriginalAndRetryOwner(string route)
    {
        var releaseOrder = new List<string>();
        var original = new InvalidDataException("Original catalog discovery failure.");
        var root = new ArchiveAnimationCatalogTestArchive("root", releaseOrder, failures: 1)
        {
            Entries = [new ArchiveEntry { Name = "broken.jar" }],
            OpenNested = _ => throw original
        };
        try
        {
            var failure = await CaptureFailureAsync(route, root, null, TestContext.Current.CancellationToken);
            Assert.Same(original, failure);
            var key = route == "rig" ? "ArchiveSourceRigCatalog.DiscoveryCleanupFailure" : "ScriptArchiveCatalog.DiscoveryCleanupFailure";
            Assert.Same(root.CleanupFailure, failure.Data[key]);
            Assert.Equal(FirstRootAttempt, releaseOrder);
            var retained = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
            await retained.DisposeAsync();
            await retained.DisposeAsync();
            Assert.Equal(RetriedRoot, releaseOrder);
        }
        finally
        {
            await DrainAsync(original.Data[StreamingMediaProcess.RetirementDataKey] as IAsyncDisposable);
        }
    }

    /// <summary>Failed synchronous discovery retires its root without requiring the caller to pump continuations.</summary>
    /// <param name="route">One of the two synchronous catalog factories.</param>
    /// <returns>A separately timed worker completion, including its unchanged original discovery failure.</returns>
    [Theory]
    [InlineData("rig")]
    [InlineData("script")]
    public async Task SynchronousFailedDiscoveryDoesNotRequireContextPumping(string route)
    {
        var releaseOrder = new List<string>();
        var original = new InvalidDataException("Original failure on a nonpumping caller.");
        var root = new ArchiveAnimationCatalogTestArchive("root", releaseOrder)
        {
            Entries = [new ArchiveEntry { Name = "broken.jar" }],
            OpenNested = _ => throw original
        };
        var cancellationToken = TestContext.Current.CancellationToken;
        var completion = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = new NonPumpingContext();
        var worker = new Thread(() =>
        {
            Exception? failure = null;
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                using var catalog = OpenSynchronousCatalog(route, root, cancellationToken);
            }
            catch (Exception error)
            {
                failure = error;
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(null);
                completion.SetResult(failure);
            }
        }) { IsBackground = true };
        // The deliberate no-pump context owns no external handles; a regression cannot hang the test host.
        worker.UnsafeStart();
        var observed = await completion.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Same(original, observed);
        Assert.Equal(FirstRootAttempt, releaseOrder);
        Assert.Equal(0, context.Posts);
    }

    /// <summary>Creates the asynchronous catalog before failure so its public retirement path remains observable.</summary>
    /// <param name="route">The selected catalog entry point.</param>
    /// <param name="root">The owned root returned by the existing opener seam.</param>
    /// <returns>The animation owner, or null for synchronous factories.</returns>
    private static ArchiveAnimationCatalog? CreateAnimationCatalog(string route, IArchiveFileSystem root)
        => route == "animation" ? new ArchiveAnimationCatalog(_ => ArchiveAssetBackend.TryBorrowLegacy(root)) : null;

    /// <summary>Invokes real catalog discovery without replacing its nested admission or ownership implementation.</summary>
    /// <param name="route">The selected catalog entry point.</param>
    /// <param name="root">The root transferred to production discovery.</param>
    /// <param name="animation">The pre-created animation catalog when that route is selected.</param>
    /// <param name="cancellationToken">The request token passed unchanged into the chosen public operation.</param>
    /// <returns>The exact failure exposed by the production catalog.</returns>
    private static async Task<Exception> CaptureFailureAsync(string route, IArchiveFileSystem root,
        ArchiveAnimationCatalog? animation, CancellationToken cancellationToken)
    {
        var failure = await Record.ExceptionAsync(async () =>
        {
            switch (route)
            {
                case "animation":
                    await animation!.LoadAsync(root.DisplayPath, 1, cancellationToken: cancellationToken);
                    break;
                case "rig":
                case "script":
                {
                    using var catalog = OpenSynchronousCatalog(route, root, cancellationToken);
                    break;
                }
                default:
                    throw new InvalidOperationException($"Unknown catalog test route: {route}");
            }
        });
        return Assert.IsAssignableFrom<Exception>(failure);
    }

    /// <summary>Transfers the same original root through the selected synchronous production factory.</summary>
    /// <param name="route">The source-rig or script catalog route.</param>
    /// <param name="root">The owned original root.</param>
    /// <param name="cancellationToken">The request token supplied to nested admission.</param>
    /// <returns>The successful catalog owner; these failure fixtures expect the original error instead.</returns>
    private static IDisposable OpenSynchronousCatalog(string route, IArchiveFileSystem root,
        CancellationToken cancellationToken)
        => route switch
        {
            "rig" => ArchiveSourceRigCatalog.Open(ArchiveAssetBackend.TryBorrowLegacy(root)!,
                ArchiveSourceRigCatalog.IsCandidateEntryName, cancellationToken),
            "script" => ScriptArchiveCatalog.Open(root, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };

    /// <summary>Awaits one fresh cleanup attempt so failure assertions each consume its ValueTask once.</summary>
    /// <param name="owner">The same production owner whose failed attempt remains retryable.</param>
    /// <returns>The original completion or cleanup failure from this attempt.</returns>
    private static async Task RetireOwnerAsync(IAsyncDisposable owner) => await owner.DisposeAsync();

    /// <summary>Drains at most the two deterministic fixture cleanup failures even after an earlier assertion fails.</summary>
    /// <param name="owner">The existing production retry owner, never a replacement ownership implementation.</param>
    /// <returns>Retirement completion; persistent or unexpected failures still escape.</returns>
    private static async Task DrainAsync(IAsyncDisposable? owner)
    {
        if (owner is null) { return; }
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await owner.DisposeAsync();
                return;
            }
            catch (IOException) when (attempt < 2)
            {
                // Each fixture has at most two deliberate unsuccessful stages remaining.
            }
        }
    }

    /// <summary>Records posted work without executing it, exposing synchronous waits that capture their caller.</summary>
    private sealed class NonPumpingContext : SynchronizationContext
    {
        private int _posts;
        internal int Posts => _posts;

        /// <inheritdoc />
        public override void Post(SendOrPostCallback d, object? state) => Interlocked.Increment(ref _posts);
    }
}
