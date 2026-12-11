// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     What Files lists at a level, through Shared's folder listing: the level's own files, then with Include
///     subfolders the files of its subfolders. Archives stay one row. Also gives each row's folder relative to the
///     level for the Folder column, and the type filter census.
/// </summary>
/// <remarks>Reads the tree only, so it runs on a worker while the tree is shown.</remarks>
internal static class FilesListing
{
    private static readonly Func<BrowseNode, IReadOnlyList<BrowseNode>> ChildrenOf = static node => node.Children;
    private static readonly Func<BrowseNode, bool> IsFolder = static node => node.IsFolder;
    private static readonly Func<BrowseNode, BrowseNode?> ParentOf = static node => node.Parent;

    /// <summary>Builds everything a level shows in one pass off the UI thread.</summary>
    /// <param name="level">The level shown.</param>
    /// <param name="includeSubfolders">Whether files of subfolders are listed.</param>
    /// <param name="cancellationToken">Stops a long listing.</param>
    /// <returns>The rows, their folders, the census and whether Include subfolders applies here.</returns>
    /// <exception cref="ArgumentNullException">The level is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    public static FilesLevelListing Create(BrowseNode level, bool includeSubfolders,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(level);
        var nodes = Build(level, includeSubfolders, cancellationToken);
        var folders = Folders(level, nodes, cancellationToken);
        var options = BrowseTypeIds.Census(nodes, cancellationToken);
        return new FilesLevelListing(level, includeSubfolders, nodes, folders, options, HasSubfolder(level));
    }

    /// <summary>The file rows of a level in display order. Folders are shown in the tree and location shortcuts.</summary>
    /// <param name="level">The level shown.</param>
    /// <param name="includeSubfolders">Whether files of subfolders are listed.</param>
    /// <param name="cancellationToken">Stops a long listing.</param>
    /// <returns>A new array; the level itself is never listed.</returns>
    /// <exception cref="ArgumentNullException">The level is null.</exception>
    public static BrowseNode[] Build(BrowseNode level, bool includeSubfolders,
        CancellationToken cancellationToken = default) =>
        Array.FindAll(BrowserFolderListing.Build(level, ChildrenOf, IsFolder, includeSubfolders, cancellationToken),
            static node => !node.IsFolder);

    /// <summary>Whether Include subfolders changes what a level lists: it has a folder child.</summary>
    /// <param name="level">The level shown.</param>
    /// <returns>True when the check box is shown.</returns>
    /// <exception cref="ArgumentNullException">The level is null.</exception>
    public static bool HasSubfolder(BrowseNode level) =>
        BrowserFolderListing.HasSubfolder(level, ChildrenOf, IsFolder);

    /// <summary>Whether a level lists a node, for keeping a selection across a change of Include subfolders.</summary>
    /// <param name="level">The level shown.</param>
    /// <param name="node">Any node of the same tree.</param>
    /// <param name="includeSubfolders">Whether files of subfolders are listed.</param>
    /// <returns>True when the node is one of the level's rows.</returns>
    /// <exception cref="ArgumentNullException">The level or node is null.</exception>
    public static bool IsListed(BrowseNode level, BrowseNode node, bool includeSubfolders) =>
        BrowserFolderListing.IsListed(level, node, ParentOf, IsFolder, includeSubfolders) && !node.IsFolder;

    /// <summary>Each row's folder relative to the level: empty for the level's own children, else "sub/folder".</summary>
    /// <param name="level">The level shown.</param>
    /// <param name="listing">The level's rows.</param>
    /// <param name="cancellationToken">Stops a long listing.</param>
    /// <returns>One folder text per row, in row order; rows of the same folder share one string.</returns>
    /// <exception cref="ArgumentNullException">The level or listing is null.</exception>
    public static string[] Folders(BrowseNode level, IReadOnlyList<BrowseNode> listing,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(level);
        ArgumentNullException.ThrowIfNull(listing);
        var known = new Dictionary<BrowseNode, string>(ReferenceEqualityComparer.Instance) { [level] = string.Empty };
        var folders = new string[listing.Count];
        for (var index = 0; index < folders.Length; index++)
        {
            if (index % 4096 == 4095)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            folders[index] = listing[index].Parent is { } parent ? FolderText(parent, known) : string.Empty;
        }

        return folders;
    }

    /// <summary>A folder's path below the level, remembered per folder.</summary>
    /// <param name="folder">A row's parent.</param>
    /// <param name="known">The texts made so far, with the level's own empty text.</param>
    /// <returns>The folder's path below the level, or its path from the root when it is outside the level.</returns>
    private static string FolderText(BrowseNode folder, Dictionary<BrowseNode, string> known)
    {
        if (known.TryGetValue(folder, out var text))
        {
            return text;
        }

        var parentText = folder.Parent is { } parent ? FolderText(parent, known) : null;
        text = parentText switch
        {
            null => folder.Path,
            "" => folder.Name,
            _ => parentText + "/" + folder.Name
        };
        known.Add(folder, text);
        return text;
    }
}
