// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool;

/// <summary>Prepares PSX texture and WAD archive rows through the ordinary Assets listing route.</summary>
internal sealed class FilesMemberListing(FilesTextureRows textures)
{
    internal static bool CanList(BrowseNode node) =>
        node.MemberCount is null && node.ChildState is BrowseChildState.NotLoaded or BrowseChildState.Loaded &&
        (IsPsx(node) || IsWad(node));

    internal async Task<int> ListAsync(BrowseNode node, BrowseTree tree, CancellationToken token)
    {
        var originalKind = node.Kind;
        await FilesNavigation.LoadAsync(tree, node, null, token);
        token.ThrowIfCancellationRequested();

        if (node.ChildState == BrowseChildState.Loaded)
        {
            return IsPsx(node) ? node.Children.Count : await Task.Run(() =>
                FilesListing.Build(node, true, token).Count(static entry => !entry.IsFolder), token);
        }
        if (BrowseNavigation.ReportsFailure(node))
        {
            // An explicit open can retry and show the ordinary error.
            node.Kind = originalKind;
            node.SetPending(BrowseChildState.NotLoaded);
            return 0;
        }

        // A PSX with one texture stays a file, while its cached list still records the count.
        return IsPsx(node) ? textures.Get(node, tree)?.CachedChildren?.Count ?? 0 : 0;
    }

    private static bool IsPsx(BrowseNode node) =>
        node.MemberProvider is not null && (node.Media & BrowseMedia.Texture) != 0 &&
        node.Name.EndsWith(".psx", StringComparison.OrdinalIgnoreCase);

    private static bool IsWad(BrowseNode node) =>
        (node.Media & BrowseMedia.Audio) == 0 && node.Name.EndsWith(".wad", StringComparison.OrdinalIgnoreCase) &&
        (node.Kind == BrowseNodeKind.Archive || BrowseNavigation.OpensAsArchive(node));
}
