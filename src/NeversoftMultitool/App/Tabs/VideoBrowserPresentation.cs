using System.Globalization;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Settings;
using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Localization;

namespace NeversoftMultitool;

/// <summary>Connects existing video entries and preview requests to shared filtering, layouts and table behavior.</summary>
/// <remarks>All methods run on the owning UI thread. Source enumeration, conversion and playback remain with their existing owners.</remarks>
internal sealed class VideoBrowserPresentation : IAsyncDisposable
{
    private readonly ThumbnailGallery _gallery;
    private readonly BrowserFilterToolbar _toolbar;
    private readonly Grid _tableHost;
    private readonly BrowserFilterController<VideoBrowserTile> _filter = new(SearchFields);
    private readonly List<VideoBrowserTile> _tiles = [];
    private LocalizationController? _localization;
    private VideoBrowserTile? _focused;
    private bool _disposed;
    private Task? _disposeTask;

    /// <summary>Creates one retained projection without changing the entries used by conversion.</summary>
    /// <param name="gallery">The shared native browser retaining its list schema and thumbnail layout.</param>
    /// <param name="toolbar">The shared search and layout selector.</param>
    /// <param name="tableHost">The native table host with shared sorting, sizing and copying enabled.</param>
    internal VideoBrowserPresentation(ThumbnailGallery gallery, BrowserFilterToolbar toolbar, Grid tableHost)
    {
        _gallery = gallery;
        _toolbar = toolbar;
        _tableHost = tableHost;
        Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetHeader(tableHost, gallery.ListHeader as Grid);
        Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetItemsView(tableHost, gallery.ItemsView);
        gallery.ViewMode = BrowserViewMode.List;
        gallery.ItemsView.IsSynchronizedWithCurrentItem = false;
        gallery.ItemsView.ItemsSource = _filter.VisibleItems;
        gallery.ItemsView.SelectionChanged += OnSelectionChanged;
        toolbar.SearchChanged += OnSearchChanged;
    }

    /// <summary>Requests the existing preview pipeline only for a newly focused occurrence.</summary>
    internal event EventHandler<SfdFileEntry>? PreviewRequested;

    /// <summary>Restores this workflow's layout and observes the existing window language owner once.</summary>
    /// <param name="localization">The mounted window's shared localization controller.</param>
    /// <returns>Completion of the retained toolbar's preference read.</returns>
    internal async Task InitializeAsync(LocalizationController localization)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_localization is not null) return;
        _localization = localization;
        localization.Language.Changed += OnLanguageChanged;
        OnLanguageChanged(null, EventArgs.Empty);
        var workflowPath = Path.Combine(Path.GetDirectoryName(SettingsLocation.ForApplication("NeversoftMultitool"))!, "workflow.json");
        await _toolbar.InitializeAsync(_gallery, localization,
            new BrowserViewSettings(new WorkflowSettingsStore(workflowPath), "Video"));
    }

    /// <summary>Replaces only presentation adapters after the application publishes a complete source scan.</summary>
    /// <param name="entries">The original operation entries in their existing scan order.</param>
    internal void ReplaceItems(IEnumerable<SfdFileEntry> entries)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Clear();
        var culture = _localization?.Language.Culture ?? CultureInfo.GetCultureInfo("en-US");
        var pseudo = _localization?.Language.IsPseudoLocalized == true;
        var catalog = _localization?.Language.Catalog ?? ExploreStrings.Create(culture);
        var shared = SharedStrings.Create(culture, pseudo);
        foreach (var entry in entries) _tiles.Add(new VideoBrowserTile(entry, catalog, shared));
        _filter.ReplaceItems(_tiles);
        _gallery.ResetScrollPositions();
    }

    /// <summary>Retires source adapters and preview focus while retaining search text, layout and column widths.</summary>
    internal void Clear()
    {
        if (_disposed) return;
        _focused = null;
        _gallery.ItemsView.SelectedItem = null;
        _filter.ReplaceItems([]);
        foreach (var tile in _tiles) tile.Dispose();
        _tiles.Clear();
        _gallery.ResetScrollPositions();
    }

    /// <summary>Searches stable source names and paths without reading media or changing operation checks.</summary>
    /// <param name="tile">The retained adapter.</param>
    /// <returns>The original filename, relative path and complete source path.</returns>
    private static IEnumerable<string?> SearchFields(VideoBrowserTile tile) =>
        [tile.FileName, tile.Reference.RelativePath, tile.FilePath];

    /// <summary>Changes visibility while preserving a hidden preview and all conversion checks.</summary>
    /// <param name="sender">The shared toolbar.</param>
    /// <param name="args">The native query-change notification.</param>
    private void OnSearchChanged(object? sender, EventArgs args)
    {
        if (_disposed) return;
        _filter.SetFilter(_toolbar.Query);
        // A sorted table queues its source reset first; restore only after that committed projection.
        _gallery.DispatcherQueue.TryEnqueue(RestoreFocusedSelection);
    }

    /// <summary>Restores a visible retained focus after filtering without replaying its media.</summary>
    private void RestoreFocusedSelection()
    {
        if (_disposed) return;
        if (_focused is not null && _filter.VisibleItems.Contains(_focused) && _gallery.ItemsView.Items.Contains(_focused))
            _gallery.ItemsView.SelectedItem = _focused;
    }

    /// <summary>Ignores transient native deselection during filtering, sorting and mode changes.</summary>
    /// <param name="sender">The retained native item view.</param>
    /// <param name="args">The native selection notification.</param>
    private void OnSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_disposed || _filter.IsUpdating || _gallery.ItemsView.SelectedItem is not VideoBrowserTile tile ||
            ReferenceEquals(tile, _focused) || !_tiles.Contains(tile)) return;
        _focused = tile;
        PreviewRequested?.Invoke(this, tile.Reference);
    }

    /// <summary>Refreshes existing tile tooltips and captions without resetting query, focus or playback.</summary>
    /// <param name="sender">The window's existing language owner.</param>
    /// <param name="args">The committed display-language notification.</param>
    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        if (_disposed || _localization is null) return;
        var language = _localization.Language;
        var shared = SharedStrings.Create(language.Culture, language.IsPseudoLocalized);
        foreach (var tile in _tiles) tile.SetDisplayCatalog(language.Catalog, shared);
    }

    /// <summary>Detaches presentation immediately and drains accepted workflow-preference writes once.</summary>
    /// <returns>The retained shutdown task; original operation entries remain caller-owned.</returns>
    public ValueTask DisposeAsync() => new(_disposeTask ??= DisposeCoreAsync());

    /// <summary>Retires table observers before disposing its source projection and the native gallery.</summary>
    /// <returns>Completion of queued toolbar preference writes.</returns>
    private async Task DisposeCoreAsync()
    {
        Clear();
        _disposed = true;
        _gallery.ItemsView.SelectionChanged -= OnSelectionChanged;
        _toolbar.SearchChanged -= OnSearchChanged;
        if (_localization is not null) _localization.Language.Changed -= OnLanguageChanged;
        _localization = null;
        PreviewRequested = null;
        FileTableBehavior.SetIsEnabled(_tableHost, false);
        Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetHeader(_tableHost, null);
        Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetItemsView(_tableHost, null);
        _gallery.ItemsView.ItemsSource = null;
        _filter.Dispose();
        _gallery.Dispose();
        await _toolbar.DisposeAsync();
    }
}
