// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.ArchiveFs;

namespace NeversoftMultitool;

/// <summary>Reads entry counts through the original PSX texture or WAD index reader.</summary>
internal sealed class FilesMemberCounts(FilesTextureRows textures)
{
    internal static bool CanRead(BrowseNode node) =>
        node.MemberCount is null && node.ChildState == BrowseChildState.NotLoaded &&
        (IsPsx(node) || IsWad(node));

    /// <summary>Reads one count without entering the container or retaining another archive scope.</summary>
    internal async Task<int?> ReadAsync(BrowseNode node, BrowseTree tree, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await using var lease = BrowseAssetSources.AcquireLease(node, tree);
        if (lease is null)
        {
            return null;
        }

        if (IsPsx(node))
        {
            var row = textures.Get(node, tree);
            return row is null ? null : await Task.Run(() =>
            {
                TextureContainerChildren.Ensure(row, token: token);
                token.ThrowIfCancellationRequested();
                return row.CachedChildren?.Count;
            }, token).ConfigureAwait(false);
        }

        return node.Origin switch
        {
            ArchiveEntryOrigin entry when tree.Holds(entry.Scope) =>
                entry.Scope.NestedOf(entry.FileSystem, entry.Entry)?.Entries.Count,
            SourceEntryOrigin loose when BrowseSourceFiles.PhysicalPath(tree.Snapshot.Source, loose) is { } path =>
                await Task.Run(() => CountWad(path, token), token).ConfigureAwait(false),
            _ => null
        };
    }

    private static bool IsPsx(BrowseNode node) =>
        (node.Media & BrowseMedia.Texture) != 0 && node.Name.EndsWith(".psx", StringComparison.OrdinalIgnoreCase);

    private static bool IsWad(BrowseNode node) =>
        (node.Media & BrowseMedia.Audio) == 0 && node.Name.EndsWith(".wad", StringComparison.OrdinalIgnoreCase)
        && BrowseNavigation.OpensAsArchive(node);

    private static int CountWad(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var archive = FileArchiveFileSystem.OpenWadWithListing(path);
        token.ThrowIfCancellationRequested();
        return archive.Entries.Count;
    }
}
