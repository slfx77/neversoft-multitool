using System.Runtime.ExceptionServices;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Settings;
using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>Connects original texture rows to shared search, layouts, checks and bounded thumbnail workers.</summary>
internal sealed class TextureBrowserPresentation : IAsyncDisposable
{
    private readonly ThumbnailGallery _gallery;
    private readonly BrowserFilterToolbar _toolbar;
    private readonly BrowserTypeFilterSelection _types = new();
    private readonly BrowserTypeFilterControl _typeFilters = new();
    private readonly ThumbnailCacheControl _cacheControl;
    private readonly BrowserLocationBar _location;
    private readonly Grid _tableHost;
    private readonly Dictionary<IListEntry, TextureBrowserTile> _tiles = new(ReferenceEqualityComparer.Instance);
    private readonly BrowserFilterController<TextureBrowserTile> _filter;
    private readonly RetainedAsyncDisposal _retiringLoaders = new();
    private IReadOnlyList<PsxFileEntry> _parents = [];
    private PsxFileEntry? _scope;
    private ExploreSourceLifetime? _source;
    private TextureBrowserCheckSelection? _checks;
    private ThumbnailLoader<IListEntry>? _loader;
    private ApplicationThumbnailCache? _cache;
    private LocalizationController? _localization;
    private IStringCatalog? _fallbackCatalog;
    private long _sourceRevision;
    private Task? _thumbnailRefresh;
    private double _thumbnailScale = 1;
    private bool _disposed;
    private Task? _disposal;
    private ScopedWindowWorkflowServices? _status;

    /// <summary>Attaches one retained native view to cached hierarchy metadata without loading texture payloads.</summary>
    internal TextureBrowserPresentation(ThumbnailGallery gallery, BrowserFilterToolbar toolbar,
        ThumbnailCacheControl cacheControl, Grid tableHost, BrowserLocationBar location)
    {
        _gallery = gallery;
        _toolbar = toolbar;
        _cacheControl = cacheControl;
        _tableHost = tableHost;
        _location = location;
        _filter = new BrowserFilterController<TextureBrowserTile>(
            tile => [tile.DisplayName, tile.Parent.RelativePath, tile.Caption],
            tile => tile.IsContainer && tile.Parent.CachedChildren is { Count: > 1 } children
                ? children.Select(GetTile).ToArray() : [],
            tile => tile.IsContainer && tile.Parent.IsExpanded);
        Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetHeader(tableHost, gallery.ListHeader as Grid);
        Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetItemsView(tableHost, gallery.ItemsView);
        gallery.ViewMode = BrowserViewMode.List;
        gallery.ItemsView.IsSynchronizedWithCurrentItem = false;
        gallery.ItemsView.ItemsSource = _filter.VisibleItems;
        gallery.ConfigurePreviewFocus(() => _disposed || _filter.IsUpdating,
            tile => tile is TextureBrowserTile texture && _tiles.ContainsKey(texture.Reference));
        gallery.PreviewFocusChanged += OnPreviewFocusChanged;
        gallery.ThumbnailRequested += OnThumbnailRequested;
        gallery.ThumbnailScaleChanged += OnThumbnailScaleChanged;
        gallery.ItemActivated += OnItemActivated;
        location.UpRequested += OnUpRequested;
        toolbar.SearchChanged += OnSearchChanged;
        _types.Changed += OnSearchChanged;
        toolbar.Filters = _typeFilters;
        toolbar.SettingsFailed += OnFailure;
        cacheControl.Failed += OnFailure;
    }

    /// <summary>Requests preview only when the user focuses a different original occurrence.</summary>
    internal event EventHandler<IListEntry>? PreviewRequested;
    /// <summary>Reports committed container checks independently of preview selection.</summary>
    internal event EventHandler? ChecksChanged;
    /// <summary>Reports a double-click or Enter on a container row, for the pane to open it.</summary>
    internal event EventHandler<PsxFileEntry>? ContainerActivated;
    /// <summary>Includes checked containers hidden by filtering or collapsed presentation.</summary>
    internal int CheckedCount => _checks?.Count ?? 0;
    /// <summary>Recognizes retained preview focus even when its native row is temporarily hidden.</summary>
    internal bool IsFocused(IListEntry entry) => _gallery.PreviewFocusedItem is TextureBrowserTile tile
        && ReferenceEquals(tile.Reference, entry);
    /// <summary>Captures exact original containers once for the existing extraction operation.</summary>
    internal IReadOnlyList<PsxFileEntry> CaptureChecked() => _checks?.Capture() ?? [];

