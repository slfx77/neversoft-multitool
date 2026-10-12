using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats;

/// <summary>Projects known failed input markers into existing ordered, retryable resource ownership.</summary>
internal static class AssetInputRetirement
{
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
}
