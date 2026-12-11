// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Localization;

namespace NeversoftMultitool;

/// <summary>
///     The Files tree column: Shared's asset tree pane over the opened source's own tree (<see cref="FilesTreeSource" />),
///     as BMT's Explore &gt; Assets shows its tree. Picking a row lists its level in the gallery: a folder, an opened
///     archive or a listed container itself, an archive or a PSX not opened yet once it has opened in place, and any
///     other file in its folder's listing, selected there. A click on the row already selected lists it the same way
///     when the gallery does not list it yet. Opening a row lists an unopened archive's or container's entries under it
///     without changing the gallery; an open that fails says why on the tree's second status line. Up one level and
///     Alt+Up (over the whole asset layout) go up from the level the gallery lists. The gallery's level and selection
///     reach the tree silently. The tree's context menu has Expand all and Collapse all
///     (<see cref="FilesTreeExpansion" />). Every row has the source's check (<see cref="FilesChecks" />); before each
///     refresh the checks are handed over to the tree as it is now, so rows opened meanwhile show theirs.
/// </summary>
/// <remarks>Use on the UI thread. Only rows of the bound opening act; a retired opening's late events are ignored.</remarks>
internal sealed class FilesTreeColumn : IDisposable
{
    private const string OpenFailedKey = "Files.Status.OpenFailed";
    private const string OpeningKey = "Files.Status.Opening";

    private readonly FilesActivation _activation;
    private readonly FilesBrowserPresentation _browser;
    private readonly FilesTreeExpansion _expansion;
    private readonly FilesMemberListing _memberListing;
    private readonly FilesNavigation _navigation;
    private readonly AssetTreePane _pane;
    private readonly Func<BrowseNode, Task> _showLevel;
    private CancellationTokenSource? _closing;
    private bool _disposed;
    private bool _initialized;
    private LocalizationController? _localization;
    private FilesTreeSource? _source;
    private BrowseTree? _tree;
    private Task _memberListingWork = Task.CompletedTask;

    /// <summary>Follows the pane's picks, openings and Up; nothing is shown until a tree is bound.</summary>
    /// <param name="pane">The tree column's pane.</param>
    /// <param name="navigation">The level the gallery lists, its activations and Up.</param>
    /// <param name="browser">The gallery, where a picked file is selected.</param>
    /// <param name="activation">
    ///     The view's activation: enters a level (opening an archive or container first) with a row to select and shows
    ///     a failed open; an open that did not enter its node takes the node's expander away here.
    /// </param>
    /// <param name="showLevel">Previews the level the gallery already lists, with nothing selected.</param>
    /// <param name="expandAll">Expand all in the tree's context menu.</param>
    /// <param name="collapseAll">Collapse all in the tree's context menu.</param>
    /// <param name="memberListing">Prepares the supported container rows before they are clicked.</param>
    internal FilesTreeColumn(AssetTreePane pane, FilesNavigation navigation, FilesBrowserPresentation browser,
        FilesActivation activation, Func<BrowseNode, Task> showLevel, MenuFlyoutItem expandAll,
        MenuFlyoutItem collapseAll, FilesMemberListing memberListing)
    {
        _pane = pane;
        _navigation = navigation;
        _browser = browser;
        _activation = activation;
        _memberListing = memberListing;
        _showLevel = showLevel;
        _expansion = new FilesTreeExpansion(pane, expandAll, collapseAll,
            () => _source is { } source && _tree is { } tree ? (source, tree) : null, ShowOpening,
            error => Failed?.Invoke(this, error));
        activation.Declined += OnDeclined;
        pane.SelectionChanged += OnSelectionChanged;
        pane.ItemInvoked += OnItemInvoked;
        pane.OpenRequested += OnOpenRequested;
        pane.UpRequested += OnUpRequested;
        pane.NodeExpanding += OnNodeExpanding;
    }

    /// <summary>Raised when a pick or an opening failed unexpectedly; a failed open is recorded on its node instead.</summary>
    internal event EventHandler<Exception>? Failed;

    /// <summary>
    ///     The file last picked in the tree, which the view previews even when the gallery's search or type filter does
    ///     not list it; null after a level was picked.
    /// </summary>
    internal BrowseNode? PickedFile { get; private set; }

