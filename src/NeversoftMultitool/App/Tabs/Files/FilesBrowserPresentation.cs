// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.WinUI.Localization;

namespace NeversoftMultitool;

/// <summary>
///     The Files browser column: Shared's toolbar (search, list and thumbnail modes, type filter), Shared's gallery
///     as a table with Files' own sort headers (<see cref="FilesSortHeader" />), and the item count. A level is
///     listed on a worker (<see cref="FilesLevelRows" />); search, the type filter and the sort are applied to its
///     nodes, on a worker for a large level, and the gallery reads a lazy items source (<see cref="FilesRows" />), so
///     a recursive listing of tens of thousands of files makes tiles only for the rows scrolled past, as BMT's asset
///     browser does. The type filter keeps the person's choices across levels (<see cref="BrowseTypeChoices" />), the
///     count line is <see cref="FilesCountLine" />, and tile pictures come from <see cref="FilesThumbnails" />.
/// </summary>
/// <remarks>Use on the UI thread. Only the newest listing and the newest order are shown.</remarks>
internal sealed class FilesBrowserPresentation : IAsyncDisposable
{
    private readonly FilesCountLine _count;
    private readonly FilesFolderColumn _folderColumn;
    private readonly ThumbnailGallery _gallery;
    private readonly FilesRows _rows;
    private readonly FilesSortHeader _sort;
    private readonly Grid _tableHost;
    private readonly BrowserFilterToolbar _toolbar;
    private readonly BrowserTypeFilterControl _typeFilters;
    private readonly BrowseTypeChoices _types = new();
    private Task? _disposal;
    private bool _disposed;
    private IStringCatalog? _fallbackCatalog;
    private CancellationTokenSource? _listing;
    private LocalizationController? _localization;
    private long _order;
    private bool _publishing;
    private string _query = string.Empty;
    private bool _resetScroll;
    private long _revision;
    private BrowseNode? _select;
    private FilesViewSettings? _settings;
    private BrowseTree? _tree;

    /// <summary>Connects the column's controls; nothing is listed until a level is shown.</summary>
    /// <param name="gallery">The Files gallery.</param>
    /// <param name="toolbar">The Files toolbar.</param>
    /// <param name="typeFilters">The type filter, first in the toolbar's Filters flyout (BMT's flyout).</param>
    /// <param name="tableHost">The table host around the gallery.</param>
    /// <param name="status">The item count line.</param>
    /// <param name="folderColumn">The Folder column, shown only while subfolder files are listed.</param>
    /// <param name="sort">The column headers as sort buttons; disposed with this column.</param>
    /// <param name="thumbnails">The tile pictures, connected to this column's rows; their owner retires them.</param>
    internal FilesBrowserPresentation(ThumbnailGallery gallery, BrowserFilterToolbar toolbar, BrowserTypeFilterControl typeFilters,
        Grid tableHost, TextBlock status, FilesFolderColumn folderColumn, FilesSortHeader sort, FilesThumbnails thumbnails)
    {
        _gallery = gallery;
        _toolbar = toolbar;
        _typeFilters = typeFilters;
        _tableHost = tableHost;
        _count = new FilesCountLine(status);
        _folderColumn = folderColumn;
        _sort = sort;
        _rows = new FilesRows(() => Catalog, thumbnails.HasArtwork);
        thumbnails.Connect(_rows.Owns, () => _rows.Tiles);
        Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetHeader(tableHost, gallery.ListHeader as Grid);
        Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetItemsView(tableHost, gallery.ItemsView);
        gallery.ViewMode = BrowserViewMode.List;
        // A row is measured when it is realized; measuring every row would make every tile.
        gallery.MeasuresUnrealizedRows = false;
        gallery.ItemsView.IsSynchronizedWithCurrentItem = false;
        gallery.ItemsView.ItemsSource = _rows.Items;
        gallery.ConfigurePreviewFocus(() => _disposed || _publishing || _rows.IsUpdating, _rows.Owns);
        gallery.PreviewFocusChanged += OnPreviewFocusChanged;
        gallery.ItemActivated += OnItemActivated;
        toolbar.SearchChanged += OnSearchChanged;
        toolbar.SettingsFailed += OnSettingsFailed;
        _types.Selection.Changed += OnSearchChanged;
        sort.Changed += OnSortChanged;
    }

    /// <summary>Raised when the person selects a row: the node to preview.</summary>
    internal event EventHandler<BrowseNode>? FocusChanged;

