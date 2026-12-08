// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Localization;

namespace NeversoftMultitool;

/// <summary>
///     Expand all and Collapse all, the Textures view's two list commands, as commands of the Files tree's context menu.
///     Expand all first lists the archives the Textures view's scan reads (those nested in an opened archive, and the
///     DS carts in the opened folder), then lists the textures of every texture container in the tree that is not
///     opened yet (a PSX, a texture bank), one after another, as the Textures view lists every container's textures,
///     then opens every row whose entries are listed; any other archive not opened yet stays closed, as opening it is
///     the person's choice. Collapse all closes every row and keeps the selected row, or the level the gallery lists,
///     revealed.
/// </summary>
/// <remarks>
///     Use on the UI thread. Another Expand all, Collapse all, Files being hidden or another source stops an Expand all;
///     the containers it opened stay open.
/// </remarks>
internal sealed class FilesTreeExpansion : IDisposable
{
    private readonly Func<(FilesTreeSource Source, BrowseTree Tree)?> _bound;
    private readonly MenuFlyoutItem _collapseAll;
    private readonly MenuFlyoutItem _expandAll;
    private readonly Action<Exception> _failed;
    private readonly AssetTreePane _pane;
    private readonly Action<string> _showOpening;
    private bool _disposed;
    private CancellationTokenSource? _run;

    /// <summary>Follows the two menu items.</summary>
    /// <param name="pane">The tree column's pane.</param>
    /// <param name="expandAll">The Expand all item of the tree's context menu.</param>
    /// <param name="collapseAll">The Collapse all item.</param>
    /// <param name="bound">The tree the pane shows and its source, or null while none is bound.</param>
    /// <param name="showOpening">Says on the tree's second status line which container is being opened.</param>
    /// <param name="failed">Receives an open that failed unexpectedly; a failed open is recorded on its node instead.</param>
    internal FilesTreeExpansion(AssetTreePane pane, MenuFlyoutItem expandAll, MenuFlyoutItem collapseAll,
        Func<(FilesTreeSource Source, BrowseTree Tree)?> bound, Action<string> showOpening, Action<Exception> failed)
    {
        _pane = pane;
        _expandAll = expandAll;
        _collapseAll = collapseAll;
        _bound = bound;
        _showOpening = showOpening;
        _failed = failed;
        expandAll.Click += OnExpandAllClick;
        collapseAll.Click += OnCollapseAllClick;
    }

    /// <summary>Captions the menu items, which live outside the visual tree, with the window's language.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization)
    {
        Slfx77.Multitool.WinUI.Localization.Localization.SetContext(_expandAll, localization);
        Slfx77.Multitool.WinUI.Localization.Localization.SetContext(_collapseAll, localization);
    }

    /// <summary>Stops an Expand all in progress after the container it is opening.</summary>
    internal void Cancel()
    {
        var run = _run;
        _run = null;
        run?.Cancel();
        run?.Dispose();
    }

