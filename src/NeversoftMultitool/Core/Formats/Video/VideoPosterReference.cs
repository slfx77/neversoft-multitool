using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Maps original video entries to the retained Explore source without opening or renaming them.</summary>
internal static class VideoPosterReference
{
    /// <summary>Admits only a matching loose file or an original entry owned by the selected archive.</summary>
    /// <param name="source">The source retained by the caller's browser lease.</param>
    /// <param name="asset">The original operation entry, independent of its display or sort position.</param>
    /// <param name="relativePath">The logical path retained by the browser entry.</param>
    /// <param name="cartridgeOwner">The retained folder scan when the asset is a DS cartridge member.</param>
    /// <returns>The complete reference, or null for a foreign entry, invalid path or unsupported source.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="ObjectDisposedException">An archive source has already been retired.</exception>
    /// <exception cref="InvalidOperationException">An original archive entry was renamed after its source captured the table.</exception>
    internal static AssetReference? TryCreate(IAssetSource source, AssetSource asset, string relativePath,
        ExploreSourceLifetime? cartridgeOwner = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(relativePath);
        try
        {
            var path = AssetPath.Normalize(relativePath);
            if (path.Length == 0)
            {
                return null;
            }
            if (cartridgeOwner is not null)
            {
                if (source is not FolderAssetSource || !ReferenceEquals(source, cartridgeOwner.Snapshot.Source) ||
                    asset is not ArchiveAssetSource movie || movie.Backend.Type != ArchiveAssetType.Nds ||
                    !source.PathComparer.Equals(path, VideoCartridgeMovies.RelativePath(source, movie)))
                {
                    return null;
                }

                return cartridgeOwner.GetReference(movie);
            }
            if (source is ExploreArchiveSource archive && asset is ArchiveAssetSource archived)
            {
                if (!archive.Owns(archived))
                {
                    return null;
                }
                var reference = archive.GetReference(archived);
                return source.PathComparer.Equals(reference.Path, path) ? reference : null;
            }
            if (source is FolderAssetSource && asset is FileSystemAssetSource file)
            {
                var root = new Uri(source.Id).LocalPath;
                var actual = AssetPath.Normalize(Path.GetRelativePath(root, Path.GetFullPath(file.FileSystemPath)));
                return source.PathComparer.Equals(actual, path) ? new AssetReference(source.Id, actual) : null;
            }
            return null;
        }
        catch (ArgumentException) { return null; }
    }
}
