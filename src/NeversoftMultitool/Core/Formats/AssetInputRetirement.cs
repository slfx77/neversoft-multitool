using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats;

/// <summary>Projects known failed input markers into existing ordered, retryable resource ownership.</summary>
internal static class AssetInputRetirement
{
    private static readonly Lock RetirementGate = new();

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
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheKey);
        ArgumentNullException.ThrowIfNull(ownerStages);
        ArgumentNullException.ThrowIfNull(preparationKeys);
        lock (RetirementGate)
        {
            if (error.Data[cacheKey] is IAsyncDisposable cached)
            {
                return cached;
            }

            var failures = CollectFailures(error, preparationKeys);
            var resources = new HashSet<object>(ReferenceEqualityComparer.Instance);
            var owners = new List<IAsyncDisposable>();
            foreach (var stage in ownerStages)
            {
                ArgumentNullException.ThrowIfNull(stage);
                foreach (var failure in failures)
                {
                    foreach (var key in stage)
                    {
                        ArgumentNullException.ThrowIfNull(key);
                        AddMarker(failure.Data[key], resources, owners);
                    }
                }
            }

            if (owners.Count == 0)
            {
                return null;
            }

            var owner = new MediaInputOwner([.. owners]);
            error.Data[cacheKey] = owner;
            return owner;
        }
    }

    /// <summary>Collects the original failure, known preparation links and aggregate children without revisiting cycles.</summary>
    /// <param name="error">The original failure retained first.</param>
    /// <param name="preparationKeys">Known Data links visited in their declared order before aggregate children.</param>
    /// <returns>Failures in deterministic discovery order, preserving aggregate objects and their own markers.</returns>
    /// <exception cref="ArgumentNullException">A preparation marker key is null.</exception>
    private static List<Exception> CollectFailures(Exception error, IReadOnlyList<string> preparationKeys)
    {
        var failures = new List<Exception> { error };
        var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance) { error };
        for (var index = 0; index < failures.Count; index++)
        {
            var failure = failures[index];
            foreach (var key in preparationKeys)
            {
                ArgumentNullException.ThrowIfNull(key);
                if (failure.Data[key] is Exception preparation && visited.Add(preparation))
                {
                    failures.Add(preparation);
                }
            }

            if (failure is AggregateException aggregate)
            {
                foreach (var child in aggregate.InnerExceptions.Where(visited.Add))
                {
                    failures.Add(child);
                }
            }
        }
        return failures;
    }

    /// <summary>Admits a known synchronous or asynchronous resource or list, preserving order and reference identity.</summary>
    /// <param name="marker">The unchanged marker value; incompatible diagnostic values are ignored.</param>
    /// <param name="resources">Resource references already retained by an earlier marker.</param>
    /// <param name="owners">Owners and synchronous adapters in their required retirement order.</param>
    private static void AddMarker(object? marker, HashSet<object> resources, List<IAsyncDisposable> owners)
    {
        if (marker is IDisposable or IAsyncDisposable)
        {
            AddResource(marker, resources, owners);
        }
        else if (marker is IReadOnlyList<IDisposable> listed)
        {
            foreach (var item in listed)
            {
                AddResource(item, resources, owners);
            }
        }
        else if (marker is IReadOnlyList<IAsyncDisposable> asynchronous)
        {
            foreach (var item in asynchronous)
            {
                AddResource(item, resources, owners);
            }
        }
    }

    /// <summary>Retains one previously unseen owner or wraps its synchronous disposal without starting retirement.</summary>
    /// <param name="resource">The failed resource, or null for an absent list element.</param>
    /// <param name="resources">Resource references already admitted.</param>
    /// <param name="owners">Existing ordered adapters receiving this resource exactly once.</param>
    private static void AddResource(object? resource, HashSet<object> resources,
        List<IAsyncDisposable> owners)
    {
        if (resource is IDisposable synchronous && resources.Add(resource))
        {
            owners.Add(new ExploreArchiveOwner(synchronous));
        }
        else if (resource is IAsyncDisposable asynchronous && resources.Add(resource))
        {
            owners.Add(asynchronous);
        }
    }
}