    /// <summary>Captions the pane with the window's language.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization)
    {
        if (_disposed || _initialized)
        {
            return;
        }

        _initialized = true;
        _localization = localization;
        // Files.Tree, .TreeSource, .TreeStatus, .OpenArchive and .UpOneLevel.
        _pane.Initialize(localization, "Files");
        _expansion.Initialize(localization);
    }

    /// <summary>Shows a newly listed source's tree, its root open for an archive or file opened as the source.</summary>
    /// <param name="tree">The opened source's tree.</param>
    /// <param name="archive">Whether the source is an archive or a single file.</param>
    /// <param name="checks">The source's checks, shared with the gallery.</param>
    internal void Bind(BrowseTree tree, bool archive, FilesChecks checks)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Unbind();
        _memberListingWork = Task.CompletedTask;
        var source = new FilesTreeSource(tree.Root, tree.Snapshot.Source.DisplayName, tree.FileCount, archive,
            () => _navigation.Current, checks) { CountStrings = _localization?.Language };
        _source = source;
        _tree = tree;
        _closing = new CancellationTokenSource();
        _pane.Bind(source);
    }

    /// <summary>Removes the tree, as when the source closes, and stops the row openings in progress.</summary>
    internal void Unbind()
    {
        _expansion.Cancel();
        _source?.Retire();
        _source = null;
        _tree = null;
        PickedFile = null;
        var closing = _closing;
        _closing = null;
        closing?.Cancel();
        closing?.Dispose();
        if (!_disposed)
        {
            _pane.Unbind();
        }
    }

    /// <summary>
    ///     Shows the level the gallery now lists: rows opened meanwhile get their entries, and the level, or the row
    ///     selected in it (the level left after Up, a picked file), is selected and brought into view.
    /// </summary>
    /// <param name="level">The level listed.</param>
    /// <param name="select">The row selected in it, or null.</param>
    internal void Show(BrowseNode level, BrowseNode? select)
    {
        if (_disposed || _source is not { } source)
        {
            return;
        }

        source.SyncChecks();
        _pane.Refresh();
        _pane.Reveal(select ?? level);
        QueueMemberListing(level);
    }

    internal void ListCurrentMembers()
    {
        if (_navigation.Current is { } level)
        {
            QueueMemberListing(level);
        }
    }

    private void QueueMemberListing(BrowseNode level)
    {
        if (_tree is { } tree && _closing is { } closing && level.Children.Any(FilesMemberListing.CanList))
        {
            _memberListingWork = ListLevelAsync(_memberListingWork, tree, level, closing.Token);
        }
    }

    /// <summary>Waits for the canceled source's member listing before it retires.</summary>
    internal Task WaitForMemberListingsAsync() => _memberListingWork;

    private async Task ListLevelAsync(Task previous, BrowseTree tree, BrowseNode level, CancellationToken token)
    {
        await previous;
        var changed = false;
        foreach (var child in level.Children)
        {
            if (!CanList(tree, token))
            {
                break;
            }
            if (!FilesMemberListing.CanList(child))
            {
                continue;
            }
            try
            {
                var originalKind = child.Kind;
                var count = await _memberListing.ListAsync(child, tree, token);
                if (CanList(tree, token))
                {
                    child.MemberCount = count;
                    if (child.Kind != originalKind)
                    {
                        _browser.RefreshRow(child);
                    }
                    changed = true;
                }
            }
            catch (OperationCanceledException)
            {
                // A foreground open can supersede this one. The next row can still be prepared.
            }
            catch (InvalidOperationException) when (!CanList(tree, token))
            {
                break;
            }
        }
        if (changed && CanList(tree, token))
        {
            Refresh();
        }
    }

    private bool CanList(BrowseTree tree, CancellationToken token) =>
        !_disposed && !token.IsCancellationRequested && !tree.Snapshot.CancellationToken.IsCancellationRequested &&
        ReferenceEquals(_tree, tree);

    /// <summary>Selects the gallery's selected row in the tree, silently; its folders are listed, not opened.</summary>
    /// <param name="node">The row the gallery previews.</param>
    internal void Mirror(BrowseNode node)
    {
        if (!_disposed && _source is not null)
        {
            _pane.MirrorSelection(node);
        }
    }

    /// <summary>Selects a linked file in its parent gallery so the normal preview handles that file.</summary>
    internal async Task FocusFileAsync(BrowseNode parent, BrowseNode node)
    {
        if (_disposed || _source?.Contains(node) != true)
        {
            return;
        }

        PickedFile = node;
        if (ReferenceEquals(parent, _navigation.Current))
        {
            _browser.Select(node);
        }
        else
        {
            await _activation.ActivateAsync(parent, node);
        }
    }

    /// <summary>
    ///     Reads the tree again after an open settled outside it, such as an archive that did not open or the archives
    ///     an export listed; the checks follow the tree as it is now.
    /// </summary>
    internal void Refresh()
    {
        if (!_disposed && _source is { } source)
        {
            source.SyncChecks();
            _pane.Refresh();
        }
    }

    /// <summary>
    ///     Stops the row openings and an Expand all in progress, as when Files is hidden; the rows can be opened again.
    /// </summary>
    internal void CancelOpenings()
    {
        _expansion.Cancel();
        if (_disposed || _closing is not { } closing)
        {
            return;
        }

        _closing = new CancellationTokenSource();
        closing.Cancel();
        closing.Dispose();
    }

    /// <summary>Stops following the pane and stops the row openings in progress.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Unbind();
        _disposed = true;
        _activation.Declined -= OnDeclined;
        _pane.SelectionChanged -= OnSelectionChanged;
        _pane.ItemInvoked -= OnItemInvoked;
        _pane.OpenRequested -= OnOpenRequested;
        _pane.UpRequested -= OnUpRequested;
        _pane.NodeExpanding -= OnNodeExpanding;
        _pane.AcceleratorScope = null;
        _expansion.Dispose();
    }

    /// <summary>
    ///     Lists a picked row in the gallery (<see cref="FilesTreeSource.Pick" />). An unopened container that does not
    ///     open as one (an archive name that is no archive, a PSX with one texture) is then picked again as the file it
    ///     stays, so its folder lists it.
    /// </summary>
    /// <param name="node">The picked node.</param>
    /// <returns>Completion once the gallery lists the level, or after a newer opening replaced the tree.</returns>
    private async Task PickAsync(BrowseNode node)
    {
        var source = _source;
        var (level, select) = FilesTreeSource.Pick(node);
        PickedFile = select;
        if (ReferenceEquals(level, _navigation.Current))
        {
            if (select is not null)
            {
                _browser.Select(select);
            }
            else
            {
                await _showLevel(level);
            }

            return;
        }

        var outcome = await _activation.ActivateAsync(level, select);
        if (outcome == BrowserActivationOutcome.Declined && select is null && !_disposed &&
            ReferenceEquals(_source, source) && FilesTreeSource.Pick(node).Select is not null)
        {
            await PickAsync(node);
        }
    }

    /// <summary>A row the person picked.</summary>
    /// <param name="sender">The pane.</param>
    /// <param name="args">The picked node.</param>
    private async void OnSelectionChanged(object? sender, AssetTreeEventArgs args)
    {
        if (_disposed || args.Node is not BrowseNode node || _source?.Contains(node) != true)
        {
            return;
        }

        try
        {
            await PickAsync(node);
        }
        catch (Exception error)
        {
            Failed?.Invoke(this, error);
        }
    }

    /// <summary>
    ///     A click, Enter or Space on the row already selected, which raises no selection change: a row the gallery
    ///     does not list yet, such as the level left after Up or a folder selected in the gallery, is listed as a pick
    ///     lists it.
    /// </summary>
    /// <param name="sender">The pane.</param>
    /// <param name="args">The invoked node.</param>
    private async void OnItemInvoked(object? sender, AssetTreeEventArgs args)
    {
        if (_disposed || args.Node is not BrowseNode node || _source?.Contains(node) != true ||
            !ReferenceEquals(_pane.SelectedNode, node))
        {
            return;
        }

        // A newly selected row's own pick has already listed its level or is opening it, whichever event came first.
        var level = FilesTreeSource.Pick(node).Level;
        if (ReferenceEquals(level, _navigation.Current) || ReferenceEquals(level, _navigation.OpeningNode))
        {
            return;
        }

        try
        {
            await PickAsync(node);
        }
        catch (Exception error)
        {
            Failed?.Invoke(this, error);
        }
    }

    /// <summary>Open archive, or a double-click on a row that opens: the gallery's double-click on the same node.</summary>
    /// <param name="sender">The pane.</param>
    /// <param name="args">The node to open.</param>
    private async void OnOpenRequested(object? sender, AssetTreeEventArgs args)
    {
        if (_disposed || args.Node is not BrowseNode node || _source?.Contains(node) != true)
        {
            return;
        }

        try
        {
            await _activation.ActivateAsync(node, null);
        }
        catch (Exception error)
        {
            Failed?.Invoke(this, error);
        }
    }

    /// <summary>An open that did not enter its node: the tree takes the node's expander away.</summary>
    /// <param name="sender">The activation.</param>
    /// <param name="node">The node that stays a file.</param>
    private void OnDeclined(object? sender, BrowseNode node) => Refresh();

    /// <summary>Up one level or Alt+Up: the gallery lists the parent of its level, with the level left selected.</summary>
    /// <param name="sender">The pane.</param>
    /// <param name="args">The destination; handled when Files went up.</param>
    private void OnUpRequested(object? sender, AssetTreeEventArgs args)
    {
        args.Handled = !_disposed && args.Node is BrowseNode && _navigation.GoUp();
    }

    /// <summary>
    ///     A row opened by its expander: an archive or container not opened yet is opened in place, its entries are
    ///     listed under it and the second status line says what is being opened meanwhile. The gallery stays where it
    ///     is. A pick of the same row takes the open over; an open that shows no entries takes the expander away, and
    ///     one that failed for a reason worth showing says why, as the gallery's double-click does.
    /// </summary>
    /// <param name="sender">The pane.</param>
    /// <param name="args">The opening row's node.</param>
    private async void OnNodeExpanding(object? sender, AssetTreeEventArgs args)
    {
        if (_disposed || _source is not { } source || _tree is not { } tree || _closing is not { } closing ||
            args.Node is not BrowseNode node || !source.Contains(node))
        {
            return;
        }
        QueueMemberListing(node);
        if (!FilesTreeSource.IsUnopenedContainer(node) || ReferenceEquals(_navigation.OpeningNode, node))
        {
            return;
        }

        var token = closing.Token;
        ShowOpening(node.Name);
        // Made on the UI thread, so reports arrive there; a report after the open ended is dropped.
        var progress = new Progress<string>(text =>
        {
            if (ReferenceEquals(_source, source) && node.ChildState == BrowseChildState.Loading)
            {
                ShowOpening(text);
            }
        });
        var settled = false;
        try
        {
            await FilesNavigation.LoadAsync(tree, node, progress, token);
            settled = true;
        }
        catch (OperationCanceledException)
        {
            // A pick of the same row took the open over, Files was hidden or the source closed; the row keeps its
            // expander.
        }
        catch (Exception error)
        {
            if (ReferenceEquals(_source, source))
            {
                Failed?.Invoke(this, error);
            }
        }

        if (!_disposed && ReferenceEquals(_source, source))
        {
            source.SyncChecks();
            _pane.Refresh();
            // Only this open's own failure: one a pick took over is shown by the gallery.
            if (settled && BrowseNavigation.ReportsFailure(node))
            {
                ShowOpenFailure(node);
            }
        }
    }

    /// <summary>
    ///     Shows an open from the expander that failed: the gallery's row shows its new kind, and the tree's second
    ///     status line says why until the next refresh (the reason is read in the language shown now).
    /// </summary>
    /// <param name="node">The node, Failed with a reason worth showing.</param>
    private void ShowOpenFailure(BrowseNode node)
    {
        _browser.RefreshRow(node);
        if (_localization is { } localization && node.FailureReason is { } reason)
        {
            _pane.ShowStatus(OpenFailedKey, node.Name, reason.Resolve(localization.Language.Catalog));
        }
    }

    /// <summary>Says on the tree's second status line which archive is being opened, until the next refresh.</summary>
    /// <param name="name">The archive's name, or the nested archive being opened.</param>
    private void ShowOpening(string name)
    {
        if (_initialized)
        {
            _pane.ShowStatus(OpeningKey, name);
        }
    }
}
