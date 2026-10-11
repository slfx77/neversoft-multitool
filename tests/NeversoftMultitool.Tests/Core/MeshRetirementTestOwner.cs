namespace NeversoftMultitool.Tests.Core;

/// <summary>Records completed dependency order and supports explicit retries after transient release failures.</summary>
/// <param name="name">The dependency's diagnostic name.</param>
/// <param name="order">Receives successful releases only.</param>
/// <param name="failures">The number of initial failed disposal attempts.</param>
internal sealed class MeshRetirementTestOwner(string name, List<string> order, int failures = 0)
    : IDisposable, IAsyncDisposable
{
    /// <summary>Gets the exact transient failure reused by every configured unsuccessful release.</summary>
    internal IOException Failure { get; } = new("Prepared input release failed.");

    /// <summary>Gets the total number of attempted releases, including failed attempts.</summary>
    internal int Attempts { get; private set; }

    /// <summary>Releases this prerequisite only after its configured transient failures.</summary>
    /// <returns>The original failure or successful completion.</returns>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>Provides the same retryable resource contract as the synchronous DDX cursor and cache.</summary>
    /// <exception cref="IOException">The configured transient release failure has not yet cleared.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3877",
        Justification = "Injected resource-release failures verify source-last retirement and successful explicit retries.")]
    public void Dispose()
    {
        Attempts++;
        if (Attempts <= failures)
        {
            throw Failure;
        }
        order.Add(name);
    }
}