    /// <summary>Stops following the menu items and stops an Expand all.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Cancel();
        _expandAll.Click -= OnExpandAllClick;
        _collapseAll.Click -= OnCollapseAllClick;
    }

    /// <summary>The unopened texture containers listed in a tree, in display order; containers' members are not read.</summary>
    /// <param name="root">The tree's root.</param>
    /// <returns>The containers.</returns>
    private static List<BrowseNode> UnopenedTextureContainers(BrowseNode root)
    {
        List<BrowseNode> containers = [];
        foreach (var node in Listed(root))
        {
            if (node.MemberProvider is not null && (node.Media & BrowseMedia.Texture) != 0 &&
                FilesTreeSource.IsUnopenedContainer(node))
            {
                containers.Add(node);
            }
        }

        return containers;
    }

    /// <summary>Every node of a tree whose parent's entries are listed, the root first, in display order.</summary>
    /// <param name="root">The tree's root.</param>
    /// <returns>The nodes.</returns>
    private static IEnumerable<BrowseNode> Listed(BrowseNode root)
    {
        Stack<BrowseNode> pending = new();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            yield return node;
            if (node.ChildState != BrowseChildState.Loaded)
            {
                continue;
            }

            for (var index = node.Children.Count - 1; index >= 0; index--)
            {
                pending.Push(node.Children[index]);
            }
        }
    }

    /// <summary>Whether a source is still the one the pane shows.</summary>
    /// <param name="source">The source an Expand all started on.</param>
    /// <returns>False after another source was bound or the tree was removed.</returns>
    private bool IsBound(FilesTreeSource source) => _bound() is { } bound && ReferenceEquals(bound.Source, source);

    /// <summary>Starts an Expand all in place of one in progress.</summary>
    /// <param name="sender">Expand all.</param>
    /// <param name="args">Unused.</param>
    private async void OnExpandAllClick(object sender, RoutedEventArgs args)
    {
        if (_disposed || _bound() is not { } bound)
        {
            return;
        }

        Cancel();
        var run = new CancellationTokenSource();
        _run = run;
        try
        {
            await ExpandAllAsync(bound.Source, bound.Tree, run.Token);
        }
        catch (Exception error)
        {
            _failed(error);
        }
        finally
        {
            if (ReferenceEquals(_run, run))
            {
                _run = null;
                run.Dispose();
            }
        }
    }

    /// <summary>
    ///     Lists the archives the Textures view's scan reads (<see cref="FilesTextureFiles.ListTextureArchivesAsync" />),
    ///     opens the unopened texture containers one by one, then opens every row whose entries are listed. A stopped
    ///     run still refreshes the tree while its source is shown, so what it opened shows its entries and checks.
    /// </summary>
    /// <param name="source">The source shown.</param>
    /// <param name="tree">Its tree.</param>
    /// <param name="token">Stops the run.</param>
    /// <returns>Completion after the rows are open, or after the run was stopped.</returns>
    private async Task ExpandAllAsync(FilesTreeSource source, BrowseTree tree, CancellationToken token)
    {
        bool opened;
        try
        {
            opened = await OpenAllAsync(source, tree, token);
        }
        finally
        {
            if (!_disposed && IsBound(source))
            {
                source.SyncChecks();
                _pane.Refresh();
            }
        }

        if (!opened)
        {
            return;
        }

        var shown = _pane.SelectedNode ?? source.ListedLevel;
        // Revealing a row's first entry opens that row and the rows above it; the selection is put back after.
        foreach (var level in Listed(source.Root))
        {
            if (level.ChildState == BrowseChildState.Loaded && level.Children.Count > 0)
            {
                _pane.Reveal(level.Children[0]);
            }
        }

        if (shown is not null)
        {
            _pane.Reveal(shown);
        }
    }

    /// <summary>Lists the archives the Textures view's scan reads and opens the unopened texture containers.</summary>
    /// <param name="source">The source shown.</param>
    /// <param name="tree">Its tree.</param>
    /// <param name="token">Stops the run.</param>
    /// <returns>True once every container was tried; false when the run was stopped or the source replaced.</returns>
    private async Task<bool> OpenAllAsync(FilesTreeSource source, BrowseTree tree, CancellationToken token)
    {
        // Made on the UI thread, so reports arrive there; a report after the run stopped is dropped.
        var opening = new Progress<string>(name =>
        {
            if (!token.IsCancellationRequested && IsBound(source))
            {
                _showOpening(name);
            }
        });
        try
        {
            await FilesTextureFiles.ListTextureArchivesAsync(tree, source.Root, opening, token);
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }

        foreach (var container in UnopenedTextureContainers(source.Root))
        {
            if (token.IsCancellationRequested || !IsBound(source))
            {
                return false;
            }

            // A pick or the row's own expander may have opened it meanwhile, or be opening it now.
            if (!FilesTreeSource.IsUnopenedContainer(container) || container.ChildState == BrowseChildState.Loading)
            {
                continue;
            }

            _showOpening(container.Name);
            try
            {
                await FilesNavigation.LoadAsync(tree, container, null, token);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception error)
            {
                if (!IsBound(source))
                {
                    return false;
                }

                _failed(error);
            }
        }

        return !token.IsCancellationRequested && IsBound(source);
    }

    /// <summary>Closes every row by showing the same source again, then reveals the selected row or the listed level.</summary>
    /// <param name="sender">Collapse all.</param>
    /// <param name="args">Unused.</param>
    private void OnCollapseAllClick(object sender, RoutedEventArgs args)
    {
        Cancel();
        if (_disposed || _bound() is not { } bound)
        {
            return;
        }

        var shown = _pane.SelectedNode ?? bound.Source.ListedLevel;
        // A new binding of the same source lists the rows again closed, the root open as the source starts.
        bound.Source.SyncChecks();
        _pane.Bind(bound.Source);
        if (shown is not null)
        {
            _pane.Reveal(shown);
        }
    }
}
