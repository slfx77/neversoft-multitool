using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Settings;
using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.WinUI.Localization;
using SharedTable = Slfx77.Multitool.WinUI.Tables.FileTableBehavior;

namespace NeversoftMultitool;

/// <summary>Connects Models and Levels to Shared browser controls while preserving their original rows and jobs.</summary>
internal sealed class MeshBrowserPresentation : IAsyncDisposable
{
    private readonly ThumbnailGallery _gallery;
    private readonly IGalleryFilterHeader _toolbar;
    private readonly ThumbnailCacheControl _cacheControl;
    private readonly Grid _tableHost;
    private readonly string _workflowId;
    private readonly Action<Exception> _failure;
    private readonly Dictionary<MeshFileEntry, MeshBrowserTile> _tiles = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<MeshFileEntry> _visible = new(ReferenceEqualityComparer.Instance);
    private readonly BrowserFilterController<MeshBrowserTile> _filter;
    private readonly BrowserTypeFilterSelection _typeSelection = new();
    private readonly BrowserTypeFilterControl _typeFilters = new();
    private readonly RetainedAsyncDisposal _retiringOwners = new();
    private IReadOnlyList<MeshFileEntry> _entries = [];
    private IStringCatalog _catalog = ExploreStrings.Create();
    private LocalizationController? _localization;
    private ApplicationThumbnailCache? _cache;
    private ExploreSourceLifetime? _source;
    private ThumbnailLoader<MeshFileEntry>? _loader;
    private MediaInputOwner? _owner;
    private long _revision;
    private bool _active;
    private bool _batchChecks;
    private bool _updatingTypes;
    private bool _disposed;
    private bool _galleryDisposed;
    private Task? _disposal;
    private Task? _thumbnailRefresh;
    private double _thumbnailScale = 1;

