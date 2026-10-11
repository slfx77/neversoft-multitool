using System.ComponentModel;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Settings;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.WinUI.Localization;
using SharedTable = Slfx77.Multitool.WinUI.Tables.FileTableBehavior;

namespace NeversoftMultitool;

/// <summary>Connects original audio rows to Shared hierarchy filtering, view preferences and bounded artwork.</summary>
internal sealed class AudioBrowserPresentation : IAsyncDisposable
{
    private readonly ThumbnailGallery _gallery;
    private readonly BrowserFilterToolbar _toolbar;
    private readonly BrowserTypeFilterSelection _types = new();
    private readonly BrowserTypeFilterControl _typeFilters = new();
    private readonly ThumbnailCacheControl _cacheControl;
    private readonly Grid _tableHost;
    private readonly Action<Exception> _failure;
    private readonly Dictionary<IListEntry, AudioBrowserTile> _tiles = new(ReferenceEqualityComparer.Instance);
    private readonly BrowserFilterController<AudioBrowserTile> _filter;
    private readonly List<MediaInputOwner> _retiring = [];
    private IReadOnlyList<AudioFileEntry> _parents = [];
    private IStringCatalog _catalog = ExploreStrings.Create();
    private LocalizationController? _localization;
    private ApplicationThumbnailCache? _cache;
    private DecodedMediaProviderChain? _decoders;
    private ExploreSourceLifetime? _source;
    private ThumbnailLoader<IListEntry>? _loader;
    private MediaInputOwner? _owner;
    private long _revision;
    private bool _restoring;
    private bool _refreshQueued;
    private bool _disposed;
    private bool _galleryDisposed;
    private Task? _disposal;

    /// <summary>Attaches retained native controls without enumerating bank children or opening media.</summary>
    /// <param name="gallery">The Shared list and thumbnail view.</param>
    /// <param name="toolbar">The Shared visibility-only search and view selector.</param>
    /// <param name="cacheControl">The existing application-cache action.</param>
    /// <param name="tableHost">The native sortable-table host.</param>
    /// <param name="failure">Reports presentation failures to the owning window.</param>
    internal AudioBrowserPresentation(ThumbnailGallery gallery, BrowserFilterToolbar toolbar,
        ThumbnailCacheControl cacheControl, Grid tableHost, Action<Exception> failure)
    {
        _gallery = gallery;
        _toolbar = toolbar;
        _cacheControl = cacheControl;
        _tableHost = tableHost;
        _failure = failure;
        _filter = new BrowserFilterController<AudioBrowserTile>(
            tile => [tile.FileName, tile.Parent.FileName, tile.RelativePath, tile.AudioFormatDisplay,
                tile.FolderDisplay, tile.StatusDisplay, tile.Metadata],
            tile => tile.IsParent && tile.Parent.CachedChildren is { } children
                ? children.Select(GetTile).ToArray() : [],
            tile => tile.IsParent && tile.Parent.IsExpanded);
        SharedTable.SetHeader(tableHost, gallery.ListHeader as Grid);
        SharedTable.SetItemsView(tableHost, gallery.ItemsView);
        gallery.ViewMode = BrowserViewMode.List;
        gallery.ItemsView.IsSynchronizedWithCurrentItem = false;
        gallery.ItemsView.ItemsSource = _filter.VisibleItems;
        gallery.ItemsView.SelectionChanged += OnSelectionChanged;
        gallery.ThumbnailRequested += OnThumbnailRequested;
        gallery.ViewModeChanged += OnViewModeChanged;
        gallery.ItemContextRequested += OnContextRequested;
        toolbar.SearchChanged += OnSearchChanged;
        _types.Changed += OnSearchChanged;
        toolbar.Filters = _typeFilters;
        toolbar.SettingsFailed += OnFailure;
        cacheControl.Failed += OnFailure;
    }

