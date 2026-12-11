// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The Files tree as Shared's asset tree pane shows it (BMT's Explore &gt; Assets tree column): the opened source's
///     own folders, archives, containers and files in their original structure, every row a node of the Files tree.
///     An archive or a container file (a PSX, a texture bank) not opened yet shows an expander: opening the row, or
///     picking it, opens it in place and lists its entries under it. Up one level goes from the level the gallery lists.
/// </summary>
/// <remarks>
///     <para>
///         The tree shows every child a level holds; the gallery's search and type filter do not hide rows here, so
///         the second status line always counts the whole source. Every row has a check (<see cref="FilesChecks" />);
///         the owner the pane follows changes only through <see cref="SyncChecks" />, which the tree column calls just
///         before it refreshes the pane, so a click on a box is never refused for a stale owner.
///     </para>
///     <para>
///         Read on the UI thread, where the Files tree adopts opened children. A source retired by a new opening
///         answers <see cref="Contains" /> with false, so a late row event is ignored.
///     </para>
/// </remarks>
internal sealed class FilesTreeSource : IBrowserTreeSource<BrowseNode>
{
    private readonly FilesChecks? _checks;
    private readonly Func<BrowseNode?> _listedLevel;
    private bool _retired;

    /// <summary>Shows one opened source.</summary>
    /// <param name="root">The tree's root: the opened folder, or the archive or file opened as the source.</param>
    /// <param name="sourceLabel">The first status line: the source's display name.</param>
    /// <param name="fileCount">How many entries the source listed, for the second status line.</param>
    /// <param name="startsExpanded">Whether the root row starts open, as BMT opens an archive opened as the source.</param>
    /// <param name="listedLevel">The level the gallery lists now, or null before it lists one.</param>
    /// <param name="checks">The source's checks, shared with the gallery; null offers no checks.</param>
    /// <exception cref="ArgumentNullException">The root, the label or the level reader is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The count is negative.</exception>
    internal FilesTreeSource(BrowseNode root, string sourceLabel, int fileCount, bool startsExpanded,
        Func<BrowseNode?> listedLevel, FilesChecks? checks)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(sourceLabel);
        ArgumentNullException.ThrowIfNull(listedLevel);
        ArgumentOutOfRangeException.ThrowIfNegative(fileCount);
        Root = root;
        SourceLabel = sourceLabel;
        FileCount = fileCount;
        StartsExpanded = startsExpanded;
        _listedLevel = listedLevel;
        _checks = checks;
    }

    /// <inheritdoc />
    public BrowseNode Root { get; }

    /// <inheritdoc />
    public bool StartsExpanded { get; }

    /// <inheritdoc />
    public string SourceLabel { get; }

    /// <inheritdoc />
    public int FileCount { get; }

    /// <inheritdoc />
    /// <remarks>The tree is not filtered, so every file is shown.</remarks>
    public int ShownFileCount => FileCount;

    internal IStringCatalog? CountStrings { private get; init; }

    /// <inheritdoc />
    /// <remarks>The checks' current owner, or null without checks and once retired.</remarks>
    public AssetCheckSelection<BrowseNode>? Checks => _retired ? null : _checks?.Current;

    /// <inheritdoc />
    public BrowseNode? ListedLevel => _retired ? null : _listedLevel();

    /// <summary>
    ///     Whether picking a node in the tree opens it in place first: an archive, or a file a member provider claims
    ///     (a PSX, a texture bank), that has not been opened or listed yet. A file that only has an archive name (a GBA
    ///     cart, a worldzone PAK) is not: it is previewed in its folder and opens on a double-click, as in the gallery.
    /// </summary>
    /// <param name="node">Any node.</param>
    /// <returns>True for an expandable node whose entries are not known yet.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    internal static bool IsUnopenedContainer(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.ChildState != BrowseChildState.Loaded &&
               (node.Kind == BrowseNodeKind.Archive || node.MemberProvider is not null) &&
               BrowseNavigation.CanOpen(node);
    }

    /// <summary>
    ///     What picking a row asks of the gallery, by BMT's rule (a leaf shows its folder): a level (a folder, an opened
    ///     archive, a listed container) and an unopened container are listed themselves, with nothing selected; any
    ///     other node is selected in its parent's listing.
    /// </summary>
    /// <param name="node">The picked node.</param>
    /// <returns>The level to list, opened first when it is an unopened container, and the row to select there.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    internal static (BrowseNode Level, BrowseNode? Select) Pick(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (BrowseNavigation.CanShow(node) || IsUnopenedContainer(node) || node.Parent is not { } parent)
        {
            return (node, null);
        }

        return (parent, node);
    }

    /// <summary>Stops answering for this opening: its rows' late events are ignored from now on.</summary>
    internal void Retire() => _retired = true;

    /// <summary>
    ///     Hands the checks over to an owner over the tree as it is now, after an archive or a container opened
    ///     (<see cref="FilesChecks.Sync" />). Call it just before the pane is refreshed or bound, which follows the new
    ///     owner.
    /// </summary>
    /// <returns>True when the owner changed.</returns>
    internal bool SyncChecks() => !_retired && _checks?.Sync() == true;

    /// <inheritdoc />
    public bool Contains(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (_retired)
        {
            return false;
        }

        for (BrowseNode? current = node; current is not null; current = current.Parent)
        {
            if (ReferenceEquals(current, Root))
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    /// <remarks>A level's children in display order (folders first, then natural name order; a container's members in
    ///     its own order); nothing for a node not opened yet.</remarks>
    public IReadOnlyList<BrowseNode> Children(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.ChildState == BrowseChildState.Loaded ? node.Children : [];
    }

    /// <inheritdoc />
    /// <remarks>
    ///     A level with children, and an unopened archive or container (<see cref="IsUnopenedContainer" />). An open that
    ///     shows the node holds no entries (an archive name that is no archive, a PSX with one texture) takes the
    ///     expander away at the next refresh.
    /// </remarks>
    public bool HasChildren(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.ChildState == BrowseChildState.Loaded ? node.Children.Count > 0 : IsUnopenedContainer(node);
    }

    /// <inheritdoc />
    public BrowseNode? Parent(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Parent;
    }

    /// <inheritdoc />
    /// <remarks>A level file its disc names reads "In-game name (file)", as in the gallery.</remarks>
    public string Name(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.DisplayName;
    }

    /// <summary>Shows a confirmed member count as secondary text for a container.</summary>
    public string? Detail(BrowseNode node) =>
        node.MemberCount switch
        {
            1 => CountStrings?.GetString("Files.Tree.OneMember"),
            { } count when count > 1 => CountStrings?.Format("Files.Tree.MemberCount", count),
            _ => null
        };

    /// <inheritdoc />
    /// <remarks>A folder, an opened archive and a listed container: the nodes the gallery lists as a level.</remarks>
    public bool IsLevel(BrowseNode node) => BrowseNavigation.CanShow(node);

    /// <inheritdoc />
    /// <remarks>Every row, as in BMT's tree, while the source offers checks.</remarks>
    public bool CanCheck(BrowseNode node) => !_retired && _checks is not null;

    /// <inheritdoc />
    /// <remarks>
    ///     Every node the gallery's double-click would open (<see cref="BrowseNavigation.CanOpen" />), except one whose
    ///     open is already running, so a double-click on a row its pick is opening does not start the open again.
    /// </remarks>
    public bool CanOpen(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return !_retired && node.ChildState != BrowseChildState.Loading && BrowseNavigation.CanOpen(node);
    }
}
