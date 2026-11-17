using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Rle;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Settings;
using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>Connects bitmap rows to Shared filtering, native layouts, exact checks and bounded thumbnail workers.</summary>
internal sealed class BitmapBrowserPresentation : IAsyncDisposable
{
    private readonly ThumbnailGallery _gallery;
    private readonly BrowserFilterToolbar _toolbar;
    private readonly BrowserTypeFilterSelection _types = new();
    private readonly BrowserTypeFilterControl _typeFilters = new();
    private readonly ThumbnailCacheControl _cacheControl;
    private readonly Grid _tableHost;
    private readonly Dictionary<RleFileEntry, BitmapBrowserTile> _tiles = new(ReferenceEqualityComparer.Instance);
    private readonly BrowserFilterController<BitmapBrowserTile> _filter;
    private readonly RetainedAsyncDisposal _retiringLoaders = new();
    private IReadOnlyList<RleFileEntry> _entries = [];
    private ExploreSourceLifetime? _source;
    private BitmapBrowserCheckSelection? _checks;
    private ThumbnailLoader<BitmapThumbnailReference>? _loader;
    private ApplicationThumbnailCache? _cache;
    private LocalizationController? _localization;
    private long _sourceRevision;
    private Task? _thumbnailRefresh;
    private double _thumbnailScale = 1;
    private bool _disposed;
    private ScopedWindowWorkflowServices? _status;

    /// <summary>Attaches one native view without reading source bytes or creating a second selection owner.</summary>
    internal BitmapBrowserPresentation(ThumbnailGallery gallery, BrowserFilterToolbar toolbar,
        ThumbnailCacheControl cacheControl, Grid tableHost)
    {
        _gallery = gallery;
        _toolbar = toolbar;
        _cacheControl = cacheControl;
        _tableHost = tableHost;
        _filter = new BrowserFilterController<BitmapBrowserTile>(
            tile => [tile.FileName, tile.Entry.RelativePath, tile.FolderDisplay, tile.WidthDisplay]);
        Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetHeader(tableHost, gallery.ListHeader as Grid);
        Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetItemsView(tableHost, gallery.ItemsView);
        gallery.ViewMode = BrowserViewMode.List;
        gallery.ItemsView.IsSynchronizedWithCurrentItem = false;
        gallery.ItemsView.ItemsSource = _filter.VisibleItems;
        gallery.ConfigurePreviewFocus(() => !IsCurrent || _filter.IsUpdating,
            tile => IsCurrent && tile is BitmapBrowserTile bitmap && _tiles.TryGetValue(bitmap.Entry, out var current)
                && ReferenceEquals(bitmap, current));
        gallery.PreviewFocusChanged += OnPreviewFocusChanged;
        gallery.ThumbnailRequested += OnThumbnailRequested;
        gallery.ThumbnailScaleChanged += OnThumbnailScaleChanged;
        toolbar.SearchChanged += OnSearchChanged;
        _types.Changed += OnSearchChanged;
        toolbar.Filters = _typeFilters;
        toolbar.SettingsFailed += OnFailure;
        cacheControl.Failed += OnFailure;
    }

    /// <summary>Requests the original bitmap only when the user focuses a different source occurrence.</summary>
    internal event EventHandler<RleFileEntry>? PreviewRequested;
    /// <summary>Reports committed conversion checks without changing preview focus.</summary>
    internal event EventHandler? ChecksChanged;
    /// <summary>Includes checked occurrences temporarily hidden by the current search.</summary>
    internal int CheckedCount => _checks?.Count ?? 0;
    /// <summary>Recognizes original preview focus while its native row is hidden or replaced for a new width.</summary>
    internal bool IsFocused(RleFileEntry entry) => _gallery.PreviewFocusedItem is BitmapBrowserTile tile
        && ReferenceEquals(tile.Entry, entry);
    /// <summary>Captures checked original inputs once for conversion, including filtered rows.</summary>
    internal IReadOnlyList<RleFileEntry> CaptureChecked() => _checks?.Capture() ?? [];

    /// <summary>Captures pane-lifetime authority for preference and cache failures, independently of source replacement.</summary>
    /// <param name="status">The initial window-supplied pane status service; later source services are not substituted.</param>
    internal void ConfigureStatus(ScopedWindowWorkflowServices status)
    {
        ArgumentNullException.ThrowIfNull(status);
        _status ??= status;
    }

