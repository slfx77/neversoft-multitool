namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Adapts synchronous archive or dependent resource cleanup without swallowing a failed retirement attempt.</summary>
/// <param name="resource">A nested filesystem or dependent resource owned by the Explore scan, never its borrowed root.</param>
internal sealed class ExploreArchiveOwner(IDisposable resource) : IAsyncDisposable
{
    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        resource.Dispose();
        return ValueTask.CompletedTask;
    }
}