    /// <summary>Raised on a double-click, double-tap or Enter on a row.</summary>
    internal event EventHandler<BrowseNode>? Activated;

    /// <summary>Raised when reading or saving a view setting fails.</summary>
    internal event EventHandler<Exception>? Failed;

    /// <summary>Raised when search, the type filter or the sort could not be applied.</summary>
    internal event EventHandler<Exception>? OrderFailed;

    /// <summary>Raised when a row to select is not shown, for example hidden by the type filter: the node.</summary>
    internal event EventHandler<BrowseNode>? SelectionMissed;

    /// <summary>Whether files of subfolders are listed; on until the saved choice says otherwise.</summary>
    internal bool IncludeSubfolders { get; private set; } = true;

    /// <summary>The level shown, or null.</summary>
    internal BrowseNode? Level { get; private set; }

    /// <summary>The window's catalog, or the application catalog before the window language is attached.</summary>
    private IStringCatalog Catalog => _localization?.Language.Catalog ?? (_fallbackCatalog ??= ExploreStrings.Create());

    /// <summary>Connects live captions and restores the saved view mode and Include subfolders choice.</summary>
    /// <param name="localization">The window's language owner.</param>
    /// <returns>The Include subfolders choice to show.</returns>
    internal async Task<bool> InitializeAsync(LocalizationController localization)
    {
        if (_disposed || _localization is not null)
        {
            return IncludeSubfolders;
        }

        _localization = localization;
        _typeFilters.Initialize(_types.Selection, localization, "Files.TypeFilter");
        _count.Initialize(localization);
        _sort.Initialize(localization);
        localization.Language.Changed += OnLanguageChanged;
        OnLanguageChanged(null, EventArgs.Empty);
        var settings = new FilesViewSettings();
        settings.Failed += OnSettingsFailed;
        _settings = settings;
        await _toolbar.InitializeAsync(_gallery, localization, settings.Browser);
        IncludeSubfolders = await settings.LoadIncludeSubfoldersAsync();
        UpdateStatus();
        return IncludeSubfolders;
    }

    /// <summary>Shows a note in place of the count ("Listing x...", "Opening x...", a failed open) until the rows change.</summary>
    /// <param name="note">The note, resolved in the window's language; null shows the count again.</param>
    internal void ShowNote(DocumentText? note)
    {
        if (note is null)
        {
            UpdateStatus();
        }
        else
        {
            _count.ShowNote(note);
        }
    }

    /// <summary>Shows a node's kind again on its row after an open settled it.</summary>
    /// <param name="node">The opened node.</param>
    internal void RefreshRow(BrowseNode node) => _rows.RefreshRow(node);

    /// <summary>Changes Include subfolders, saves it in the order chosen, and lists the level navigation shows again.</summary>
    /// <param name="include">The person's choice.</param>
    /// <param name="level">
    ///     The level navigation shows, which may still be listing; null lists the shown level. A level other than the
    ///     shown one is listed as a new level.
    /// </param>
    /// <returns>Completion after the level is listed again.</returns>
    internal Task SetIncludeSubfoldersAsync(bool include, BrowseNode? level)
    {
        if (_disposed || include == IncludeSubfolders)
        {
            return Task.CompletedTask;
        }

        IncludeSubfolders = include;
        _settings?.SaveIncludeSubfolders(include);
        var target = level ?? Level;
        return _tree is { } tree && target is not null
            ? ShowLevelAsync(tree, target, null, !ReferenceEquals(target, Level))
            : Task.CompletedTask;
    }

    /// <summary>Lists a level on a worker, then shows it in the current search, type filter and sort.</summary>
    /// <param name="tree">The tree shown.</param>
    /// <param name="level">The level to list.</param>
    /// <param name="select">A row to select and scroll into view, such as the level left after Up; or null.</param>
    /// <param name="newLevel">
    ///     True when the level changed: search restarts and the selection and scroll position reset. False lists the
    ///     same level again with its search and selection.
    /// </param>
    /// <returns>Completion after the level is shown, or after a newer listing replaced this one.</returns>
    internal async Task ShowLevelAsync(BrowseTree tree, BrowseNode level, BrowseNode? select, bool newLevel)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var revision = ++_revision;
        CancelListing();
        _tree = tree;
        var listing = CancellationTokenSource.CreateLinkedTokenSource(tree.Snapshot.CancellationToken);
        _listing = listing;
        FilesLevelRows rows;
        try
        {
            var include = IncludeSubfolders;
            var token = listing.Token;
            rows = await Task.Run(() => FilesLevelRows.Create(level, include, token), token);
        }
        catch (OperationCanceledException) when (listing.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(_listing, listing))
            {
                _listing = null;
            }

