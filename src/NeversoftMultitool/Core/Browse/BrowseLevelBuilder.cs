// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     Makes the nodes below one level from slash-separated paths: the folders the paths name, through one dictionary,
///     and the leaves under them; then sorts each new folder once. A folder source lists its files this way, and an
///     entered archive its entries.
/// </summary>
/// <remarks>
///     Used by one worker. The new nodes are reachable only through the level's children, which the caller adopts with
///     <see cref="BrowseNode.AdoptOrderedChildren" /> where the tree is read, after <see cref="Complete" />.
/// </remarks>
internal sealed class BrowseLevelBuilder
{
    private readonly Dictionary<BrowseNode, List<BrowseNode>> _children = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, BrowseNode> _folders;
    private readonly BrowseNode _level;
    private readonly List<KeyValuePair<string, BrowseNode>> _paths = [];

    /// <summary>Starts an empty level.</summary>
    /// <param name="level">The node whose children are made: a folder source's root, or an archive node.</param>
    /// <param name="pathComparer">How the source compares paths, which decides when two paths name one folder.</param>
    /// <exception cref="ArgumentNullException">The level or comparer is null.</exception>
    public BrowseLevelBuilder(BrowseNode level, StringComparer pathComparer)
    {
        ArgumentNullException.ThrowIfNull(level);
        ArgumentNullException.ThrowIfNull(pathComparer);
        _level = level;
        _folders = new Dictionary<string, BrowseNode>(pathComparer) { [string.Empty] = level };
        _children.Add(level, []);
    }

    /// <summary>Each new node's path from the source root, in the order the nodes were made, for the tree's path index.</summary>
    public IReadOnlyList<KeyValuePair<string, BrowseNode>> Paths => _paths;

    /// <summary>How many leaves were added.</summary>
    public int LeafCount { get; private set; }

    /// <summary>An archive entry's path as a relative path: '/'-separated, without empty or "." segments.</summary>
    /// <param name="entryPath">The entry's full name, with either separator.</param>
    /// <returns>The relative path; empty when the name has no segment.</returns>
    /// <exception cref="ArgumentNullException">The path is null.</exception>
    public static string NormalizeEntryPath(string entryPath)
    {
        ArgumentNullException.ThrowIfNull(entryPath);
        var segments = entryPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return string.Join('/', segments.Where(static segment => segment != "."));
    }

    /// <summary>Finds or makes the folder that holds a leaf, and gives the leaf's name and path from the source root.</summary>
    /// <param name="relativePath">The leaf's '/'-separated path below the level.</param>
    /// <param name="name">The leaf's name, its last segment.</param>
    /// <param name="path">The leaf's path from the source root.</param>
    /// <returns>The leaf's parent: the level or a folder below it.</returns>
    /// <exception cref="ArgumentNullException">The path is null.</exception>
    public BrowseNode Place(string relativePath, out string name, out string path)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        var slash = relativePath.LastIndexOf('/');
        name = slash < 0 ? relativePath : relativePath[(slash + 1)..];
        path = PathOf(relativePath);
        return slash < 0 ? _level : FolderOf(relativePath[..slash]);
    }

    /// <summary>Adds a leaf made under a parent that <see cref="Place" /> returned.</summary>
    /// <param name="leaf">The new leaf.</param>
    /// <exception cref="ArgumentNullException">The leaf is null.</exception>
    /// <exception cref="ArgumentException">The leaf's parent is not this level or one of its new folders.</exception>
    public void Add(BrowseNode leaf)
    {
        ArgumentNullException.ThrowIfNull(leaf);
        if (leaf.Parent is not { } parent || !_children.TryGetValue(parent, out var siblings))
        {
            throw new ArgumentException("The leaf must be placed under this level.", nameof(leaf));
        }

        siblings.Add(leaf);
        _paths.Add(new KeyValuePair<string, BrowseNode>(leaf.Path, leaf));
        LeafCount++;
    }

    /// <summary>
    ///     Sorts every new folder once and sorts the level's own children too, all on the calling worker, so the
    ///     thread that reads the tree only adopts them.
    /// </summary>
    /// <param name="cancellationToken">Stops sorting a large level.</param>
    /// <returns>
    ///     The level's children in display order, a new array for <see cref="BrowseNode.AdoptOrderedChildren" />.
    /// </returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    public BrowseNode[] Complete(CancellationToken cancellationToken)
    {
        foreach (var (folder, children) in _children)
        {
            if (!ReferenceEquals(folder, _level))
            {
                cancellationToken.ThrowIfCancellationRequested();
                folder.SetChildren(children);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return BrowseNode.Order(_children[_level]);
    }

    /// <summary>A path below the level as a path from the source root.</summary>
    /// <param name="relativePath">A '/'-separated path below the level.</param>
    /// <returns>The level's path, then "/" and the relative path; the relative path alone at the root.</returns>
    private string PathOf(string relativePath) =>
        _level.Path.Length == 0 ? relativePath : _level.Path + "/" + relativePath;

    /// <summary>Finds or makes the folder for a relative path, making its missing ancestors first.</summary>
    /// <param name="relativeFolder">A nonempty '/'-separated folder path below the level.</param>
    /// <returns>The folder node.</returns>
    private BrowseNode FolderOf(string relativeFolder)
    {
        if (_folders.TryGetValue(relativeFolder, out var known))
        {
            return known;
        }

        var parent = _level;
        var start = 0;
        while (start <= relativeFolder.Length)
        {
            var end = relativeFolder.IndexOf('/', start);
            if (end < 0)
            {
                end = relativeFolder.Length;
            }

            var prefix = relativeFolder[..end];
            if (!_folders.TryGetValue(prefix, out var folder))
            {
                folder = new BrowseNode(relativeFolder[start..end], PathOf(prefix), BrowseClassification.Folder, null,
                    parent, FolderOrigin.Instance);
                _folders.Add(prefix, folder);
                _children.Add(folder, []);
                _children[parent].Add(folder);
                _paths.Add(new KeyValuePair<string, BrowseNode>(folder.Path, folder));
            }

            parent = folder;
            start = end + 1;
        }

        return parent;
    }
}
