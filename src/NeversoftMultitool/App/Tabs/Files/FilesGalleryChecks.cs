// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Layout;

namespace NeversoftMultitool;

/// <summary>
///     The checks of Explore &gt; Assets in the gallery and under it, as BMT's asset browser has them: every list row
///     and tile shows the source's check (<see cref="FilesChecks" />), the same one the tree shows, and BMT's bottom
///     strip (AssetBrowserTab.xaml:865-871) has Select all, Select none and Extract selected. Select all checks the whole
///     source, or only the files the search and the type filter show while either is on; Select none clears every
///     check; Extract selected opens the Extraction settings page, whose Extract exports the checked files. Checks never
///     change the selection or the preview.
/// </summary>
/// <remarks>Use on the UI thread. One source's checks at a time: a new source starts with nothing checked.</remarks>
internal sealed class FilesGalleryChecks : IDisposable
{
    private readonly Button _extractSelected;
    private readonly PanelRailPage _extractionPage;
    private readonly ThumbnailGallery _gallery;
    private readonly AssetBrowserLayout _layout;
    private readonly Button _selectAll;
    private readonly Button _selectNone;
    private FilesChecks? _checks;
    private bool _disposed;
    private FilesRows? _rows;
    private BrowseTree? _tree;

    /// <summary>Follows the strip's buttons; nothing is checked until a source is attached.</summary>
    /// <param name="gallery">The Files gallery, whose list rows' checks come here.</param>
    /// <param name="layout">The asset layout, which opens the Extraction settings page.</param>
    /// <param name="extractionPage">The Extraction settings rail page.</param>
    /// <param name="selectAll">Select all.</param>
    /// <param name="selectNone">Select none.</param>
    /// <param name="extractSelected">Extract selected; the Extraction settings page enables it.</param>
    internal FilesGalleryChecks(ThumbnailGallery gallery, AssetBrowserLayout layout, PanelRailPage extractionPage,
        Button selectAll, Button selectNone, Button extractSelected)
    {
        _gallery = gallery;
        _layout = layout;
        _extractionPage = extractionPage;
        _selectAll = selectAll;
        _selectNone = selectNone;
        _extractSelected = extractSelected;
        selectAll.Click += OnSelectAllClick;
        selectNone.Click += OnSelectNoneClick;
        extractSelected.Click += OnExtractSelectedClick;
    }

    /// <summary>Raised after the checks changed, a source was attached or detached, or its owner was handed over.</summary>
    internal event EventHandler? Changed;

    /// <summary>Extract selected, which the Extraction settings page enables with its Extract.</summary>
    internal Button ExtractSelected => _extractSelected;

    /// <summary>How many checked files, textures and archives an export reads or opens now.</summary>
    internal int CheckedCount => _checks?.CheckedCount ?? 0;

    /// <summary>The shown tree and its checks, or null without a source.</summary>
    internal (BrowseTree Tree, FilesChecks Checks)? Current =>
        _tree is { } tree && _checks is { } checks ? (tree, checks) : null;

    /// <summary>Reads the gallery's rows: the tiles to refresh after a change, and the rows Select all checks.</summary>
    /// <param name="rows">The gallery's rows.</param>
    internal void Connect(FilesRows rows) => _rows = rows;

    /// <summary>Starts a newly listed source's checks, nothing checked.</summary>
    /// <param name="tree">The source's tree.</param>
    /// <returns>The checks, which the tree column shows too.</returns>
    internal FilesChecks Attach(BrowseTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ObjectDisposedException.ThrowIf(_disposed, this);
        Detach();
        var checks = new FilesChecks(tree.Snapshot, tree.Root);
        _tree = tree;
        _checks = checks;
        checks.Changed += OnChecksChanged;
        OnChecksChanged(checks, EventArgs.Empty);
        return checks;
    }

    /// <summary>The source is being replaced: its checks retire and nothing is checked.</summary>
    internal void Detach()
    {
        var checks = _checks;
        _checks = null;
        _tree = null;
        if (checks is null)
        {
            return;
        }

        checks.Changed -= OnChecksChanged;
        checks.Retire();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Binds a newly made row's check to the source's checks; the row reads them each time it is shown.</summary>
    /// <param name="tile">The row's tile.</param>
    internal void Bind(FilesTile tile)
    {
        var node = tile.Node;
        tile.BindExportGroupCheck(() => _checks is { } checks ? checks.StateOf(node) : false,
            value => _checks?.Set(node, value));
    }

    /// <summary>Shows a realized list row's check, a mixed one included.</summary>
    /// <param name="sender">The row's check box.</param>
    internal void InitializeCheck(object sender)
    {
        if (!_disposed && sender is CheckBox check)
        {
            _gallery.InitializeExportCheck(check);
        }
    }

    /// <summary>Commits a click on a list row's check; the gallery refuses a recycled row's stale box.</summary>
    /// <param name="sender">The row's check box.</param>
    internal void ApplyCheck(object sender)
    {
        if (!_disposed && sender is CheckBox check)
        {
            _gallery.ApplyExportCheck(check);
        }
    }

    /// <summary>Stops following the buttons and retires the source's checks.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _selectAll.Click -= OnSelectAllClick;
        _selectNone.Click -= OnSelectNoneClick;
        _extractSelected.Click -= OnExtractSelectedClick;
        Detach();
        _rows = null;
    }

    /// <summary>Shows the new checks on every row made so far, then says so.</summary>
    /// <param name="sender">The checks.</param>
    /// <param name="args">Unused.</param>
    private void OnChecksChanged(object? sender, EventArgs args)
    {
        if (!ReferenceEquals(sender, _checks))
        {
            return;
        }

        if (_rows is { } rows)
        {
            foreach (var tile in rows.Tiles)
            {
                tile.RefreshExportCheck();
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    ///     Select all, as BMT's (AssetBrowserTab.Export.cs:110-132): the whole source while neither the search nor the
    ///     type filter is on; while either is on, only the files they show, even when they hide none of the level (a
    ///     shown folder is not checked then, as that would check every file inside it).
    /// </summary>
    /// <param name="sender">Select all.</param>
    /// <param name="args">Unused.</param>
    private void OnSelectAllClick(object sender, RoutedEventArgs args)
    {
        if (_disposed || _checks is not { } checks)
        {
            return;
        }

        if (_rows?.FilteredNodes() is { } shown)
        {
            checks.Set(shown.Where(static node => !node.IsFolder), true);
        }
        else
        {
            checks.Set(checks.Root, true);
        }
    }

    /// <summary>Select none: clears every check, hidden rows included; the preview stays.</summary>
    /// <param name="sender">Select none.</param>
    /// <param name="args">Unused.</param>
    private void OnSelectNoneClick(object sender, RoutedEventArgs args)
    {
        if (!_disposed)
        {
            _checks?.Clear();
        }
    }

    /// <summary>Extract selected, as BMT's: opens the Extraction settings page, whose Extract exports the checks.</summary>
    /// <param name="sender">Extract selected.</param>
    /// <param name="args">Unused.</param>
    private void OnExtractSelectedClick(object sender, RoutedEventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _layout.ShowRailPage(_extractionPage);
        }
        catch (InvalidOperationException error)
        {
            // The layout is not initialized yet; the page opens from the rail once it is.
            Trace.TraceError("Extraction settings could not be opened: {0}", error);
        }
    }
}