    /// <summary>Borrows the window's application cache, whose disk budget is shared with the other asset browsers.</summary>
    internal void ConfigureThumbnailCache(ApplicationThumbnailCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        if (_cache is not null && !ReferenceEquals(_cache, cache))
        {
            throw new InvalidOperationException("The bitmap browser already has a cache owner.");
        }
        _cache = cache;
        if (_localization is { } localization)
        {
            _cacheControl.Initialize(cache, localization, "Bitmaps.ThumbnailCache.Clear");
        }
    }

    /// <summary>Restores this workflow's native view mode and observes the window's current language.</summary>
    internal async Task InitializeAsync(LocalizationController localization)
    {
        if (_disposed || _localization is not null)
        {
            return;
        }
        _localization = localization;
        _typeFilters.Initialize(_types, localization, "Bitmaps.FilterTypes");
        localization.Language.Changed += OnLanguageChanged;
        if (_cache is { } cache)
        {
            _cacheControl.Initialize(cache, localization, "Bitmaps.ThumbnailCache.Clear");
        }
        foreach (var tile in _tiles.Values)
        {
            tile.UpdateLanguage(localization.Language.Catalog);
        }
        var workflowPath = Path.Combine(Path.GetDirectoryName(SettingsLocation.ForApplication("NeversoftMultitool"))!, "workflow.json");
        await _toolbar.InitializeAsync(_gallery, localization,
            new BrowserViewSettings(new WorkflowSettingsStore(workflowPath), "Bitmaps"));
    }