    /// <summary>Captures pane-lifetime authority for preference and cache failures, independently of source replacement.</summary>
    /// <param name="status">The initial window-supplied pane status service; later source services are not substituted.</param>
    internal void ConfigureStatus(ScopedWindowWorkflowServices status)
    {
        ArgumentNullException.ThrowIfNull(status);
        _status ??= status;
    }

    /// <summary>Borrows the window's one application cache without touching storage on the UI thread.</summary>
    internal void ConfigureThumbnailCache(ApplicationThumbnailCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        if (_cache is not null && !ReferenceEquals(_cache, cache))
        {
            throw new InvalidOperationException("The texture browser already has a cache owner.");
        }
        _cache = cache;
        if (_localization is { } localization)
        {
            _cacheControl.Initialize(cache, localization, "Textures.ThumbnailCache.Clear");
        }
    }

    /// <summary>Initializes live captions and restores the Texture workflow's persisted native view mode.</summary>
    /// <param name="localization">The existing window language owner, also applied to rows created before initialization.</param>
    /// <returns>Completion after the retained toolbar reads its view-mode preference.</returns>
    internal async Task InitializeAsync(LocalizationController localization)
    {
        if (_disposed || _localization is not null)
        {
            return;
        }
        _localization = localization;
        _typeFilters.Initialize(_types, localization, "Textures.FilterTypes");
        _location.Initialize(localization);
        localization.Language.Changed += OnLanguageChanged;
        OnLanguageChanged(null, EventArgs.Empty);
        if (_cache is { } cache)
        {
            _cacheControl.Initialize(cache, localization, "Textures.ThumbnailCache.Clear");
        }
        var workflowPath = Path.Combine(Path.GetDirectoryName(SettingsLocation.ForApplication("NeversoftMultitool"))!, "workflow.json");
        await _toolbar.InitializeAsync(_gallery, localization,
            new BrowserViewSettings(new WorkflowSettingsStore(workflowPath), "Textures"));
    }