            listing.Dispose();
        }

        if (_disposed || revision != _revision || !ReferenceEquals(_tree, tree))
        {
            return;
        }

        Adopt(rows, newLevel);
        await ApplyOrderAsync(newLevel, select);
    }

    /// <summary>Forgets the tree: no rows, no type options, no tiles.</summary>
    internal void Clear()
    {
        _revision++;
        _order++;
        _select = null;
        _resetScroll = false;
        CancelListing();
        _tree = null;
        Level = null;
        _publishing = true;
        try
        {
            _gallery.ClearPreviewFocus();
            _rows.Clear();
            _types.Clear();
            _folderColumn.Show(false);
        }
        finally
        {
            _publishing = false;
        }

        if (!_disposed)
        {
            _gallery.ResetScrollPositions();
        }

        UpdateStatus();
    }

    /// <summary>Detaches the controls, waits for a pending settings write and retires the toolbar and gallery.</summary>
    /// <returns>The same task on every call.</returns>
    public ValueTask DisposeAsync() => new(_disposal ??= DisposeCoreAsync());

    /// <summary>Adopts a listing: Folder column, type options and rows; a new level also clears search and selection.</summary>
    /// <param name="rows">The listing built on the worker.</param>
    /// <param name="newLevel">Whether the level changed.</param>
    private void Adopt(FilesLevelRows rows, bool newLevel)
    {
        var listing = rows.Listing;
        _publishing = true;
        try
        {
            Level = listing.Level;
            _folderColumn.Show(listing.IncludeSubfolders && listing.HasSubfolder);
            if (newLevel)
            {
                _gallery.ClearPreviewFocus();
                _toolbar.Query = string.Empty;
                _query = string.Empty;
            }

            _types.ReplaceOptions(listing.Options);
            _rows.Show(rows, newLevel);
        }
        finally
        {
            _publishing = false;
        }
    }

    /// <summary>
    ///     Applies search, the type filter and the sort to the shown level and, once the newest order is published,
    ///     resets or restores the scroll position and the selection, shows the count and selects a requested row.
    /// </summary>
    /// <param name="resetScroll">Whether the scroll position returns to the top, for a new level.</param>
    /// <param name="select">A row to select afterwards, or null.</param>
    /// <returns>Completion after the order was shown or replaced.</returns>
    private async Task ApplyOrderAsync(bool resetScroll, BrowseNode? select)
    {
        if (_tree is not { } tree)
        {
            return;
        }

        var order = ++_order;
        // A replaced order hands its pending steps to the newest one.
        _resetScroll |= resetScroll;
        _select = select ?? _select;
        var shownTypes = _types.Selection.AllSelected == true ? null : _types.Selection.SelectedIds;
        await _rows.OrderAsync(_query, shownTypes, _sort.Sort, tree.Snapshot.CancellationToken);
        if (_disposed || order != _order || !ReferenceEquals(_tree, tree))
        {
            return;
        }

        var reset = _resetScroll;
        var target = _select;
        _resetScroll = false;
        _select = null;
        if (reset)
        {
            _gallery.ResetScrollPositions();
        }
        else
        {
            _gallery.QueuePreviewFocusRestore();
        }

        UpdateStatus();
        if (target is not null)
        {
            Select(target);
        }
    }

    /// <summary>Applies a changed search, filter or sort, and reports a failure instead of throwing on the UI thread.</summary>
    private async void Reorder()
    {
        try
        {
            await ApplyOrderAsync(false, null);
        }
        catch (Exception error)
        {
            OrderFailed?.Invoke(this, error);
        }
    }

    /// <summary>
    ///     Selects a shown row (also a file the tree picks), which previews it, and scrolls it into view on the next
    ///     dispatcher turn, once the table adopted the rows; a row not shown raises <see cref="SelectionMissed" />.
    /// </summary>
    /// <param name="node">The row's node.</param>
    internal void Select(BrowseNode node)
    {
        var row = _rows.RowOf(node);
        if (row < 0)
        {
            SelectionMissed?.Invoke(this, node);
            return;
        }

        var tile = _rows.TileAt(row);
        var revision = _revision;
        _gallery.DispatcherQueue.TryEnqueue(() =>
        {
            if (_disposed || revision != _revision)
            {
                return;
            }

            if (_rows.RowOf(node) >= 0)
            {
                _gallery.ItemsView.SelectedItem = tile;
                _gallery.ItemsView.ScrollIntoView(tile);
            }
            else
            {
                SelectionMissed?.Invoke(this, node);
            }
        });
    }

    /// <summary>Applies a changed search or type filter; the toolbar's echo of a cleared search is ignored.</summary>
    /// <param name="sender">The toolbar or the type selection.</param>
    /// <param name="args">Unused.</param>
    private void OnSearchChanged(object? sender, EventArgs args)
    {
        if (_disposed || _publishing)
        {
            return;
        }

        var query = _toolbar.Query;
        if (ReferenceEquals(sender, _toolbar) && string.Equals(query, _query, StringComparison.Ordinal))
        {
            return;
        }

        _query = query;
        Reorder();
    }

    /// <summary>Sorts the shown rows by the clicked column.</summary>
    /// <param name="sender">The sort headers.</param>
    /// <param name="args">Unused.</param>
    private void OnSortChanged(object? sender, EventArgs args)
    {
        if (!_disposed)
        {
            Reorder();
        }
    }

    /// <summary>Shows "n items" or "shown of total items" for the current rows.</summary>
    private void UpdateStatus() => _count.ShowCount(_tree is not null, _rows.ShownCount, _rows.TotalCount);

    /// <summary>Forwards the person's selection of an own row.</summary>
    /// <param name="sender">The gallery.</param>
    /// <param name="focused">The selected tile.</param>
    private void OnPreviewFocusChanged(object? sender, ThumbnailTile focused)
    {
        if (!_disposed && focused is FilesTile tile && _rows.Owns(tile))
        {
            FocusChanged?.Invoke(this, tile.Node);
        }
    }

    /// <summary>Forwards a double-click, double-tap or Enter on an own row.</summary>
    /// <param name="sender">The gallery.</param>
    /// <param name="activated">The activated tile.</param>
    private void OnItemActivated(object? sender, ThumbnailTile activated)
    {
        if (!_disposed && activated is FilesTile tile && _rows.Owns(tile))
        {
            Activated?.Invoke(this, tile.Node);
        }
    }

    /// <summary>Resolves every made tile's type and size in the new language, and sorts by Type again.</summary>
    /// <param name="sender">The window's language owner.</param>
    /// <param name="args">Unused.</param>
    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        _rows.UpdateLanguage();
        if (sender is not null && _tree is not null && _sort.Sort.Column == FilesSortColumn.Type)
        {
            Reorder();
        }
    }

    /// <summary>Forwards a failure to read or save a view setting.</summary>
    /// <param name="sender">The toolbar or the Files settings.</param>
    /// <param name="error">The failure.</param>
    private void OnSettingsFailed(object? sender, Exception error) => Failed?.Invoke(this, error);

    /// <summary>Cancels a listing in progress; its own call disposes it.</summary>
    private void CancelListing()
    {
        var listing = _listing;
        _listing = null;
        listing?.Cancel();
    }

    /// <summary>Detaches in the Texture browser's order, then retires the toolbar and gallery.</summary>
    /// <returns>Completion; collected failures are rethrown together.</returns>
    private async Task DisposeCoreAsync()
    {
        _disposed = true;
        _gallery.PreviewFocusChanged -= OnPreviewFocusChanged;
        _gallery.ItemActivated -= OnItemActivated;
        _toolbar.SearchChanged -= OnSearchChanged;
        _toolbar.SettingsFailed -= OnSettingsFailed;
        _types.Selection.Changed -= OnSearchChanged;
        _sort.Changed -= OnSortChanged;
        if (_localization is { } localization)
        {
            localization.Language.Changed -= OnLanguageChanged;
        }

        List<Exception> failures = [];
        try
        {
            Clear();
            _sort.Dispose();
            _typeFilters.Dispose();
            FileTableBehavior.SetIsEnabled(_tableHost, false);
            Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetHeader(_tableHost, null);
            Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetItemsView(_tableHost, null);
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        if (_settings is { } settings)
        {
            await settings.FlushAsync();
            settings.Failed -= OnSettingsFailed;
        }

        try
        {
            await _toolbar.DisposeAsync();
            _gallery.Dispose();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("The Files browser could not be retired.", failures);
        }
    }
}
