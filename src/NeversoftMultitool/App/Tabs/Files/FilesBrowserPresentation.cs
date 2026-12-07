// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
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
///     as a sortable table, and the item count. Lists a level through <see cref="FilesListing" /> on a worker and
///     keeps one tile per node while the tree is shown (<see cref="FilesTileSet" />). The type filter keeps the
///     person's choices across levels (<see cref="BrowseTypeChoices" />).
/// </summary>
/// <remarks>Use on the UI thread. Search and the type filter run on the UI thread (lazy listing is a later step).</remarks>
internal sealed class FilesBrowserPresentation : IAsyncDisposable
{
    private readonly BrowserFilterController<FilesTile> _filter;
    private readonly FilesFolderColumn _folderColumn;
    private readonly ThumbnailGallery _gallery;
    private readonly TextBlock _status;
    private readonly Grid _tableHost;
    private readonly FilesTileSet _tiles = new();
    private readonly BrowserFilterToolbar _toolbar;
    private readonly BrowserTypeFilterControl _typeFilters = new();
    private readonly Predicate<FilesTile> _typePredicate;
    private readonly BrowseTypeChoices _types = new();
    private Task? _disposal;
    private bool _disposed;
    private IStringCatalog? _fallbackCatalog;
    private CancellationTokenSource? _listing;
    private LocalizationController? _localization;
    private bool _publishing;
    private long _revision;
    private FilesViewSettings? _settings;
    private BrowseTree? _tree;

    /// <summary>Connects the column's controls; nothing is listed until a level is shown.</summary>
    /// <param name="gallery">The Files gallery.</param>
    /// <param name="toolbar">The Files toolbar.</param>
    /// <param name="tableHost">The table host around the gallery.</param>
    /// <param name="status">The item count line.</param>
    /// <param name="folderColumn">The Folder column, shown only while subfolder files are listed.</param>
    internal FilesBrowserPresentation(ThumbnailGallery gallery, BrowserFilterToolbar toolbar, Grid tableHost,
        TextBlock status, FilesFolderColumn folderColumn)
    {
        _gallery = gallery;
        _toolbar = toolbar;
        _tableHost = tableHost;
        _status = status;
        _folderColumn = folderColumn;
        _typePredicate = IsTypeSelected;
        _filter = new BrowserFilterController<FilesTile>(static tile => [tile.DisplayName, tile.Node.Path]);
        Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetHeader(tableHost, gallery.ListHeader as Grid);
        Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetItemsView(tableHost, gallery.ItemsView);
        gallery.ViewMode = BrowserViewMode.List;
        gallery.ItemsView.IsSynchronizedWithCurrentItem = false;
        gallery.ItemsView.ItemsSource = _filter.VisibleItems;
        gallery.ConfigurePreviewFocus(() => _disposed || _publishing || _filter.IsUpdating, _tiles.Owns);
        gallery.PreviewFocusChanged += OnPreviewFocusChanged;
        gallery.ItemActivated += OnItemActivated;
        toolbar.SearchChanged += OnSearchChanged;
        toolbar.SettingsFailed += OnSettingsFailed;
        toolbar.Filters = _typeFilters;
        _types.Selection.Changed += OnSearchChanged;
    }

    /// <summary>Raised when the person selects a row: the node to preview.</summary>
    internal event EventHandler<BrowseNode>? FocusChanged;

    /// <summary>Raised on a double-click, double-tap or Enter on a row.</summary>
    internal event EventHandler<BrowseNode>? Activated;

    /// <summary>Raised when reading or saving a view setting fails.</summary>
    internal event EventHandler<Exception>? Failed;

    /// <summary>Raised when a row to select is not shown, for example hidden by the type filter: the node.</summary>
    internal event EventHandler<BrowseNode>? SelectionMissed;

    /// <summary>Whether files of subfolders are listed; on until the saved choice says otherwise.</summary>
    internal bool IncludeSubfolders { get; private set; } = true;