    /// <summary>The exact focused source row, including while it is hidden by search or collapse.</summary>
    internal IListEntry? SelectedEntry { get; private set; }
    /// <summary>Requests playback only for an actual different user-selected original occurrence.</summary>
    internal event EventHandler<IListEntry>? PreviewRequested;
    /// <summary>Requests lazy expansion through the existing pane decoder without selecting or playing the bank.</summary>
    internal event EventHandler<AudioFileEntry>? ExpansionRequested;
    /// <summary>Rejects UI work after source replacement, cancellation or shutdown.</summary>
    private bool IsCurrent => !_disposed && _source is { } source && !source.Snapshot.CancellationToken.IsCancellationRequested;

    /// <summary>Borrows the window's cache and decoder registry without creating another service owner.</summary>
    /// <param name="cache">The application's existing bounded thumbnail cache.</param>
    /// <param name="decoders">The window's optional fallback providers.</param>
    internal void Configure(ApplicationThumbnailCache cache, DecodedMediaProviderChain decoders)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(decoders);
        if (_cache is not null && (!ReferenceEquals(_cache, cache) || !ReferenceEquals(_decoders, decoders)))
        {
            throw new InvalidOperationException("The audio browser services are already configured.");
        }
        _cache = cache;
        _decoders = decoders;
        if (_localization is { } localization)
        {
            _cacheControl.Initialize(cache, localization, "Audio.ThumbnailCache.Clear");
        }
    }

    /// <summary>Restores the Audio view mode and connects live captions without touching playback or expansion.</summary>
    /// <param name="localization">The existing window language owner.</param>
    /// <returns>Completion of the Shared view-preference read.</returns>
    internal async Task InitializeAsync(LocalizationController localization)
    {
        if (_disposed || _localization is not null)
        {
            return;
        }
        _localization = localization;
        _typeFilters.Initialize(_types, localization, "Audio.FilterTypes");
        _catalog = localization.Language.Catalog;
        localization.Language.Changed += OnLanguageChanged;
        if (_cache is { } cache)
        {
            _cacheControl.Initialize(cache, localization, "Audio.ThumbnailCache.Clear");
        }
        foreach (var tile in _tiles.Values)
        {
            tile.UpdateLanguage(_catalog);
        }
        var path = Path.Combine(Path.GetDirectoryName(SettingsLocation.ForApplication("NeversoftMultitool"))!, "workflow.json");
        await _toolbar.InitializeAsync(_gallery, localization,
            new BrowserViewSettings(new WorkflowSettingsStore(path), "Audio"));
    }

    /// <summary>Adopts a completed catalog only after previous artwork readers and failed cleanup attempts drain.</summary>
    /// <param name="parents">Original source files, never copied into a separate conversion-selection model.</param>
    /// <param name="source">The exact completed lifetime that owns those rows and their children.</param>
    /// <returns>Completion of attachment; obsolete replacement callbacks cannot attach.</returns>
    internal async Task ReplaceItemsAsync(IReadOnlyList<AudioFileEntry> parents, ExploreSourceLifetime source)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsCurrent && ReferenceEquals(source, _source) && parents.SequenceEqual(_parents, ReferenceEqualityComparer.Instance))
        {
            return;
        }
        var entries = parents.ToArray();
        var revision = ++_revision;
        await ClearCoreAsync();
        if (_disposed || revision != _revision)
        {
            return;
        }
        source.Snapshot.CancellationToken.ThrowIfCancellationRequested();
        var decoders = _decoders ?? throw new InvalidOperationException("Audio browser services have not been configured.");
        MediaInputLease? lease = null;
        AudioBrowserThumbnailProducer? producer = null;
        ThumbnailLoader<IListEntry>? loader = null;
        try
        {
            lease = source.AcquireLease();
            producer = new AudioBrowserThumbnailProducer(source, _cache, decoders);
            var scale = _gallery.XamlRoot?.RasterizationScale ?? 1;
            var pixels = Math.Clamp((int)Math.Ceiling(ThumbnailGallery.ThumbnailCellDips * scale), 1, 1024);
            loader = new ThumbnailLoader<IListEntry>(_gallery.DispatcherQueue, pixels, scale);
        }
        catch (Exception failure)
        {
            List<IAsyncDisposable> owners = [];
            if (loader is not null) { owners.Add(loader); }
            if (producer is not null) { owners.Add(producer); }
            if (lease is not null) { owners.Add(lease); }
            _retiring.Add(new MediaInputOwner([.. owners]));
            try { await RetireOwnersAsync(); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
        _owner = new MediaInputOwner(loader, producer, lease);
        _loader = loader;
        _source = source;
        _parents = entries;
        try
        {
            loader.BeginContentSession(producer.Produce, source.Snapshot.CancellationToken);
            foreach (var parent in entries)
            {
                parent.PropertyChanged += OnParentChanged;
            }
            _types.ReplaceOptions(entries.GroupBy(FormatIdentity, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => new BrowserTypeFilterOption(group.Key, group.Key, group.LongCount())));
            Refresh();
        }
        catch (Exception failure)
        {
            try { await ClearCoreAsync(); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }

    /// <summary>Reprojects only already cached children, retaining expansion, exact focus and existing artwork.</summary>
    internal void Refresh()
    {
        if (!IsCurrent)
        {
            return;
        }
        _filter.ReplaceItems(_parents.Select(GetTile));
        _gallery.DispatcherQueue.TryEnqueue(RestoreFocus);
    }

    /// <summary>Creates one retained adapter per exact parent or child reference.</summary>
    /// <param name="entry">The original row from the completed catalog.</param>
    /// <returns>Its stable presentation wrapper.</returns>
    private AudioBrowserTile GetTile(IListEntry entry)
    {
        if (!_tiles.TryGetValue(entry, out var tile))
        {
            tile = new AudioBrowserTile(entry, _catalog);
            _tiles.Add(entry, tile);
            tile.PropertyChanged += OnTileMetadataChanged;
        }
        else if (tile.IsParent)
        {
            // CachedChildren is populated without a property event; refresh its projected count after lazy loading.
            tile.RefreshRow();
        }
        return tile;
    }

    /// <summary>Reevaluates search when Shared publishes metadata for an already admitted original tile.</summary>
    /// <param name="sender">The retained tile whose existing thumbnail request completed.</param>
    /// <param name="args">The Shared metadata notification; ordinary row refresh notifications are ignored.</param>
    /// <remarks>No hidden item is decoded to satisfy a query. Existing focus, checks and cached bank children remain authoritative.</remarks>
    private void OnTileMetadataChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ThumbnailTile.MediaMetadata)
            && sender is AudioBrowserTile tile
            && _tiles.TryGetValue(tile.Reference, out var current) && ReferenceEquals(current, tile))
        {
            OnParentChanged(sender, args);
        }
    }

    /// <summary>Coalesces background metadata changes instead of rescanning the projection for every column notification.</summary>
    /// <param name="sender">An original parent row.</param>
    /// <param name="args">The changed source metadata.</param>
    private void OnParentChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!IsCurrent || _refreshQueued)
        {
            return;
        }
        _refreshQueued = true;
        if (!_gallery.DispatcherQueue.TryEnqueue(() =>
            {
                _refreshQueued = false;
                try { Refresh(); }
                catch (Exception error) { _failure(error); }
            }))
        {
            _refreshQueued = false;
        }
    }

    /// <summary>Uses the containing file's codec identity for a bank and all its cached children.</summary>
    /// <param name="entry">The original root row; lazy expansion never changes its format.</param>
    /// <returns>The invariant codec name, or the shared unknown-value localization key.</returns>
    private static string FormatIdentity(AudioFileEntry entry) => string.IsNullOrWhiteSpace(entry.AudioFormat)
        ? "SceneInspection.Unknown" : entry.AudioFormat;

    /// <summary>Combines Shared's cached hierarchy search and format visibility without changing exports or playback.</summary>
    /// <param name="sender">The Shared search toolbar or type-selection controller.</param>
    /// <param name="args">The committed query or format-visibility notification.</param>
    private void OnSearchChanged(object? sender, EventArgs args)
    {
        if (!_disposed)
        {
            _filter.SetFilter(_toolbar.Query, tile => _types.IsSelected(FormatIdentity(tile.Parent)));
            _gallery.DispatcherQueue.TryEnqueue(RestoreFocus);
        }
    }

    /// <summary>Restores the current visible focus after Shared preserves each mode's scroll position.</summary>
    /// <param name="sender">The retained native gallery.</param>
    /// <param name="args">The completed view-mode transition.</param>
    private void OnViewModeChanged(object? sender, EventArgs args) => _gallery.DispatcherQueue.TryEnqueue(RestoreFocus);

    /// <summary>Restores native selection without creating another playback request.</summary>
    private void RestoreFocus()
    {
        if (!IsCurrent || SelectedEntry is null || !_tiles.TryGetValue(SelectedEntry, out var tile)
            || !_filter.VisibleItems.Contains(tile) || !_gallery.ItemsView.Items.Contains(tile))
        {
            return;
        }
        _restoring = true;
        try { _gallery.ItemsView.SelectedItem = tile; }
        finally { _restoring = false; }
    }

    /// <summary>Accepts only a different exact row selected by the user, ignoring transient layout deselection.</summary>
    /// <param name="sender">The existing native items view.</param>
    /// <param name="args">The current selection notification.</param>
    private void OnSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!IsCurrent || _restoring || _filter.IsUpdating || SharedTable.GetIsUpdating(_tableHost)
            || _gallery.ItemsView.SelectedItem is not AudioBrowserTile tile || ReferenceEquals(SelectedEntry, tile.Reference)
            || !_tiles.TryGetValue(tile.Reference, out var current) || !ReferenceEquals(current, tile))
        {
            return;
        }
        SelectedEntry = tile.Reference;
        PreviewRequested?.Invoke(this, tile.Reference);
    }

    /// <summary>Offers lazy bank expansion in both native modes without changing focused playback.</summary>
    /// <param name="sender">The Shared gallery.</param>
    /// <param name="args">The validated current tile and menu items.</param>
    private void OnContextRequested(object? sender, ThumbnailContextRequestedEventArgs args)
    {
        if (!IsCurrent || args.Tile is not AudioBrowserTile { IsParent: true } tile || !tile.Parent.IsExpandable)
        {
            return;
        }
        var command = new MenuFlyoutItem();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(command, "Audio.ExpandBank");
        LiveText.Bind(command, MenuFlyoutItem.TextProperty, tile.Parent.IsExpanded ? "AudioBrowser.Collapse" : "AudioBrowser.Expand");
        command.Click += (_, _) =>
        {
            if (IsCurrent && _tiles.TryGetValue(tile.Reference, out var current) && ReferenceEquals(current, tile))
            {
                ExpansionRequested?.Invoke(this, tile.Parent);
            }
        };
        args.Items.Add(command);
    }

    /// <summary>Queues artwork only for a realized original row still owned by this projection.</summary>
    /// <param name="sender">The retained gallery.</param>
    /// <param name="tile">The current realized wrapper.</param>
    private void OnThumbnailRequested(object? sender, ThumbnailTile tile)
    {
        if (IsCurrent && tile is AudioBrowserTile audio && _tiles.TryGetValue(audio.Reference, out var current)
            && ReferenceEquals(audio, current))
        {
            _loader?.Request(audio);
        }
    }

    /// <summary>Updates existing display metadata and query visibility without retiring playback or artwork.</summary>
    /// <param name="sender">The shared window language owner.</param>
    /// <param name="args">The committed language change.</param>
    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        if (!_disposed && _localization is { } localization)
        {
            _catalog = localization.Language.Catalog;
            foreach (var tile in _tiles.Values) { tile.UpdateLanguage(_catalog); }
            Refresh();
        }
    }

    /// <summary>Forwards asynchronous Shared-control failures through the injected window callback.</summary>
    /// <param name="sender">The reporting Shared control.</param>
    /// <param name="error">The original failure.</param>
    private void OnFailure(object? sender, Exception error) => _failure(error);

    /// <summary>Invalidates pending source attachment before synchronously detaching current rows.</summary>
    /// <returns>Completion of loader, producer and source-lease retirement, retaining failed owners for retry.</returns>
    internal Task ClearAsync()
    {
        _revision++;
        return ClearCoreAsync();
    }

    /// <summary>Removes native references before draining artwork workers and prepared inputs in dependency order.</summary>
    /// <returns>Completion after retained cleanup attempts finish.</returns>
    private async Task ClearCoreAsync()
    {
        _source = null;
        SelectedEntry = null;
        _loader = null;
        if (_owner is { } owner) { _retiring.Add(owner); _owner = null; }
        _filter.ReplaceItems([]);
        _types.ReplaceOptions([]);
        foreach (var parent in _parents) { parent.PropertyChanged -= OnParentChanged; }
        foreach (var tile in _tiles.Values)
        {
            tile.PropertyChanged -= OnTileMetadataChanged;
            tile.Dispose();
        }
        _tiles.Clear();
        _parents = [];
        if (!_disposed) { _gallery.ResetScrollPositions(); }
        await RetireOwnersAsync();
    }

    /// <summary>Retries unfinished ordered cleanup without repeating already successful releases.</summary>
    /// <returns>Completion or the original retained cleanup failures.</returns>
    private async Task RetireOwnersAsync()
    {
        List<Exception> failures = [];
        foreach (var owner in _retiring.ToArray())
        {
            try { await owner.DisposeAsync(); _retiring.Remove(owner); }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0) { throw new AggregateException("Audio artwork retirement failed.", failures); }
    }

    /// <summary>Closes admission and shares one retryable retirement attempt with concurrent pane shutdown.</summary>
    /// <returns>Completion after artwork and accepted settings/cache operations have drained.</returns>
    public ValueTask DisposeAsync()
    {
        if (_disposal is not null && !_disposal.IsFaulted && !_disposal.IsCanceled)
        {
            return new ValueTask(_disposal);
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _disposal = completion.Task;
        if (!_disposed)
        {
            _disposed = true;
            _gallery.ItemsView.SelectionChanged -= OnSelectionChanged;
            _gallery.ThumbnailRequested -= OnThumbnailRequested;
            _gallery.ViewModeChanged -= OnViewModeChanged;
            _gallery.ItemContextRequested -= OnContextRequested;
            _toolbar.SearchChanged -= OnSearchChanged;
            _types.Changed -= OnSearchChanged;
            _toolbar.Filters = null;
            _typeFilters.Dispose();
            _toolbar.SettingsFailed -= OnFailure;
            _cacheControl.Failed -= OnFailure;
            FileTableBehavior.SetIsEnabled(_tableHost, false);
            SharedTable.SetHeader(_tableHost, null);
            SharedTable.SetItemsView(_tableHost, null);
            if (_localization is { } localization) { localization.Language.Changed -= OnLanguageChanged; }
        }
        _ = CompleteDisposalAsync(completion);
        return new ValueTask(_disposal);
    }

    /// <summary>Attempts all independent presentation cleanup while retaining failed ownership for a later retry.</summary>
    /// <param name="completion">The already-published retirement marker.</param>
    /// <returns>Completion after success or all failures have been transferred to the marker.</returns>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        List<Exception> failures = [];
        try { await ClearAsync(); } catch (Exception error) { failures.Add(error); }
        try { await _toolbar.DisposeAsync(); } catch (Exception error) { failures.Add(error); }
        try { await _cacheControl.DisposeAsync(); } catch (Exception error) { failures.Add(error); }
        if (!_galleryDisposed)
        {
            try { _gallery.Dispose(); _galleryDisposed = true; } catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0) { completion.TrySetException(new AggregateException("Audio browser cleanup failed.", failures)); }
        else { completion.TrySetResult(); }
    }
}