    /// <summary>Retains the completed scan's source before any thumbnail work is admitted.</summary>
    internal async Task ReplaceItemsAsync(IReadOnlyList<RleFileEntry> entries, ExploreSourceLifetime source)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(source);
        var revision = ++_sourceRevision;
        await ClearCoreAsync();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (revision != _sourceRevision)
        {
            return;
        }
        source.Snapshot.CancellationToken.ThrowIfCancellationRequested();
        var checks = new BitmapBrowserCheckSelection(source.Snapshot, entries);
        await CreateThumbnailLoaderAsync(source);
        _source = source;
        _checks = checks;
        _entries = entries.ToArray();
        foreach (var entry in _entries)
        {
            entry.PropertyChanged += OnEntryChanged;
        }
        _types.ReplaceOptions(_entries.GroupBy(FormatIdentity, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new BrowserTypeFilterOption(group.Key, group.Key, group.LongCount())));
        Refresh();
    }

    /// <summary>Creates one artwork owner only after its predecessor's readers and input lease have retired.</summary>
    /// <param name="source">The exact source retained by the current catalog.</param>
    /// <returns>Completion after worker admission, or retained cleanup of a failed admission.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Successful loader construction transfers the producer and source lease. Failed construction or session admission retains their ordered cleanup in _retiringLoaders, which is drained before source release.")]
    private async Task CreateThumbnailLoaderAsync(ExploreSourceLifetime source)
    {
        source.Snapshot.CancellationToken.ThrowIfCancellationRequested();
        var scale = _gallery.ThumbnailScale;
        var pixels = Math.Clamp((int)Math.Ceiling(ThumbnailGallery.ThumbnailCellDips * scale), 1, 1024);
        var producer = new BitmapBrowserThumbnailProducer(_cache);
        MediaInputLease? lease = null;
        ThumbnailLoader<BitmapThumbnailReference> loader;
        try
        {
            lease = source.AcquireLease();
            loader = new ThumbnailLoader<BitmapThumbnailReference>(_gallery.DispatcherQueue, pixels, scale,
                decoderOwner: producer, inputOwner: lease);
        }
        catch (Exception admission)
        {
            // Failed construction transfers neither owner. Retain dependent cleanup before releasing this source lease.
            var retiring = _retiringLoaders.Own(lease is null ? producer : new MediaInputOwner(producer, lease))!;
            try { await retiring.DisposeAsync(); }
            catch (Exception cleanup)
            {
                throw new AggregateException("Bitmap thumbnail admission and input cleanup failed.", admission, cleanup);
            }
            throw;
        }

        _loader = loader;
        _thumbnailScale = scale;
        try
        {
            loader.BeginContentSession((reference, size, token) => Produce(producer, reference, size, token),
                source.Snapshot.CancellationToken);
        }
        catch (Exception attachment)
        {
            // Construction transferred both prerequisites; only the loader may now retire them.
            var retiring = _retiringLoaders.Own(loader)!;
            _loader = null;
            try { await retiring.DisposeAsync(); }
            catch (Exception cleanup)
            {
                throw new AggregateException("Bitmap thumbnail session and input cleanup failed.", attachment, cleanup);
            }
            throw;
        }
    }

    /// <summary>Coalesces actual display-scale changes through one observed artwork replacement.</summary>
    /// <param name="sender">The retained Shared gallery.</param>
    /// <param name="args">The valid display-scale transition.</param>
    private async void OnThumbnailScaleChanged(object? sender, EventArgs args)
    {
        if (!IsCurrent || _source is not { } source ||
            (_loader is not null && _thumbnailScale == _gallery.ThumbnailScale) ||
            _thumbnailRefresh is { IsCompleted: false })
        {
            return;
        }
        var revision = _sourceRevision;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _thumbnailRefresh = completion.Task;
        _ = RefreshThumbnailScaleAsync(source, revision, completion);
        try { await completion.Task; }
        catch (Exception error)
        {
            if (IsCurrent && revision == _sourceRevision && ReferenceEquals(source, _source))
            {
                try { OnFailure(this, error); }
                catch (Exception reportingFailure)
                {
                    System.Diagnostics.Debug.WriteLine(reportingFailure);
                }
            }
        }
    }

    /// <summary>Retires artwork readers before replacing only their loader and producer at the latest scale.</summary>
    /// <param name="source">The exact catalog source captured before retirement callbacks can reenter.</param>
    /// <param name="revision">The source generation admitted by the scale event.</param>
    /// <param name="completion">The refresh marker registered before cleanup and joined by clear and disposal.</param>
    /// <returns>Completion after the registered refresh outcome is settled.</returns>
    private async Task RefreshThumbnailScaleAsync(ExploreSourceLifetime source, long revision,
        TaskCompletionSource completion)
    {
        try
        {
            while (IsCurrent && revision == _sourceRevision && ReferenceEquals(source, _source) &&
                   (_loader is null || _thumbnailScale != _gallery.ThumbnailScale))
            {
                var retiring = _loader is { } loader ? _retiringLoaders.Own(loader) : null;
                _loader = null;
                await RetireLoadersAsync(retiring);
                if (!IsCurrent || revision != _sourceRevision || !ReferenceEquals(source, _source))
                {
                    break;
                }
                foreach (var tile in _tiles.Values.ToArray())
                {
                    tile.Reset();
                    if (!IsCurrent || revision != _sourceRevision || !ReferenceEquals(source, _source))
                    {
                        break;
                    }
                }
                if (!IsCurrent || revision != _sourceRevision || !ReferenceEquals(source, _source))
                {
                    break;
                }
                await CreateThumbnailLoaderAsync(source);
                if (!IsCurrent || revision != _sourceRevision || !ReferenceEquals(source, _source))
                {
                    break;
                }
                foreach (var tile in _filter.VisibleItems.ToArray())
                {
                    if (!IsCurrent || revision != _sourceRevision || !ReferenceEquals(source, _source))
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

    /// <summary>Returns unsupported and corrupt-image details with the same generation checks as successful artwork.</summary>
    private static ThumbnailContent Produce(BitmapBrowserThumbnailProducer producer,
        BitmapThumbnailReference reference, int pixels, CancellationToken token)
    {
        try
        {
            var entry = reference.Entry;
            var image = producer.Produce(entry.Source, entry.Reference!, entry.FileName,
                reference.EffectiveWidth, pixels, token);
            return new ThumbnailContent(image);
        }
        catch (Exception error) when (error is NotSupportedException or InvalidDataException or ArgumentException
            or IOException or UnauthorizedAccessException or OverflowException or IndexOutOfRangeException)
        {
            token.ThrowIfCancellationRequested();
            var detail = error.Message.Length > 4096 ? error.Message[..4096] : error.Message;
            return new ThumbnailContent(null, [DocumentText.Resource("Status.BitmapPreviewFailed", detail)]);
        }
    }

    /// <summary>Projects current adapters while preserving original focus and hidden checks.</summary>
    internal void Refresh()
    {
        if (!IsCurrent)
        {
            return;
        }
        _filter.ReplaceItems(_entries.Select(GetTile));
        _gallery.QueuePreviewFocusRestore();
    }

    /// <summary>Rejects source-owned commands as soon as the pane or its attached browser generation retires.</summary>
    private bool IsCurrent => !_disposed && _source is not null && !_source.Snapshot.CancellationToken.IsCancellationRequested;

    /// <summary>Creates only presentation state; all source and conversion state remains on the original row.</summary>
    private BitmapBrowserTile GetTile(RleFileEntry entry)
    {
        if (_tiles.TryGetValue(entry, out var tile))
        {
            return tile;
        }
        tile = new BitmapBrowserTile(entry);
        if (_localization is { } localization)
        {
            tile.UpdateLanguage(localization.Language.Catalog);
        }
        tile.BindExportCheck(() => IsCurrent && _checks?.IsChecked(entry) == true, value =>
        {
            if (IsCurrent)
            {
                _checks?.SetChecked(entry, value);
                RefreshChecks();
            }
        });
        _tiles.Add(entry, tile);
        return tile;
    }

    /// <summary>Retires stale-width artwork and silently remaps focused presentation to the same original bitmap occurrence.</summary>
    /// <param name="sender">The original row whose effective decode width changed.</param>
    /// <param name="args">The existing width notification; unrelated metadata does not replace presentation.</param>
    private void OnEntryChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!IsCurrent || sender is not RleFileEntry entry || args.PropertyName != nameof(RleFileEntry.EffectiveWidth))
        {
            return;
        }
        if (_tiles.TryGetValue(entry, out var tile) && tile.Reference.EffectiveWidth != BitmapBrowserTile.DecodeWidth(entry))
        {
            var revision = _sourceRevision;
            var retainedFocus = ReferenceEquals(_gallery.PreviewFocusedItem, tile);
            tile.Dispose();
            _tiles.Remove(entry);
            if (retainedFocus && IsCurrent && revision == _sourceRevision)
            {
                _gallery.RebindPreviewFocus(tile, GetTile(entry));
            }
        }
        Refresh();
    }

    /// <summary>Checks visible original occurrences without clearing filtered checks or changing preview focus.</summary>
    internal void CheckVisible()
    {
        if (!IsCurrent)
        {
            return;
        }
        _checks?.Check(_filter.VisibleItems.Select(tile => tile.Entry));
        RefreshChecks();
    }

    /// <summary>Clears conversion checks across the complete catalog, including currently hidden rows.</summary>
    internal void ClearChecks()
    {
        if (!IsCurrent)
        {
            return;
        }
        _checks?.Clear();
        RefreshChecks();
    }

    /// <summary>Refreshes existing native check bindings after Shared commits authoritative selection state.</summary>
    private void RefreshChecks()
    {
        foreach (var tile in _tiles.Values)
        {
            tile.RefreshExportCheck();
        }
        ChecksChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Identifies the original bitmap's file type independently of dimensions and conversion status.</summary>
    /// <param name="entry">The original file row, including an archive occurrence.</param>
    /// <returns>The uppercase extension, or the shared unknown-value localization key for extensionless inputs.</returns>
    private static string FormatIdentity(RleFileEntry entry)
    {
        var extension = Path.GetExtension(entry.FileName);
        return extension.Length == 0 ? "SceneInspection.Unknown" : extension.ToUpperInvariant();
    }

    /// <summary>Combines cached search and file-type visibility, preserving hidden focus and conversion checks.</summary>
    /// <param name="sender">The Shared search toolbar or type-selection controller.</param>
    /// <param name="args">The committed query or format-visibility notification.</param>
    private void OnSearchChanged(object? sender, EventArgs args)
    {
        if (_disposed)
        {
            return;
        }
        _filter.SetFilter(_toolbar.Query, tile => _types.IsSelected(FormatIdentity(tile.Entry)));
        _gallery.QueuePreviewFocusRestore();
    }

    /// <summary>Forwards one Shared-admitted focus change for the exact original bitmap occurrence.</summary>
    /// <param name="sender">The gallery retaining hidden focus and silent same-occurrence width replacement.</param>
    /// <param name="focused">The current wrapper admitted by the existing source and filter rules.</param>
    private void OnPreviewFocusChanged(object? sender, ThumbnailTile focused)
    {
        if (!IsCurrent || focused is not BitmapBrowserTile tile)
        {
            return;
        }
        PreviewRequested?.Invoke(this, tile.Entry);
    }

    /// <summary>Admits only the current tile instance, rejecting old-width adapters whose native containers are recycling.</summary>
    private void OnThumbnailRequested(object? sender, ThumbnailTile tile)
    {
        if (IsCurrent && tile is BitmapBrowserTile bitmap && _tiles.TryGetValue(bitmap.Entry, out var current)
            && ReferenceEquals(bitmap, current))
        {
            _loader?.Request(bitmap);
        }
    }

    /// <summary>Updates captions and diagnostic translations while retaining artwork, checks and source identity.</summary>
    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        if (_localization is not { } localization)
        {
            return;
        }
        foreach (var tile in _tiles.Values)
        {
            tile.UpdateLanguage(localization.Language.Catalog);
        }
    }

    /// <summary>Reports asynchronous preference and cache failures through the window's existing status owner.</summary>
    private void OnFailure(object? sender, Exception error)
    {
        System.Diagnostics.Trace.TraceError("Bitmap browser preferences failed: {0}", error);
        _status?.SetStatusResource("Status.BitmapPreviewFailed", error.Message);
    }

    /// <summary>Invalidates pending attachments before detaching rows and draining retained thumbnail readers.</summary>
    internal Task ClearAsync()
    {
        _sourceRevision++;
        return ClearCoreAsync();
    }

    /// <summary>Detaches rows and explicitly retires loaders through Shared's retained cleanup registry.</summary>
    /// <returns>Completion after old failed loaders and the just-detached loader receive one independent attempt.</returns>
    /// <remarks>Register the current loader before dropping its reference. Shared retries only earlier failed inputs;
    /// the captured current handle is released afterward and is never automatically retried within this call.</remarks>
    private async Task ClearCoreAsync()
    {
        IAsyncDisposable? retiring = null;
        if (_loader is { } loader)
        {
            retiring = _retiringLoaders.Own(loader);
            _loader = null;
        }
        ExceptionDispatchInfo? presentationFailure = null;
        try
        {
            _source = null;
            _checks = null;
            _gallery.ClearPreviewFocus();
            _filter.ReplaceItems([]);
            _types.ReplaceOptions([]);
            foreach (var entry in _entries)
            {
                entry.PropertyChanged -= OnEntryChanged;
            }
            _entries = [];
            foreach (var tile in _tiles.Values)
            {
                tile.Dispose();
            }
            _tiles.Clear();
            if (!_disposed)
            {
                _gallery.ResetScrollPositions();
            }
        }
        catch (Exception error)
        {
            // A native callback must not strand the newly registered, not-yet-attempted loader.
            presentationFailure = ExceptionDispatchInfo.Capture(error);
        }
        List<Exception> failures = [];
        if (_thumbnailRefresh is { IsCompleted: false } refresh)
        {
            try { await refresh; }
            catch (Exception error) { failures.Add(error); }
        }
        try { await RetireLoadersAsync(retiring); }
        catch (Exception error) { failures.Add(error); }
        if (presentationFailure is not null)
        {
            if (failures.Count == 0)
            {
                presentationFailure.Throw();
            }
            failures.Insert(0, presentationFailure.SourceException);
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Bitmap thumbnail retirement failed.", failures);
        }
    }

    /// <summary>Retries earlier failed owners, then attempts the newly detached loader independently.</summary>
    /// <param name="retiring">The newly registered loader, excluded from the earlier-failure retry snapshot.</param>
    /// <returns>Completion after ordered worker, producer and source-lease retirement, retaining failures for retry.</returns>
    private async Task RetireLoadersAsync(IAsyncDisposable? retiring)
    {
        List<Exception> failures = [];
        try { await _retiringLoaders.RetryFailedAsync(); }
        catch (Exception error) { failures.Add(error); }
        if (retiring is not null)
        {
            try { await retiring.DisposeAsync(); }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Bitmap thumbnail retirement failed.", failures);
        }
    }

    /// <summary>Drains artwork readers and accepted settings/cache operations before retiring the native gallery.</summary>
    public async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _gallery.PreviewFocusChanged -= OnPreviewFocusChanged;
            _gallery.ThumbnailRequested -= OnThumbnailRequested;
            _gallery.ThumbnailScaleChanged -= OnThumbnailScaleChanged;
            _toolbar.SearchChanged -= OnSearchChanged;
            _types.Changed -= OnSearchChanged;
            _toolbar.Filters = null;
            _typeFilters.Dispose();
            _toolbar.SettingsFailed -= OnFailure;
            _cacheControl.Failed -= OnFailure;
            FileTableBehavior.SetIsEnabled(_tableHost, false);
            Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetHeader(_tableHost, null);
            Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetItemsView(_tableHost, null);
            if (_localization is { } localization)
            {
                localization.Language.Changed -= OnLanguageChanged;
            }
        }
        List<Exception> failures = [];
        try { await ClearAsync(); }
        catch (Exception error) { failures.Add(error); }
        try { await _toolbar.DisposeAsync(); }
        catch (Exception error) { failures.Add(error); }
        try { await _cacheControl.DisposeAsync(); }
        catch (Exception error) { failures.Add(error); }
        try { _gallery.Dispose(); }
        catch (Exception error) { failures.Add(error); }
        if (failures.Count > 0)
        {
            throw new AggregateException("Bitmap presentation cleanup failed.", failures);
        }
    }
}
