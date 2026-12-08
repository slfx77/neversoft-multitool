// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The Files rules for Shared's location and activation: folders are entered at once; an archive, or a file whose
///     name is an archive name, is opened first and entered when it opens; a file a member provider claims (a PSX
///     and its textures) is listed first and entered when it holds two or more members; audio and video play on
///     activation (from steps 8 and 9).
/// </summary>
/// <remarks>
///     The location treats every node that can be opened as enterable, so Shared's activator runs the open step
///     before entering it. Files enters levels only through that activator, never through
///     <see cref="BrowserLocation{TNode}.Enter" /> directly, so a level is shown only once its children are loaded.
/// </remarks>
internal static class BrowseNavigation
{
    /// <summary>A new location at a tree's root.</summary>
    /// <param name="root">The tree's root.</param>
    /// <returns>A location that shows the root.</returns>
    /// <exception cref="ArgumentNullException">The root is null.</exception>
    public static BrowserLocation<BrowseNode> CreateLocation(BrowseNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return new BrowserLocation<BrowseNode>(root, static node => node.Parent, static node => node.Name, CanEnter);
    }

    /// <summary>A new activator for a location whose open step opens archives before they are entered.</summary>
    /// <param name="location">The location to enter levels of.</param>
    /// <param name="openArchive">
    ///     Opens an archive node, or lists a container file, and loads its children, or records why it is not
    ///     entered: <see cref="BrowseTree.EnterArchiveAsync" /> for a node <see cref="OpensAsArchive" /> accepts, then
    ///     <see cref="BrowseMemberLevels.LoadAsync" /> for one <see cref="OpensAsContainer" /> accepts. It throws only
    ///     when it was canceled.
    /// </param>
    /// <returns>The activator, which the caller disposes with the location.</returns>
    /// <exception cref="ArgumentNullException">The location or the open step is null.</exception>
    public static BrowserActivator<BrowseNode> CreateActivator(BrowserLocation<BrowseNode> location,
        Func<BrowseNode, CancellationToken, Task> openArchive)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(openArchive);
        return new BrowserActivator<BrowseNode>(location, IsPlayable,
            (node, token) => OpenAsync(node, openArchive, token));
    }

    /// <summary>Whether a node is a level whose children are listed: a folder, an opened archive or a listed container.</summary>
    /// <param name="node">Any node.</param>
    /// <returns>True when the node can be shown as a level.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    public static bool CanShow(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.IsEnterable && node.ChildState == BrowseChildState.Loaded;
    }

    /// <summary>
    ///     Whether double-clicking a node tries to open it: as an archive (<see cref="OpensAsArchive" />) or as a
    ///     container file (<see cref="OpensAsContainer" />). An open that failed is not tried again.
    /// </summary>
    /// <param name="node">Any node.</param>
    /// <returns>True when activating the node runs the open step.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    public static bool CanOpen(BrowseNode node) => OpensAsArchive(node) || OpensAsContainer(node);

    /// <summary>
    ///     Whether the open step opens a node as an archive: an archive not opened yet, or a loose file whose name is
    ///     an archive name although a media rule claimed it (x.img.ps2, a worldzone PAK, a GBA cart). Entries of an
    ///     entered archive are archives only when their scope opened them.
    /// </summary>
    /// <param name="node">Any node.</param>
    /// <returns>True when the archive open is tried.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    public static bool OpensAsArchive(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.ChildState is not (BrowseChildState.NotLoaded or BrowseChildState.Loading))
        {
            return false;
        }

        return node.Kind == BrowseNodeKind.Archive ||
               (node.Kind == BrowseNodeKind.File && node.HasArchiveName && node.Origin is SourceEntryOrigin);
    }

    /// <summary>
    ///     Whether the open step lists a node's members: a file a member provider claims that was not listed yet. A
    ///     file whose name is also an archive name is tried as an archive first; when that only shows it is no
    ///     archive, its members are listed next.
    /// </summary>
    /// <param name="node">Any node.</param>
    /// <returns>True when the member listing is tried.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    public static bool OpensAsContainer(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Kind != BrowseNodeKind.File || node.MemberProvider is null)
        {
            return false;
        }

        return node.ChildState switch
        {
            BrowseChildState.NotLoaded or BrowseChildState.Loading => true,
            BrowseChildState.Failed => ReferenceEquals(node.FailureReason, BrowseTree.NotAnArchive),
            _ => false
        };
    }

    /// <summary>Whether a node is a level the location can enter: one that is shown already or can be opened.</summary>
    /// <param name="node">Any node.</param>
    /// <returns>True for a loaded level and for a node <see cref="CanOpen" /> accepts.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    public static bool CanEnter(BrowseNode node) => CanShow(node) || CanOpen(node);

    /// <summary>
    ///     Whether a failed open is shown to the person (status note, Details fact). A file a media rule claimed whose
    ///     archive name only did not open (every x.img.ps2 texture) declines silently: double-clicking it tried the
    ///     open, and it stays the texture or model it was. A claimed file with fewer than two members (a PSX with one
    ///     texture) declines silently as well. Any other failure, and any error, is shown.
    /// </summary>
    /// <param name="node">Any node.</param>
    /// <returns>True when the node is Failed with a reason worth showing.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    public static bool ReportsFailure(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.ChildState == BrowseChildState.Failed && node.FailureReason is { } reason &&
               !ReferenceEquals(reason, BrowseMemberLevels.NotAContainer) &&
               (node.Media == BrowseMedia.None || !ReferenceEquals(reason, BrowseTree.NotAnArchive));
    }

    /// <summary>Whether activating a node plays it in the preview: audio or video.</summary>
    /// <param name="node">Any node.</param>
    /// <returns>True for audio and video.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    public static bool IsPlayable(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return (node.Media & (BrowseMedia.Audio | BrowseMedia.Video)) != 0;
    }

    /// <summary>The activator's open step: opens a node that is not loaded yet, then says whether to enter it.</summary>
    /// <param name="node">The node being entered.</param>
    /// <param name="openArchive">The tree's archive open and member listing.</param>
    /// <param name="token">Canceled when a newer activation, Up or a closing source supersedes this one.</param>
    /// <returns>True to enter; false to keep previewing the node, for example when it did not open.</returns>
    private static async Task<bool> OpenAsync(BrowseNode node, Func<BrowseNode, CancellationToken, Task> openArchive,
        CancellationToken token)
    {
        if (!CanShow(node) && CanOpen(node))
        {
            // Resume where the tree is read: the open adopts the children there.
            await openArchive(node, token).ConfigureAwait(true);
        }

        return CanShow(node);
    }
}