    /// <summary>The level shown, or null.</summary>
    internal BrowseNode? Level { get; private set; }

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
            return;
        }

        _localization?.Bind(_status, TextBlock.TextProperty, catalog => note.Resolve(catalog));
    }

    /// <summary>Shows a node's kind again on its row after an open settled it.</summary>
    /// <param name="node">The opened node.</param>
    internal void RefreshRow(BrowseNode node) => _tiles.Find(node)?.UpdateLanguage(Catalog);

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

    /// <summary>Lists a level on a worker, then shows it.</summary>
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
        FilesLevelListing result;
        try
        {
            var include = IncludeSubfolders;
            var token = listing.Token;
            result = await Task.Run(() => FilesListing.Create(level, include, token), token);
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

        if (!_disposed && revision == _revision && ReferenceEquals(_tree, tree))
        {
            Publish(result, select, newLevel);
        }
    }

    /// <summary>Forgets the tree: no rows, no type options, no tiles.</summary>
    internal void Clear()
    {
        _revision++;
        CancelListing();
        _tree = null;
        Level = null;
        _publishing = true;
        try
        {
            _gallery.ClearPreviewFocus();
            _filter.ReplaceItems([]);
            _types.Clear();
            _folderColumn.Show(false);
        }
        finally
        {
            _publishing = false;
        }

        _tiles.Clear();
        if (!_disposed)
        {
            _gallery.ResetScrollPositions();
        }

        UpdateStatus();
    }

    /// <summary>Detaches the controls, waits for a pending settings write and retires the toolbar and gallery.</summary>
    /// <returns>The same task on every call.</returns>
    public ValueTask DisposeAsync() => new(_disposal ??= DisposeCoreAsync());

    /// <summary>Adopts a listing: tiles, Folder column, type options, rows, count and selection.</summary>
    /// <param name="result">The listing built on the worker.</param>
    /// <param name="select">A row to select, or null.</param>
    /// <param name="newLevel">Whether the level changed.</param>
    private void Publish(FilesLevelListing result, BrowseNode? select, bool newLevel)
    {
        var catalog = Catalog;
        var tiles = new FilesTile[result.Nodes.Count];
        for (var index = 0; index < tiles.Length; index++)
        {
            var tile = _tiles.Get(result.Nodes[index], catalog);
            tile.FolderDisplay = result.Folders[index];
            tiles[index] = tile;
        }

        _publishing = true;
        try
        {
            Level = result.Level;
            _folderColumn.Show(result.IncludeSubfolders && result.HasSubfolder);
            if (newLevel)
            {
                _gallery.ClearPreviewFocus();
                _toolbar.Query = string.Empty;
                _filter.ReplaceItems([]);
                _filter.SetFilter(string.Empty, _typePredicate);
            }

            _types.ReplaceOptions(result.Options);
            _filter.ReplaceItems(tiles);
        }
        finally
        {
            _publishing = false;
        }

        if (newLevel)
        {
            _gallery.ResetScrollPositions();
        }
        else
        {
            _gallery.QueuePreviewFocusRestore();
        }

        UpdateStatus();
        if (select is not null)
        {
            Select(select);
        }
    }

    /// <summary>
    ///     Selects a listed row, which previews it, and scrolls it into view. Both wait for the table's sorted
    ///     projection, which adopts the new rows on the next dispatcher turn. A row that is not shown raises
    ///     <see cref="SelectionMissed" /> instead.
    /// </summary>
    /// <param name="node">The row's node.</param>
    private void Select(BrowseNode node)
    {
        if (_tiles.Find(node) is not { } tile)
        {
            SelectionMissed?.Invoke(this, node);
            return;
        }

        var revision = _revision;
        _gallery.DispatcherQueue.TryEnqueue(() =>
        {
            if (_disposed || revision != _revision)
            {
                return;
            }

            if (_filter.VisibleItems.Contains(tile))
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

    /// <summary>The window's catalog, or the application catalog before the window language is attached.</summary>
    private IStringCatalog Catalog => _localization?.Language.Catalog ?? (_fallbackCatalog ??= ExploreStrings.Create());

    /// <summary>Whether any of a row's types is selected in the type filter.</summary>
    /// <param name="tile">A row.</param>
    /// <returns>True when the row passes the type filter.</returns>
    private bool IsTypeSelected(FilesTile tile)
    {
        foreach (var id in BrowseTypeIds.Of(tile.Node))
        {
            if (_types.IsSelected(id))
            {
                return true;
            }
        }

        return false;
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
        if (ReferenceEquals(sender, _toolbar) && string.Equals(query, _filter.Query, StringComparison.Ordinal))
        {
            return;
        }

        _filter.SetFilter(query, _typePredicate);
        _gallery.QueuePreviewFocusRestore();
        UpdateStatus();
    }

    /// <summary>Shows "n items" or "shown of total items" for the current rows.</summary>
    private void UpdateStatus()
    {
        if (_localization is not { } localization)
        {
            return;
        }

        if (_tree is null)
        {
            localization.SetRaw(_status, TextBlock.TextProperty, string.Empty);
            return;
        }

        var shown = _filter.VisibleItems.Count;
        var total = _filter.SourceCount;
        if (shown == total)
        {
            localization.Bind(_status, TextBlock.TextProperty, "Files.Status.Count", total);
        }
        else
        {
            localization.Bind(_status, TextBlock.TextProperty, "Files.Status.Filtered", shown, total);
        }
    }

    /// <summary>Forwards the person's selection of an own row.</summary>
    /// <param name="sender">The gallery.</param>
    /// <param name="focused">The selected tile.</param>
    private void OnPreviewFocusChanged(object? sender, ThumbnailTile focused)
    {
        if (!_disposed && focused is FilesTile tile && _tiles.Owns(tile))
        {
            FocusChanged?.Invoke(this, tile.Node);
        }
    }

    /// <summary>Forwards a double-click, double-tap or Enter on an own row.</summary>
    /// <param name="sender">The gallery.</param>
    /// <param name="activated">The activated tile.</param>
    private void OnItemActivated(object? sender, ThumbnailTile activated)
    {
        if (!_disposed && activated is FilesTile tile && _tiles.Owns(tile))
        {
            Activated?.Invoke(this, tile.Node);
        }
    }

    /// <summary>Resolves every tile's type and size in the new language.</summary>
    /// <param name="sender">The window's language owner.</param>
    /// <param name="args">Unused.</param>
    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        if (_localization is { } localization)
        {
            _tiles.UpdateLanguage(localization.Language.Catalog);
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
        if (_localization is { } localization)
        {
            localization.Language.Changed -= OnLanguageChanged;
        }

        List<Exception> failures = [];
        try
        {
            Clear();
            _toolbar.Filters = null;
            _typeFilters.Dispose();
            FileTableBehavior.SetIsEnabled(_tableHost, false);
            Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetHeader(_tableHost, null);
            Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetItemsView(_tableHost, null);
            _filter.Dispose();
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
