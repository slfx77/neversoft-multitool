using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Tests.Core.Formats.Animation;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Exercises explicit cleanup retries of successfully opened synchronous catalogs.</summary>
public sealed class CatalogDisposalRetirementTests
{
    private static readonly string[][] FirstAttempt = [["last"], ["last", "first"], ["last", "first", "root"]];
    private static readonly string[][] CompletedAttempts =
        [["last", "last", "first", "root"], ["last", "first", "first", "root"], ["last", "first", "root", "root"]];

    /// <summary>A failed original archive blocks later owners and retry never repeats an already completed child.</summary>
    /// <param name="route">The source-rig or script catalog.</param>
    /// <param name="failureStage">The last child, first child or root disposal that fails once.</param>
    [Theory]
    [InlineData("rig", 0)]
    [InlineData("rig", 1)]
    [InlineData("rig", 2)]
    [InlineData("script", 0)]
    [InlineData("script", 1)]
    [InlineData("script", 2)]
    public void FailedDisposalResumesAtOriginalArchive(string route, int failureStage)
    {
        var released = new List<string>();
        var fixture = OpenFixture(route, failureStage, released, null, TestContext.Current.CancellationToken);
        try
        {
            var candidates = CandidateNames(fixture.Catalog);
            Assert.Equal(2, candidates.Length);
            Assert.Empty(released);
            Assert.Same(fixture.Failure, Assert.Throws<IOException>(fixture.Catalog.Dispose));
            Assert.Equal(FirstAttempt[failureStage], released);
            Assert.Equal(candidates, CandidateNames(fixture.Catalog));

            fixture.Catalog.Dispose();
            Assert.Equal(CompletedAttempts[failureStage], released);
            fixture.Catalog.Dispose();
            Assert.Equal(CompletedAttempts[failureStage], released);
            Assert.Equal(candidates, CandidateNames(fixture.Catalog));
        }
        finally
        {
            Drain(fixture.Catalog);
        }
    }

    /// <summary>Reentrant child cleanup and explicit retry finish even when the synchronous caller never pumps its context.</summary>
    /// <param name="route">The source-rig or script catalog.</param>
    /// <returns>A separately bounded worker completion; no archive fixture holds external handles.</returns>
    [Theory]
    [InlineData("rig")]
    [InlineData("script")]
    public async Task ReentrantDisposalAndRetryDoNotRequireContextPumping(string route)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            var context = new NonPumpingContext();
            Exception? failure = null;
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                ExerciseReentrantDisposal(route, cancellationToken);
            }
            catch (Exception error)
            {
                failure = error;
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(null);
                if (failure is null) { completion.SetResult(context.Posts); }
                else { completion.SetException(failure); }
            }
        }) { IsBackground = true };
        worker.UnsafeStart();
        Assert.Equal(0, await completion.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    /// <summary>Invokes the same catalog from inside a failed child close before retrying the outer operation.</summary>
    /// <param name="route">The selected synchronous catalog.</param>
    /// <param name="cancellationToken">The admission token captured before creating the worker.</param>
    private static void ExerciseReentrantDisposal(string route, CancellationToken cancellationToken)
    {
        var released = new List<string>();
        IDisposable? catalog = null;
        var fixture = OpenFixture(route, 0, released, () => catalog!.Dispose(), cancellationToken);
        catalog = fixture.Catalog;
        try
        {
            Assert.Same(fixture.Failure, Assert.Throws<IOException>(catalog.Dispose));
            Assert.Equal(FirstAttempt[0], released);
            catalog.Dispose();
            catalog.Dispose();
            Assert.Equal(CompletedAttempts[0], released);
        }
        finally
        {
            Drain(catalog);
        }
    }

    /// <summary>Opens a real catalog over three observable original archives and two deferred candidates.</summary>
    /// <param name="route">The selected synchronous catalog.</param>
    /// <param name="failureStage">The reverse-order archive whose first close fails.</param>
    /// <param name="released">Original-instance disposal observations.</param>
    /// <param name="onLastDispose">Optional reentrant callback for the last-opened child.</param>
    /// <param name="cancellationToken">The existing request token supplied to production discovery.</param>
    /// <returns>The successfully opened owner and exact injected cleanup exception.</returns>
    private static (IDisposable Catalog, IOException Failure) OpenFixture(string route, int failureStage,
        List<string> released, Action? onLastDispose, CancellationToken cancellationToken)
    {
        var suffix = route == "rig" ? ".ske" : ".qb.ps2";
        var last = new ArchiveAnimationCatalogTestArchive("last", released, failureStage == 0 ? 1 : 0)
        {
            OnDispose = onLastDispose
        };
        var first = new ArchiveAnimationCatalogTestArchive("first", released, failureStage == 1 ? 1 : 0)
        {
            Entries = [new ArchiveEntry { Name = "child" + suffix }]
        };
        var root = new ArchiveAnimationCatalogTestArchive("root", released, failureStage == 2 ? 1 : 0)
        {
            Entries = [new ArchiveEntry { Name = "first.pre" }, new ArchiveEntry { Name = "last.pre" },
                new ArchiveEntry { Name = "root" + suffix }],
            OpenNested = entry => entry.Name switch { "first.pre" => first, "last.pre" => last, _ => null }
        };
        IDisposable catalog = route switch
        {
            "rig" => ArchiveSourceRigCatalog.Open(ArchiveAssetBackend.TryBorrowLegacy(root)!,
                ArchiveSourceRigCatalog.IsCandidateEntryName, cancellationToken),
            "script" => ScriptArchiveCatalog.Open(root, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };
        var failure = failureStage switch
        {
            0 => last.CleanupFailure,
            1 => first.CleanupFailure,
            2 => root.CleanupFailure,
            _ => throw new ArgumentOutOfRangeException(nameof(failureStage))
        };
        return (catalog, failure);
    }

    /// <summary>Observes deferred result metadata without reading or reopening any candidate source.</summary>
    /// <param name="catalog">The successfully published catalog, including after attempted retirement.</param>
    /// <returns>The original ordered candidate display names.</returns>
    private static string[] CandidateNames(IDisposable catalog)
        => catalog switch
        {
            ArchiveSourceRigCatalog rig => rig.Candidates.Select(static item => item.DisplayName).ToArray(),
            ScriptArchiveCatalog script => script.Candidates.Select(static item => item.DisplayName).ToArray(),
            _ => throw new ArgumentOutOfRangeException(nameof(catalog))
        };

    /// <summary>Completes fixture cleanup even if an assertion failed before consuming its one deliberate close failure.</summary>
    /// <param name="catalog">The original public retry owner.</param>
    private static void Drain(IDisposable catalog)
    {
        try { catalog.Dispose(); }
        catch (IOException) { catalog.Dispose(); }
    }

    /// <summary>Records captured continuations without executing them, exposing synchronous deadlocks.</summary>
    private sealed class NonPumpingContext : SynchronizationContext
    {
        private int _posts;
        internal int Posts => _posts;

        /// <inheritdoc />
        public override void Post(SendOrPostCallback d, object? state) => Interlocked.Increment(ref _posts);
    }
}