    /// <summary>Attaches only after scanning completes, retaining its actual source for lazy thumbnail work.</summary>
    internal async Task ReplaceItemsAsync(IReadOnlyList<PsxFileEntry> parents, ExploreSourceLifetime source)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(parents);
        ArgumentNullException.ThrowIfNull(source);
        var captured = parents.ToArray();
        var revision = ++_sourceRevision;
        await ClearCoreAsync();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (revision != _sourceRevision)
        {
            return;
        }
        source.Snapshot.CancellationToken.ThrowIfCancellationRequested();
        var checks = new TextureBrowserCheckSelection(source.Snapshot, captured);
        await CreateThumbnailLoaderAsync(source, captured);
        _parents = captured;
        _source = source;
        _checks = checks;
        _types.ReplaceOptions(captured.GroupBy(parent => parent.Format)
            .OrderBy(group => group.Key)
            .Select(group => new BrowserTypeFilterOption(group.Key.ToString(),
                "TextureFilter.Format." + group.Key, group.LongCount())));
        // A newly accepted catalog has no cached child names, including same-path Refresh.
        // Layout/expansion changes use Refresh() and retain their current search instead.
        _toolbar.Query = string.Empty;
        Refresh();
    }

    /// <summary>Creates one artwork owner only after its predecessor's readers and input lease have retired.</summary>
    /// <param name="source">The exact source retained by the current catalog.</param>
    /// <param name="parents">The retained original containers, including their cached child metadata.</param>
    /// <returns>Completion after worker admission, or retained cleanup of a failed admission.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Successful loader construction transfers the producer and source lease. Failed construction or session admission retains their ordered cleanup in _retiringLoaders, which is drained before source release.")]
    private async Task CreateThumbnailLoaderAsync(ExploreSourceLifetime source, IReadOnlyList<PsxFileEntry> parents)
    {
        source.Snapshot.CancellationToken.ThrowIfCancellationRequested();
        var identities = parents.ToDictionary(parent => parent, parent => CacheIdentity(source, parent));
        var scale = _gallery.ThumbnailScale;
        var pixels = Math.Clamp((int)Math.Ceiling(ThumbnailGallery.ThumbnailCellDips * scale), 1, 1024);
        var producer = new TextureBrowserThumbnailProducer(_cache);
        MediaInputLease? lease = null;
        ThumbnailLoader<IListEntry>? loader = null;
        try
        {
            lease = source.AcquireLease();
            loader = new ThumbnailLoader<IListEntry>(_gallery.DispatcherQueue, pixels, scale,
                decoderOwner: producer, inputOwner: lease);
            loader.BeginSession((entry, size, token) =>
            {
                var parent = entry is PsxTextureEntry child ? child.Parent : (PsxFileEntry)entry;
                var index = entry is PsxTextureEntry texture ? texture.Index : 0;
                var identity = identities[parent];
                var persistent = identity is not null && parent.Format is not (TextureFileFormat.GbcImages or TextureFileFormat.Thps4J2MeSprites
                    or TextureFileFormat.NdsTextureBank or TextureFileFormat.NextGenTex or TextureFileFormat.Ps3Img);
                return producer.Produce(parent.Source, identity ?? parent.Source.DisplayName, index, size, persistent,
                    (asset, textureIndex, cancellation) => Decode(asset, textureIndex, parent.Format, cancellation), token);
            }, source.Snapshot.CancellationToken);
        }
        catch (Exception admission)
        {
            // Successful construction transfers both owners, even if session admission subsequently fails.
            IAsyncDisposable owner;
            if (loader is not null)
            {
                owner = loader;
            }
            else if (lease is not null)
            {
                owner = new MediaInputOwner(producer, lease);
            }
            else
            {
                owner = producer;
            }
            var retiring = _retiringLoaders.Own(owner)!;
            try { await retiring.DisposeAsync(); }
            catch (Exception cleanup)
            {
                throw new AggregateException("Texture thumbnail admission and input cleanup failed.", admission, cleanup);
            }
            throw;
        }
        _loader = loader;
        _thumbnailScale = scale;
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
                await CreateThumbnailLoaderAsync(source, _parents);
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

    /// <summary>Adapts the unchanged format decoder's original RGBA pixels to Shared's thumbnail fitter.</summary>
    private static DecodedImage? Decode(AssetSource source, int index, TextureFileFormat format, CancellationToken token)
    {
        var result = TextureTabTextureOperations.GetPreviewRgba(source, index, format, token);
        return result is { } image ? new DecodedImage(image.width, image.height, image.rgba) : null;
    }

    /// <summary>Uses exact root occurrences; nested containers without retained ancestry identities remain uncached.</summary>
    private static string? CacheIdentity(ExploreSourceLifetime lifetime, PsxFileEntry parent)
    {
        var source = lifetime.Snapshot.Source;
        AssetReference? reference = null;
        if (source is ExploreArchiveSource archive && parent.Source is ArchiveAssetSource entry && archive.Owns(entry))
        {
            reference = archive.GetReference(entry);
        }
        else if (source is FolderAssetSource && parent.Source is FileSystemAssetSource file)
        {
            var path = Path.GetRelativePath(new Uri(source.Id).LocalPath, file.FileSystemPath);
            reference = new AssetReference(source.Id, AssetPath.Normalize(path));
        }
        if (reference is null)
        {
            return null;
        }
        using var identity = new MemoryStream();
        using (var writer = new BinaryWriter(identity, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(reference.SourceId);
            writer.Write(reference.Path);
            writer.Write(reference.OccurrenceId ?? string.Empty);
            writer.Write(parent.Format.ToString());
        }
        return Convert.ToBase64String(identity.ToArray());
    }

    /// <summary>Reprojects cached children after expansion without replacing adapters, checks or retained focus.</summary>
    internal void Refresh()
    {
        if (_disposed || _source is null || _source.Snapshot.CancellationToken.IsCancellationRequested)
        {
            return;
        }
        _filter.ReplaceItems((_scope?.CachedChildren ?? (IEnumerable<IListEntry>)_parents).Select(GetTile));
        _gallery.QueuePreviewFocusRestore();
    }

    /// <summary>Shows one container's textures alone, or the whole source again.</summary>
    /// <param name="container">A current container with listed textures, or null for the source root.</param>
    /// <remarks>
    ///     Call on the UI thread after the container's textures are listed. Search restarts for the new level;
    ///     checks, artwork and the type filter are kept. Leaving a container scrolls back to its row.
    /// </remarks>
    internal void SetScope(PsxFileEntry? container)
    {
        if (!IsCurrent || ReferenceEquals(_scope, container) ||
            (container is not null && (container.CachedChildren is not { Count: > 1 } || !_parents.Contains(container))))
        {
            return;
        }
        var left = _scope;
        _scope = container;
        _location.Location = container?.RelativePath ?? string.Empty;
        _toolbar.Query = string.Empty;
        Refresh();
        _gallery.ResetScrollPositions();
        if (left is not null && container is null && _tiles.TryGetValue(left, out var row))
        {
            _gallery.DispatcherQueue.TryEnqueue(() =>
            {
                if (IsCurrent && _scope is null && _filter.VisibleItems.Contains(row))
                {
                    _gallery.ItemsView.ScrollIntoView(row);
                }
            });
        }
    }

    /// <summary>Forwards a double-click or Enter on a container; a texture row has nothing to open.</summary>
    private void OnItemActivated(object? sender, ThumbnailTile activated)
    {
        if (IsCurrent && activated is TextureBrowserTile { IsContainer: true } tile && _tiles.ContainsKey(tile.Reference))
        {
            ContainerActivated?.Invoke(this, tile.Parent);
        }
    }

    /// <summary>Returns from a container to the source root.</summary>
    private void OnUpRequested(object? sender, EventArgs args) => SetScope(null);

    /// <summary>Rejects artwork refresh after the source generation or presentation has retired.</summary>
    private bool IsCurrent => !_disposed && _source is not null && !_source.Snapshot.CancellationToken.IsCancellationRequested;

    /// <summary>Creates one visual adapter per original row and exposes checks only for whole-container extraction.</summary>
    /// <param name="entry">The original container or decoded texture row.</param>
    /// <returns>The retained tile using the current window catalog or one lazily cached fallback.</returns>
    private TextureBrowserTile GetTile(IListEntry entry)
    {
        if (_tiles.TryGetValue(entry, out var tile))
        {
            return tile;
        }
        var catalog = _localization?.Language.Catalog ?? (_fallbackCatalog ??= ExploreStrings.Create());
        tile = new TextureBrowserTile(entry, catalog);
        if (entry is PsxFileEntry parent)
        {
            tile.BindExportCheck(() => _checks?.IsChecked(parent) == true, value =>
            {
                if (_source is null || _source.Snapshot.CancellationToken.IsCancellationRequested)
                {
                    return;
                }
                _checks?.SetChecked(parent, value);
                RefreshChecks();
            });
        }
        _tiles.Add(entry, tile);
        return tile;
    }

    /// <summary>Checks containers represented by visible rows without clearing hidden checks or changing preview.</summary>
    internal void CheckVisible()
    {
        foreach (var parent in _filter.VisibleItems.Select(tile => tile.Parent).Distinct())
        {
            _checks?.SetChecked(parent, true);
        }
        RefreshChecks();
    }

    /// <summary>Clears checks across the complete source catalog, including filtered containers.</summary>
    internal void ClearChecks()
    {
        _checks?.Clear();
        RefreshChecks();
    }

    /// <summary>Updates existing native checks after Shared commits the selection change.</summary>
    private void RefreshChecks()
    {
        foreach (var tile in _tiles.Values)
        {
            tile.RefreshExportCheck();
        }
        ChecksChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Combines cached search and container-format visibility without changing child expansion or export checks.</summary>
    /// <param name="sender">The Shared search toolbar or type-selection controller.</param>
    /// <param name="args">The committed query or format-visibility notification.</param>
    private void OnSearchChanged(object? sender, EventArgs args)
    {
        if (_disposed)
        {
            return;
        }
        _filter.SetFilter(_toolbar.Query, tile => _types.IsSelected(tile.Parent.Format.ToString()));
        _gallery.QueuePreviewFocusRestore();
    }

    /// <summary>Forwards one Shared-admitted focus change for the exact original texture occurrence.</summary>
    /// <param name="sender">The shared gallery retaining hidden focus and suppressing repeat restoration.</param>
    /// <param name="focused">The current tile admitted by this projection's existing update and membership rules.</param>
    private void OnPreviewFocusChanged(object? sender, ThumbnailTile focused)
    {
        if (_disposed || focused is not TextureBrowserTile tile)
        {
            return;
        }
        PreviewRequested?.Invoke(this, tile.Reference);
    }

    /// <summary>Requests artwork only for a realized row still owned by this source projection.</summary>
    private void OnThumbnailRequested(object? sender, ThumbnailTile tile)
    {
        if (!_disposed && tile is TextureBrowserTile texture && _tiles.ContainsKey(texture.Reference))
        {
            _loader?.Request(texture);
        }
    }

    /// <summary>Refreshes localized status and metadata without discarding current thumbnails or selection.</summary>
    /// <param name="sender">The existing window language owner.</param>
    /// <param name="args">The language-change notification.</param>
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

    /// <summary>Routes settings and cache failures through the existing window status owner.</summary>
    private void OnFailure(object? sender, Exception error)
    {
        System.Diagnostics.Trace.TraceError("Texture browser preferences failed: {0}", error);
        _status?.SetStatusResource("Status.TexturePreviewFailed", error.Message);
    }

    /// <summary>Detaches native rows and explicitly retires loaders through Shared's retained cleanup registry.</summary>
    /// <returns>Completion after old failed loaders and the just-detached loader receive one independent attempt.</returns>
    /// <remarks>Register the current loader before dropping its reference. Shared retries only earlier failed inputs;
    /// the captured current handle is released afterward and is never automatically retried within this call.</remarks>
    internal Task ClearAsync()
    {
        _sourceRevision++;
        return ClearCoreAsync();
    }

    /// <summary>Detaches the catalog before joining artwork refresh and retiring retained loader ownership.</summary>
    /// <returns>Completion after old failures and the newly detached loader receive independent cleanup attempts.</returns>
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
            _scope = null;
            _location.Location = string.Empty;
            _gallery.ClearPreviewFocus();
            _parents = [];
            _filter.ReplaceItems([]);
            _types.ReplaceOptions([]);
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
            throw new AggregateException("Texture thumbnail retirement failed.", failures);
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
            throw new AggregateException("Texture thumbnail retirement failed.", failures);
        }
    }

    /// <summary>Shares one shutdown attempt and retains successful completion without touching the retired native view.</summary>
    /// <returns>The active or successful attempt; a later call retries an unsuccessful resource retirement.</returns>
    /// <remarks>Call on the owning UI thread, like the existing native presentation methods.</remarks>
    public ValueTask DisposeAsync()
    {
        if (_disposal is { IsFaulted: false, IsCanceled: false })
        {
            return new ValueTask(_disposal);
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _disposal = completion.Task;
        _ = CompleteDisposalAsync(completion);
        return new ValueTask(completion.Task);
    }

    /// <summary>Completes the published marker after the original ordered cleanup succeeds or reports its failure.</summary>
    /// <param name="completion">The attempt already visible to concurrent and reentrant callers.</param>
    /// <returns>Completion after the marker receives the original cleanup outcome.</returns>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        try
        {
            await DisposeCoreAsync();
            completion.TrySetResult();
        }
        catch (Exception error)
        {
            completion.TrySetException(error);
        }
    }

    /// <summary>Drains thumbnail readers before the existing preference, cache and native-view retirement steps.</summary>
    /// <returns>Completion in the original cleanup order, preserving an unsuccessful loader for a later retry.</returns>
    private async Task DisposeCoreAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _gallery.PreviewFocusChanged -= OnPreviewFocusChanged;
            _gallery.ThumbnailRequested -= OnThumbnailRequested;
            _gallery.ThumbnailScaleChanged -= OnThumbnailScaleChanged;
            _gallery.ItemActivated -= OnItemActivated;
            _location.UpRequested -= OnUpRequested;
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
        await ClearAsync();
        await _toolbar.DisposeAsync();
        await _cacheControl.DisposeAsync();
        _gallery.Dispose();
    }
}
