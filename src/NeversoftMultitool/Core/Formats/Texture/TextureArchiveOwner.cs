using NeversoftMultitool.Core.Formats.ArchiveFs;

namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Adapts synchronous nested archive cleanup without swallowing a failed retirement attempt.</summary>
/// <param name="fileSystem">A nested filesystem owned by the texture scan, never its borrowed root.</param>
internal sealed class TextureArchiveOwner(IArchiveFileSystem fileSystem) : IAsyncDisposable
{
    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        fileSystem.Dispose();
        return ValueTask.CompletedTask;
    }
}
