using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats;

/// <summary>Projects known failed input markers into existing ordered, retryable resource ownership.</summary>
internal static class AssetInputRetirement
{
    private static readonly IReadOnlyList<IReadOnlyList<string>> AdmissionRetirementStages =
        [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]];

    /// <summary>Retains marked input prerequisites without disposing them or replacing their original failure.</summary>
    /// <param name="error">The completed failure whose known markers identify resources requiring retirement.</param>
    /// <param name="cacheKey">The caller's existing Data key for one cached projected owner.</param>
    /// <param name="ownerStages">Marker groups visited in stage order, then failure order, then key order.</param>
    /// <param name="preparationKeys">Known Data keys linking retained preparation failures.</param>
    /// <returns>The cached owner, or null when no recognized disposable marker exists.</returns>
    /// <exception cref="ArgumentNullException">A failure, marker collection, stage or marker key is null.</exception>
    /// <exception cref="ArgumentException">The cache key is empty or whitespace.</exception>
    /// <remarks>
    /// Known preparation links and aggregate children are visited once by reference identity. Synchronous and
    /// asynchronous markers and lists preserve their declared order; repeated resources are retained once.
    /// Resources implementing both interfaces retain the existing synchronous disposal route.
    /// Lookup does not dispose resources or alter existing markers. The caller must retain this owner before
    /// its original borrowed source lease and retry retirement explicitly after all readers have drained.
    /// Call only after the failure's known markers have been fully published. One owner is cached per original
    /// exception; later marker additions are not incorporated, and distinct exceptions do not share the cache.
    /// </remarks>
    internal static IAsyncDisposable? GetRetirement(Exception error, string cacheKey,
        IReadOnlyList<IReadOnlyList<string>> ownerStages, IReadOnlyList<string> preparationKeys)
        => MediaInputRetirement.GetRetirement(error, cacheKey, ownerStages, preparationKeys,
            static resource => new ExploreArchiveOwner(resource));

    /// <summary>Retains failed admission ahead of its source owners, preserving the original error and cleanup retry.</summary>
    /// <param name="error">The original admission or discovery failure whose markers have finished publishing.</param>
    /// <param name="resources">Owned resources already ordered from dependent children to their parents.</param>
    /// <param name="diagnosticPrefix">The caller's stable prefix for cached admission retirement and secondary cleanup keys.</param>
    /// <remarks>Marked admission has already attempted cleanup and is retained for explicit retry. Unmarked
    /// failures retire resources synchronously; unsuccessful cleanup is attached to the original error.
    /// Context-bound callers run only retirement on the default scheduler so Shared's yielded continuation
    /// can complete without pumping the blocked caller. Successful releases remain recorded by MediaInputOwner.</remarks>
    internal static void RetireFailedAdmission(Exception error, IAsyncDisposable[] resources, string diagnosticPrefix)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentException.ThrowIfNullOrWhiteSpace(diagnosticPrefix);
        var inputs = new MediaInputOwner(resources);
        var pending = GetRetirement(error, diagnosticPrefix + ".AdmissionRetirement", AdmissionRetirementStages, []);
        if (pending is not null)
        {
            error.Data[StreamingMediaProcess.RetirementDataKey] = new MediaInputOwner(pending, inputs);
            return;
        }
        try
        {
            RetireOwner(inputs);
        }
        catch (Exception cleanup)
        {
            error.Data[diagnosticPrefix + ".DiscoveryCleanupFailure"] = cleanup;
            error.Data[StreamingMediaProcess.RetirementDataKey] = inputs;
        }
    }

    /// <summary>Completes one ordered cleanup attempt without requiring the synchronous caller to pump continuations.</summary>
    /// <param name="owner">The retained Shared owner whose unfinished stage remains retryable after failure.</param>
    /// <remarks>Only cleanup is queued when a nondefault context or scheduler requires it. The same original
    /// cleanup error escapes; this method neither replaces the owner nor automatically retries it.</remarks>
    internal static void RetireOwner(MediaInputOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (SynchronizationContext.Current is null && TaskScheduler.Current == TaskScheduler.Default)
        {
            RetireOwnerAsync(owner).GetAwaiter().GetResult();
        }
        else
        {
            Task.Run(() => RetireOwnerAsync(owner)).GetAwaiter().GetResult();
        }
    }

    /// <summary>Awaits one fresh retirement attempt without consuming its ValueTask more than once.</summary>
    /// <param name="owner">The same ordered owner retained when cleanup fails.</param>
    /// <returns>Completion of this attempt; unfinished prerequisites remain available for retry.</returns>
    private static async Task RetireOwnerAsync(MediaInputOwner owner)
        => await owner.DisposeAsync().ConfigureAwait(false);
}