    /// <summary>Attaches existing native controls without reading any source or taking ownership of the window cache.</summary>
    /// <param name="gallery">The workflow's retained Shared gallery.</param>
    /// <param name="toolbar">The Shared search and view toolbar.</param>
    /// <param name="cacheControl">The Shared application-cache action.</param>
    /// <param name="tableHost">The existing native table behavior host.</param>
    /// <param name="workflowId">The stable view-preference and automation namespace.</param>
    /// <param name="failure">Reports asynchronous presentation failures to the owning pane.</param>
    internal MeshBrowserPresentation(ThumbnailGallery gallery, IGalleryFilterHeader toolbar,
        ThumbnailCacheControl cacheControl, Grid tableHost, string workflowId, Action<Exception> failure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);
        ArgumentNullException.ThrowIfNull(failure);
        _gallery = gallery;
        _toolbar = toolbar;
        _cacheControl = cacheControl;
        _tableHost = tableHost;
        _workflowId = workflowId;
        _failure = failure;
        _filter = new BrowserFilterController<MeshBrowserTile>(tile =>
            [tile.FileName, tile.RelativePath, tile.FilePath, tile.FormatDisplay, tile.StatusDisplay, tile.Caption]);
        SharedTable.SetHeader(tableHost, gallery.ListHeader as Grid);
        SharedTable.SetItemsView(tableHost, gallery.ItemsView);
        gallery.ViewMode = BrowserViewMode.List;
        gallery.ItemsView.IsSynchronizedWithCurrentItem = false;
        gallery.ItemsView.ItemsSource = _filter.VisibleItems;
        gallery.ConfigurePreviewFocus(
            () => !IsCurrent || _updatingTypes || _filter.IsUpdating || SharedTable.GetIsUpdating(_tableHost),
            tile => IsCurrent && tile is MeshBrowserTile mesh && _tiles.TryGetValue(mesh.Entry, out var current)
                && ReferenceEquals(mesh, current));
        gallery.PreviewFocusChanged += OnPreviewFocusChanged;
        gallery.ThumbnailRequested += OnThumbnailRequested;
        gallery.ThumbnailScaleChanged += OnThumbnailScaleChanged;
        toolbar.SearchChanged += OnSearchChanged;
        _typeSelection.Changed += OnSearchChanged;
        toolbar.Filters = _typeFilters;
        toolbar.SettingsFailed += OnFailure;
        cacheControl.Failed += OnFailure;
    }

    /// <summary>The exact focused row, including while a visibility-only filter hides it.</summary>
    internal MeshFileEntry? SelectedEntry => (_gallery.PreviewFocusedItem as MeshBrowserTile)?.Entry;
    /// <summary>The unchanged user query owned by the Shared toolbar.</summary>
    internal string Query => _toolbar.Query;
    /// <summary>Requests a preview only for an actual different user-selected occurrence.</summary>
    internal event EventHandler<MeshFileEntry?>? PreviewRequested;
    /// <summary>Reports authoritative export-check changes independently of preview focus.</summary>
    internal event EventHandler? ChecksChanged;
    /// <summary>Rejects requests after detachment, shutdown, or source-generation cancellation.</summary>
    private bool IsCurrent => !_disposed && _active && _source?.Snapshot.CancellationToken.IsCancellationRequested != true;

    /// <summary>Borrows the window's bounded disk cache for all future thumbnail sessions.</summary>
    /// <param name="cache">The application-wide cache owner.</param>
    internal void ConfigureThumbnailCache(ApplicationThumbnailCache cache)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(cache);
        if (_cache is not null && !ReferenceEquals(_cache, cache))
        {
            throw new InvalidOperationException("The mesh browser already has a thumbnail cache.");
        }
        _cache = cache;
        if (_localization is { } localization)
        {
            _cacheControl.Initialize(cache, localization, _workflowId + ".ThumbnailCache.Clear");
        }
    }

    /// <summary>Restores only the workflow view mode and connects live display-language updates.</summary>
    /// <param name="localization">The existing window localization owner.</param>
    /// <returns>Completion of the Shared preference read.</returns>
    internal async Task InitializeAsync(LocalizationController localization)
    {
        if (_disposed || _localization is not null)
        {
            return;
        }
        ArgumentNullException.ThrowIfNull(localization);
        _localization = localization;
        _typeFilters.Initialize(_typeSelection, localization, _workflowId + ".FilterTypes");
        _catalog = localization.Language.Catalog;
        localization.Language.Changed += OnLanguageChanged;
        if (_cache is { } cache)
        {
            _cacheControl.Initialize(cache, localization, _workflowId + ".ThumbnailCache.Clear");
        }
        foreach (var tile in _tiles.Values)
        {
            tile.UpdateLanguage(_catalog);
        }
        var path = Path.Combine(Path.GetDirectoryName(SettingsLocation.ForApplication("NeversoftMultitool"))!, "workflow.json");
        await _toolbar.InitializeAsync(_gallery, localization,
            new BrowserViewSettings(new WorkflowSettingsStore(path), _workflowId));
    }

    /// <summary>Adopts exact original rows after draining the previous thumbnail session and retaining their common input.</summary>
    /// <param name="entries">A completed scan's rows; source owners must match by reference.</param>
    /// <returns>Completion after replacement, or a retained cleanup failure; superseded replacements never attach.</returns>
    internal async Task ReplaceItemsAsync(IReadOnlyList<MeshFileEntry> entries)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(entries);
        if (IsCurrent && entries.SequenceEqual(_entries, ReferenceEqualityComparer.Instance))
        {
            return;
        }
        var captured = entries.ToArray();
        var source = captured.FirstOrDefault()?.SourceLifetime;
        if (captured.Any(entry => !ReferenceEquals(entry.SourceLifetime, source)))
        {
            throw new ArgumentException("Mesh browser rows must belong to one completed source.", nameof(entries));
        }
        var revision = ++_revision;
        await ClearCoreAsync();
        if (_disposed || revision != _revision)
        {
            return;
        }
        await CreateThumbnailOwnerAsync(source);
        _source = source;
        _entries = captured;
        _active = true;
        try
        {
            foreach (var entry in captured)
            {
                if (_tiles.ContainsKey(entry))
                {
                    continue;
                }
                var tile = new MeshBrowserTile(entry, _catalog, TitlesByLevelName);
                tile.BindExportCheck(() => entry.IsChecked, value =>
                {
                    if (IsCurrent && _tiles.ContainsKey(entry))
                    {
                        entry.IsChecked = value;
                    }
                });
                _tiles.Add(entry, tile);
                entry.PropertyChanged += OnEntryChanged;
            }
            _updatingTypes = true;
            try
            {
                _typeSelection.ReplaceOptions(captured.GroupBy(TypeId, StringComparer.Ordinal)
                    .OrderBy(group => group.Key, StringComparer.Ordinal)
                    .Select(group => new BrowserTypeFilterOption(group.Key, group.Key, group.LongCount())));
                _filter.SetFilter(_toolbar.Query, MatchesType);
                _filter.ReplaceItems(ShownOrder(captured.Select(entry => _tiles[entry])));
            }
            finally { _updatingTypes = false; }
            UpdateVisible();
        }
        catch (Exception attachmentError)
        {
            try { await ClearCoreAsync(); }
            catch (Exception cleanupError) { throw new AggregateException(attachmentError, cleanupError); }
            throw;
        }
    }

    /// <summary>Creates the existing bounded worker and producer only after their predecessor has retired.</summary>
    /// <param name="source">The exact retained catalog source, or null for an empty catalog.</param>
    /// <returns>Completion after ownership and the source callback are registered.</returns>
    private async Task CreateThumbnailOwnerAsync(ExploreSourceLifetime? source)
    {
        source?.Snapshot.CancellationToken.ThrowIfCancellationRequested();
        MediaInputLease? lease = null;
        MeshBrowserThumbnailProducer? producer = null;
        ThumbnailLoader<MeshFileEntry>? loader = null;
        try
        {
            lease = source?.AcquireLease();
            producer = new MeshBrowserThumbnailProducer(_cache);
            var scale = _gallery.ThumbnailScale;
            var pixels = Math.Clamp((int)Math.Ceiling(ThumbnailGallery.ThumbnailCellDips * scale), 1, 1024);
            loader = new ThumbnailLoader<MeshFileEntry>(_gallery.DispatcherQueue, pixels, scale);
            _thumbnailScale = scale;
        }
        catch (Exception creationError)
        {
            var owners = new List<IAsyncDisposable>();
            if (loader is not null)
            {
                owners.Add(loader);
            }
            if (producer is not null)
            {
                owners.Add(producer);
            }
            if (lease is not null)
            {
                owners.Add(lease);
            }
            var retiring = _retiringOwners.Own(new MediaInputOwner([.. owners]));
            try { await RetireOwnersAsync(retiring); }
            catch (Exception cleanupError) { throw new AggregateException(creationError, cleanupError); }
            throw;
        }
        _owner = lease is null ? new MediaInputOwner(loader, producer) : new MediaInputOwner(loader, producer, lease);
        _loader = loader;
        try
        {
            loader.BeginContentSession(producer.ProduceGallery, source?.Snapshot.CancellationToken ?? CancellationToken.None);
        }
        catch (Exception attachmentError)
        {
            var retiring = _retiringOwners.Own(_owner);
            _owner = null;
            _loader = null;
            try { await RetireOwnersAsync(retiring); }
            catch (Exception cleanupError) { throw new AggregateException(attachmentError, cleanupError); }
            throw;
        }
    }

    /// <summary>Coalesces display-scale changes through one observed thumbnail-only replacement.</summary>
    /// <param name="sender">The retained gallery.</param>
    /// <param name="args">The actual display-scale change.</param>
    private async void OnThumbnailScaleChanged(object? sender, EventArgs args)
    {
        if (!IsCurrent || (_loader is not null && _thumbnailScale == _gallery.ThumbnailScale) ||
            _thumbnailRefresh is { IsCompleted: false })
        {
            return;
        }
        var revision = _revision;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _thumbnailRefresh = completion.Task;
        _ = RefreshThumbnailScaleAsync(_source, revision, completion);
        try { await completion.Task; }
        catch (Exception error)
        {
            if (IsCurrent && revision == _revision)
            {
                try
                {
                    _failure(error);
                }
                catch (Exception reportingFailure)
                {
                    System.Diagnostics.Debug.WriteLine(reportingFailure);
                }
            }
        }
    }

    /// <summary>Drains artwork before replacing its producer, preserving catalog, checks, focus and the live preview.</summary>
    /// <param name="source">The catalog source captured before any cancellation callback can reenter.</param>
    /// <param name="revision">The source generation admitted by the change event.</param>
    /// <param name="completion">The refresh registered before retirement, also awaited by source reset and shutdown.</param>
    /// <returns>Completion after the registered outcome is settled.</returns>
    private async Task RefreshThumbnailScaleAsync(ExploreSourceLifetime? source, long revision,
        TaskCompletionSource completion)
    {
        try
        {
            while (IsCurrent && revision == _revision && ReferenceEquals(source, _source) &&
                   (_loader is null || _thumbnailScale != _gallery.ThumbnailScale))
            {
                var retiring = _owner is { } owner ? _retiringOwners.Own(owner) : null;
                _owner = null;
                _loader = null;
                await RetireOwnersAsync(retiring);
                if (!IsCurrent || revision != _revision || !ReferenceEquals(source, _source))
                {
                    break;
                }
                foreach (var tile in _tiles.Values.ToArray())
                {
                    tile.Reset();
                }
                if (!IsCurrent || revision != _revision || !ReferenceEquals(source, _source))
                {
                    break;
                }
                await CreateThumbnailOwnerAsync(source);
                foreach (var tile in _filter.VisibleItems.ToArray())
                {
                    if (!IsCurrent || revision != _revision || !ReferenceEquals(source, _source))
                    {
                        break;
                    }
                    if (tile.IsRealized)
                    {
                        _loader?.Request(tile);
                    }
                }
            }
            completion.TrySetResult();
        }
        catch (Exception error)
        {
            completion.TrySetException(error);
        }
    }

    /// <summary>Answers visibility from the Shared projection rather than implementing a second search rule.</summary>
    /// <param name="entry">An original scanned row.</param>
    /// <returns>Whether the same row belongs to the active visible projection.</returns>
    internal bool MatchesFilter(MeshFileEntry entry) => IsCurrent && _visible.Contains(entry);

    /// <summary>The first row the list shows, in its current order, or null when none is shown.</summary>
    internal MeshFileEntry? FirstVisibleEntry => IsCurrent ? _filter.VisibleItems.FirstOrDefault()?.Entry : null;

    /// <summary>Puts the rows in the order the list shows them until a column sort is chosen.</summary>
    /// <param name="tiles">The tiles in scan order, which export and output naming keep using.</param>
    /// <returns>
    ///     The same order for Models. For Levels, the levels the game names first in scan order, then the rows known
    ///     only by their file name, by file name, so the page opens on a level the game lists.
    /// </returns>
    private IEnumerable<MeshBrowserTile> ShownOrder(IEnumerable<MeshBrowserTile> tiles)
    {
        if (!TitlesByLevelName)
        {
            return tiles;
        }
        var all = tiles.ToArray();
        return all.Where(static tile => tile.HasLevelName).Concat(all.Where(static tile => !tile.HasLevelName)
            .OrderBy(static tile => tile.FileName, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Whether tiles take the level's own name as their title, as the Levels list shows it; Models keeps its titles.</summary>
    internal bool TitlesByLevelName { get; init; }

    /// <summary>The level name the Levels list shows for a row, or null for a row it does not hold.</summary>
    internal string? LevelLabelOf(MeshFileEntry entry) => _tiles.TryGetValue(entry, out var tile) ? tile.LevelLabel : null;

    internal bool SelectForPreview(MeshFileEntry entry)
    {
        if (!IsCurrent || !_tiles.TryGetValue(entry, out var tile) || _typeSelection.IsUpdating)
        {
            return false;
        }

        var revision = _revision;
        var type = TypeId(entry);
        if (!_typeSelection.IsSelected(type))
        {
            _typeSelection.SetSelected(type, true);
        }
        if (!_visible.Contains(entry))
        {
            _toolbar.Query = string.Empty;
            ApplyFilter();
        }
        if (!IsCurrent || revision != _revision || !_visible.Contains(entry))
        {
            return false;
        }

        _gallery.ItemsView.SelectedItem = tile;
        return ReferenceEquals(SelectedEntry, entry);
    }

    /// <summary>Whether any row is visible.</summary>
    internal bool HasVisible => IsCurrent && _visible.Count != 0;

    /// <summary>True when every visible row is checked, false when none is, null for some.</summary>
    internal bool? VisibleCheckState
    {
        get
        {
            if (!HasVisible)
            {
                return false;
            }
            var checkedCount = _visible.Count(static entry => entry.IsChecked);
            return checkedCount == 0 ? false : checkedCount == _visible.Count ? true : null;
        }
    }

    /// <summary>Changes only visible original checks, retaining filtered export selections and preview focus.</summary>
    /// <param name="value">The check state to apply to visible rows.</param>
    internal void CheckVisible(bool value)
    {
        if (!IsCurrent)
        {
            return;
        }
        _batchChecks = true;
        try
        {
            foreach (var entry in _visible)
            {
                entry.IsChecked = value;
            }
        }
        finally { _batchChecks = false; }
        ChecksChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Reveals an existing occurrence without reopening its preview or changing checked exports.</summary>
    /// <param name="entry">The exact retained source row requested by current inspection.</param>
    /// <remarks>Explicit navigation enables only the target's type and clears a query that hides it.</remarks>
    internal void Reveal(MeshFileEntry entry)
    {
        if (!IsCurrent || !ReferenceEquals(SelectedEntry, entry) || !_tiles.TryGetValue(entry, out var tile))
        {
            return;
        }
        var revision = _revision;
        if (!_typeSelection.IsSelected(TypeId(entry)))
        {
            if (_typeSelection.IsUpdating)
            {
                _gallery.DispatcherQueue.TryEnqueue(() =>
                {
                    if (IsCurrent && revision == _revision) { Reveal(entry); }
                });
                return;
            }
            _typeSelection.SetSelected(TypeId(entry), true);
            if (!IsCurrent || revision != _revision || !ReferenceEquals(SelectedEntry, entry))
            {
                return;
            }
        }
        if (!_visible.Contains(entry))
        {
            _toolbar.Query = string.Empty;
            ApplyFilter();
        }
        if (!IsCurrent || revision != _revision || !ReferenceEquals(SelectedEntry, entry) || !_visible.Contains(entry))
        {
            return;
        }
        _gallery.RestorePreviewFocus();
        _gallery.ItemsView.ScrollIntoView(tile);
        _gallery.DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsCurrent || revision != _revision || !ReferenceEquals(SelectedEntry, entry)
                || !_visible.Contains(entry) || !ReferenceEquals(_gallery.ItemsView.SelectedItem, tile))
            {
                return;
            }
            if (_gallery.ItemsView.ContainerFromItem(tile) is Control row)
            {
                row.Focus(FocusState.Programmatic);
            }
            else
            {
                _gallery.ItemsView.Focus(FocusState.Programmatic);
            }
        });
    }

    /// <summary>Refreshes row checks or query-sensitive metadata without replacing source objects.</summary>
    /// <param name="sender">The original row reporting a change.</param>
    /// <param name="args">The changed source property.</param>
    private void OnEntryChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!IsCurrent)
        {
            return;
        }
        if (args.PropertyName == nameof(MeshFileEntry.IsChecked))
        {
            if (!_batchChecks)
            {
                ChecksChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        else if (args.PropertyName == nameof(MeshFileEntry.Status))
        {
            ApplyFilter();
        }
    }

    /// <summary>Commits the Shared query and restores retained focus after native collection notifications settle.</summary>
    private void ApplyFilter()
    {
        _filter.SetFilter(_toolbar.Query, MatchesType);
        var membershipChanged = UpdateVisible();
        _gallery.QueuePreviewFocusRestore();
        if (membershipChanged)
        {
            ChecksChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Preserves the reader's technical format identity without deriving it from localized captions.</summary>
    /// <param name="entry">The original scanned model or level occurrence.</param>
    /// <returns>The raw format, or the Shared unknown-type label key when no format was supplied.</returns>
    private static string TypeId(MeshFileEntry entry) => string.IsNullOrWhiteSpace(entry.Format)
        ? "SceneInspection.Unknown" : entry.Format;

    /// <summary>Applies current type decisions without modifying the row's checks or retained preview identity.</summary>
    /// <param name="tile">The original model or level occurrence.</param>
    /// <returns>Whether its source format remains selected.</returns>
    private bool MatchesType(MeshBrowserTile tile) => _typeSelection.IsSelected(TypeId(tile.Entry));

    /// <summary>Caches current projection membership for existing pane selection and command checks.</summary>
    /// <returns>Whether visibility changed, requiring checked-versus-visible command labels to refresh.</returns>
    private bool UpdateVisible()
    {
        var membershipChanged = _visible.Count != _filter.VisibleItems.Count
            || _filter.VisibleItems.Any(tile => !_visible.Contains(tile.Entry));
        _visible.Clear();
        foreach (var tile in _filter.VisibleItems)
        {
            _visible.Add(tile.Entry);
        }
        return membershipChanged;
    }

    /// <summary>Applies visibility-only search while preserving hidden focus and checks.</summary>
    /// <param name="sender">The existing Shared toolbar.</param>
    /// <param name="args">The committed search change.</param>
    private void OnSearchChanged(object? sender, EventArgs args)
    {
        if (!_disposed && !_updatingTypes)
        {
            ApplyFilter();
        }
    }

    /// <summary>Forwards one Shared-admitted focus change for the exact original model or level occurrence.</summary>
    /// <param name="sender">The gallery retaining semantic focus independently of native table publication.</param>
    /// <param name="focused">The current wrapper admitted by the existing source, type, filter and table rules.</param>
    private void OnPreviewFocusChanged(object? sender, ThumbnailTile focused)
    {
        if (!IsCurrent || focused is not MeshBrowserTile tile)
        {
            return;
        }
        PreviewRequested?.Invoke(this, tile.Entry);
    }

    /// <summary>Admits a realized current tile to the existing bounded worker without reopening its source.</summary>
    /// <param name="sender">The Shared gallery.</param>
    /// <param name="tile">The realized thumbnail adapter.</param>
    private void OnThumbnailRequested(object? sender, ThumbnailTile tile)
    {
        if (IsCurrent && tile is MeshBrowserTile mesh && _tiles.TryGetValue(mesh.Entry, out var current)
            && ReferenceEquals(mesh, current))
        {
            _loader?.Request(mesh);
        }
    }

    /// <summary>Refreshes localized metadata and filters without recreating previews or tile identities.</summary>
    /// <param name="sender">The window language owner.</param>
    /// <param name="args">The committed language change.</param>
    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        if (_disposed || _localization is null)
        {
            return;
        }
        _catalog = _localization.Language.Catalog;
        foreach (var tile in _tiles.Values)
        {
            tile.UpdateLanguage(_catalog);
        }
        ApplyFilter();
    }

    /// <summary>Forwards Shared settings and cache failures to the injected pane status owner.</summary>
    /// <param name="sender">The reporting Shared control.</param>
    /// <param name="error">The original failure.</param>
    private void OnFailure(object? sender, Exception error) => _failure(error);

    /// <summary>Invalidates pending replacement callbacks and detaches rows before draining their thumbnail work.</summary>
    /// <returns>Completion of retained cleanup attempts; failed owners remain available for another call.</returns>
    internal Task ClearAsync()
    {
        _revision++;
        return ClearCoreAsync();
    }

    /// <summary>Detaches visual references synchronously, then retires workers, producers, and inputs in order.</summary>
    /// <returns>Completion after every retained owner has been attempted.</returns>
    private async Task ClearCoreAsync()
    {
        IAsyncDisposable? retiring = null;
        if (_owner is { } owner)
        {
            retiring = _retiringOwners.Own(owner);
            _owner = null;
        }
        ExceptionDispatchInfo? presentationFailure = null;
        try
        {
            _active = false;
            _source = null;
            _gallery.ClearPreviewFocus();
            _loader = null;
            _filter.ReplaceItems([]);
            _updatingTypes = true;
            try { _typeSelection.ReplaceOptions([]); }
            finally { _updatingTypes = false; }
            _visible.Clear();
            foreach (var pair in _tiles)
            {
                pair.Key.PropertyChanged -= OnEntryChanged;
                pair.Value.Dispose();
            }
            _tiles.Clear();
            _entries = [];
            if (!_disposed)
            {
                _gallery.ResetScrollPositions();
            }
        }
        catch (Exception error)
        {
            // Native callbacks must not strand the captured owner's first cleanup attempt.
            presentationFailure = ExceptionDispatchInfo.Capture(error);
        }
        if (_thumbnailRefresh is { IsCompleted: false } refresh)
        {
            try { await refresh; }
            catch (Exception error)
            {
                presentationFailure = ExceptionDispatchInfo.Capture(presentationFailure is null ? error :
                    new AggregateException(presentationFailure.SourceException, error));
            }
        }
        try { await RetireOwnersAsync(retiring); }
        catch (Exception cleanup) when (presentationFailure is not null)
        {
            throw new AggregateException("Mesh browser presentation and source retirement failed.",
                presentationFailure.SourceException, cleanup);
        }
        presentationFailure?.Throw();
    }

    /// <summary>Retries previous failures and separately releases the captured ordered owner once.</summary>
    /// <param name="retiring">The just-detached owner handle, excluded from Shared's earlier-failure snapshot.</param>
    /// <returns>Completion, or all current cleanup failures with ownership retained.</returns>
    private async Task RetireOwnersAsync(IAsyncDisposable? retiring)
    {
        List<Exception> failures = [];
        try { await _retiringOwners.RetryFailedAsync(); }
        catch (Exception error) { failures.Add(error); }
        if (retiring is not null)
        {
            try { await retiring.DisposeAsync(); }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Mesh browser source retirement failed.", failures);
        }
    }

    /// <summary>Stops admission, detaches observers, and shares the current cleanup attempt with shutdown callers.</summary>
    /// <returns>Completion after control and source cleanup; failed ownership cleanup can be retried.</returns>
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
            _gallery.PreviewFocusChanged -= OnPreviewFocusChanged;
            _gallery.ThumbnailRequested -= OnThumbnailRequested;
            _gallery.ThumbnailScaleChanged -= OnThumbnailScaleChanged;
            _toolbar.SearchChanged -= OnSearchChanged;
            _typeSelection.Changed -= OnSearchChanged;
            _toolbar.SettingsFailed -= OnFailure;
            _cacheControl.Failed -= OnFailure;
            FileTableBehavior.SetIsEnabled(_tableHost, false);
            SharedTable.SetHeader(_tableHost, null);
            SharedTable.SetItemsView(_tableHost, null);
            if (_localization is { } localization)
            {
                localization.Language.Changed -= OnLanguageChanged;
            }
        }
        _ = CompleteDisposalAsync(completion);
        return new ValueTask(_disposal);
    }

    /// <summary>Attempts all retained source and control cleanup, keeping failed attempts observable to the pane.</summary>
    /// <param name="completion">The retirement marker published before any cleanup callback can reenter.</param>
    /// <returns>Completion after failures have been transferred to the published marker.</returns>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        List<Exception> failures = [];
        try { await ClearAsync(); }
        catch (Exception error) { failures.Add(error); }
        try
        {
            if (ReferenceEquals(_toolbar.Filters, _typeFilters))
            {
                _toolbar.Filters = null;
            }
            _typeFilters.Dispose();
        }
        catch (Exception error) { failures.Add(error); }
        if (!ReferenceEquals(_toolbar.Filters, _typeFilters))
        {
            try { await _toolbar.DisposeAsync(); }
            catch (Exception error) { failures.Add(error); }
        }
        try { await _cacheControl.DisposeAsync(); }
        catch (Exception error) { failures.Add(error); }
        if (!_galleryDisposed)
        {
            try { _gallery.Dispose(); _galleryDisposed = true; }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0)
        {
            completion.TrySetException(new AggregateException("Mesh browser cleanup failed.", failures));
        }
        else
        {
            completion.TrySetResult();
        }
    }
}
