using System.Globalization;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Settings;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Lifetime;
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
    private readonly BrowserTypeFilterSelection _typeSelection = new();
    private readonly BrowserTypeFilterControl _typeFilters = new();
    private readonly List<VideoBrowserTile> _tiles = [];
    private readonly HashSet<VideoBrowserTile> _tileMembership = new(ReferenceEqualityComparer.Instance);
    // Pending first attempts remain queued while native callbacks can append owners during drainage.
    private readonly List<IAsyncDisposable> _retiringOwners = [];
    private readonly RetainedAsyncDisposal _retainedOwners = new();
    private LocalizationController? _localization;
    private bool _disposed;
    private bool _galleryDisposed;
    private bool _updatingTypes;
    private long _revision;
    private Task? _disposeTask;
    private Task _retirement = Task.CompletedTask;
    private Task? _thumbnailRefresh;
    private double _thumbnailScale = 1;
    private BrowserSnapshot? _thumbnailSnapshot;
    private IReadOnlyDictionary<SfdFileEntry, AssetReference>? _thumbnailReferences;
    private Vid1DecoderOptions? _thumbnailOptions;
    private ThumbnailLoader<SfdFileEntry>? _loader;
    private BrowserLease? _lease;
    private ApplicationThumbnailCache? _cache;
    private DecodedMediaProviderChain? _decoders;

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
        gallery.ConfigurePreviewFocus(() => _disposed || _updatingTypes || _filter.IsUpdating,
            tile => tile is VideoBrowserTile video && _tileMembership.Contains(video));
        gallery.PreviewFocusChanged += OnPreviewFocusChanged;
        toolbar.SearchChanged += OnSearchChanged;
        _typeSelection.Changed += OnSearchChanged;
        toolbar.Filters = _typeFilters;
        gallery.ThumbnailRequested += OnThumbnailRequested;
        gallery.ThumbnailScaleChanged += OnThumbnailScaleChanged;
    }

    /// <summary>Requests the existing preview pipeline only for a newly focused occurrence.</summary>
    internal event EventHandler<SfdFileEntry>? PreviewRequested;

    /// <summary>Restores this workflow's layout and observes the existing window language owner once.</summary>
    /// <param name="localization">The mounted window's shared localization controller.</param>
    /// <returns>Completion of the retained toolbar's preference read.</returns>
    internal async Task InitializeAsync(LocalizationController localization)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_localization is not null)
        {
            return;
        }
        _localization = localization;
        _typeFilters.Initialize(_typeSelection, localization, "Video.FilterTypes");
        localization.Language.Changed += OnLanguageChanged;
        OnLanguageChanged(null, EventArgs.Empty);
        var workflowPath = Path.Combine(Path.GetDirectoryName(SettingsLocation.ForApplication("NeversoftMultitool"))!, "workflow.json");
        await _toolbar.InitializeAsync(_gallery, localization,
            new BrowserViewSettings(new WorkflowSettingsStore(workflowPath), "Video"));
    }

    /// <summary>Receives the window's lazy shared cache owner without opening storage on the UI thread.</summary>
    /// <param name="cache">The single cache owner shared by this window's applicable producers.</param>
    internal void ConfigureThumbnailCache(ApplicationThumbnailCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_cache is not null && !ReferenceEquals(_cache, cache))
        {
            throw new InvalidOperationException("The video browser already has a thumbnail cache owner.");
        }
        _cache = cache;
    }

    /// <summary>Borrows the window's existing fallback providers for ordinary posters after Windows explicitly declines.</summary>
    /// <param name="decoders">The same ordered codec registry used by the active video player.</param>
    internal void ConfigureMediaDecoders(DecodedMediaProviderChain decoders)
    {
        ArgumentNullException.ThrowIfNull(decoders);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_decoders is not null && !ReferenceEquals(_decoders, decoders))
        {
            throw new InvalidOperationException("The video browser codec providers are already configured.");
        }
        _decoders = decoders;
    }

    /// <summary>Replaces presentation adapters and retains the actual source snapshot for lazy video posters.</summary>
    /// <param name="entries">The original operation entries in their existing scan order.</param>
    /// <param name="snapshot">The source being scanned, or null for a legacy scan without source ownership.</param>
    /// <returns>Completion after obsolete thumbnail workers release their source and new tiles are published.</returns>
    internal async Task ReplaceItemsAsync(IEnumerable<SfdFileEntry> entries, BrowserSnapshot? snapshot = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var revision = ++_revision;
        await ClearCoreAsync();
        if (_disposed || revision != _revision)
        {
            return;
        }
        snapshot?.CancellationToken.ThrowIfCancellationRequested();
        var items = entries.ToList();
        var references = new Dictionary<SfdFileEntry, AssetReference>(ReferenceEqualityComparer.Instance);
        try
        {
            if (snapshot?.Source is FolderAssetSource or ExploreArchiveSource && _cache is not null)
            {
                _lease = snapshot.AcquireLease();
                var source = snapshot.Source;
                foreach (var entry in items)
                {
                    snapshot.CancellationToken.ThrowIfCancellationRequested();
                    if (SupportsPoster(entry.FileName) &&
                        VideoPosterReference.TryCreate(source, entry.Source, entry.RelativePath, entry.CartridgeOwner) is { } reference)
                    {
                        references.TryAdd(entry, reference);
                    }
                }
                _thumbnailSnapshot = snapshot;
                _thumbnailReferences = references;
                _thumbnailOptions = Vid1DecoderOptions.Capture();
                CreateThumbnailOwner(snapshot, references, _thumbnailOptions);
            }
            var culture = _localization?.Language.Culture ?? CultureInfo.GetCultureInfo("en-US");
            var pseudo = _localization?.Language.IsPseudoLocalized == true;
            var catalog = _localization?.Language.Catalog ?? ExploreStrings.Create(culture);
            var shared = SharedStrings.Create(culture, pseudo);
            foreach (var entry in items)
            {
                _tiles.Add(new VideoBrowserTile(entry, catalog, shared, references.ContainsKey(entry),
                    () => !_disposed && revision == _revision && snapshot?.CancellationToken.IsCancellationRequested != true));
            }
            _tileMembership.UnionWith(_tiles);
            _updatingTypes = true;
            try
            {
                _typeSelection.ReplaceOptions(items.GroupBy(TypeId, StringComparer.Ordinal)
                    .OrderBy(group => group.Key, StringComparer.Ordinal)
                    .Select(group => new BrowserTypeFilterOption(group.Key, group.Key, group.LongCount())));
                _filter.SetFilter(_toolbar.Query, MatchesType);
                _filter.ReplaceItems(_tiles);
            }
            finally { _updatingTypes = false; }
            _gallery.ResetScrollPositions();
        }
        catch
        {
            await ClearAsync();
            throw;
        }
    }

    /// <summary>Recreates only poster workers, retaining the original source references and decoder settings.</summary>
    /// <param name="snapshot">The exact source opening admitted by this gallery.</param>
    /// <param name="references">The original occurrence mapping captured for the published rows.</param>
    /// <param name="options">The immutable decoder settings from that same source attachment.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Successful construction transfers the producer and source lease to _loader. Failed construction retains their ordered cleanup in _retiringOwners; both callers drain current and retired owners after failed admission.")]
    private void CreateThumbnailOwner(BrowserSnapshot snapshot,
        IReadOnlyDictionary<SfdFileEntry, AssetReference> references, Vid1DecoderOptions options)
    {
        snapshot.CancellationToken.ThrowIfCancellationRequested();
        var cache = _cache ?? throw new InvalidOperationException("Video thumbnail cache was not configured.");
        var source = snapshot.Source;
        var sourceLease = _lease ??= snapshot.AcquireLease();
        var scale = _gallery.ThumbnailScale;
        var pixels = Math.Clamp((int)Math.Ceiling(ThumbnailGallery.ThumbnailCellDips * scale),
            1, Slfx77.Multitool.Media.Video.VideoPoster.MaximumDimension);
        var decoders = _decoders ?? throw new InvalidOperationException("Video codec providers were not configured.");
        var producer = new VideoBrowserThumbnailProducer(snapshot, cache, decoders);
        try
        {
            _loader = new ThumbnailLoader<SfdFileEntry>(_gallery.DispatcherQueue, pixels, scale,
                decoderOwner: producer, inputOwner: sourceLease);
        }
        catch
        {
            // Construction did not transfer ownership; keep dependent cleanup ahead of the original lease.
            _retiringOwners.Add(new MediaInputOwner(producer, sourceLease));
            _lease = null;
            throw;
        }
        _lease = null;
        _thumbnailScale = scale;
        _loader.BeginContentSession((entry, size, token) =>
        {
            if (!references.TryGetValue(entry, out var reference))
            {
                return new ThumbnailContent(null);
            }
            return IsManagedPoster(entry.FileName)
                ? new ThumbnailContent(ReadPoster(source, reference, size, options, cache, token))
                : producer.Produce(entry, reference, size, token);
        }, snapshot.CancellationToken);
    }

    /// <summary>Coalesces actual display-scale changes without replacing rows, checks or playback.</summary>
    /// <param name="sender">The retained gallery.</param>
    /// <param name="args">The display-scale notification.</param>
    private async void OnThumbnailScaleChanged(object? sender, EventArgs args)
    {
        if (_disposed || _thumbnailSnapshot is not { } snapshot || snapshot.CancellationToken.IsCancellationRequested ||
            _thumbnailReferences is not { } references || _thumbnailOptions is not { } options ||
            (_loader is not null && _thumbnailScale == _gallery.ThumbnailScale) ||
            _thumbnailRefresh is { IsCompleted: false })
        {
            return;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _thumbnailRefresh = completion.Task;
        _ = RefreshThumbnailScaleAsync(snapshot, references, options, _revision, completion);
        try { await completion.Task; }
        catch (Exception error)
        {
            try { System.Diagnostics.Trace.TraceError("Video thumbnail scale refresh failed: {0}", error); }
            catch (Exception reportingFailure) { System.Diagnostics.Debug.WriteLine(reportingFailure); }
        }
    }

    /// <summary>Drains the old bounded workers before resetting and requeuing existing realized posters.</summary>
    /// <param name="snapshot">The source opening captured before retirement can yield.</param>
    /// <param name="references">The retained original occurrence mapping.</param>
    /// <param name="options">The unchanged source decoder settings.</param>
    /// <param name="revision">The attachment generation invalidated by source replacement or shutdown.</param>
    /// <param name="completion">The refresh already registered for source drainage.</param>
    /// <returns>Completion after the registered outcome is settled.</returns>
    private async Task RefreshThumbnailScaleAsync(BrowserSnapshot snapshot,
        IReadOnlyDictionary<SfdFileEntry, AssetReference> references, Vid1DecoderOptions options,
        long revision, TaskCompletionSource completion)
    {
        try
        {
            while (IsThumbnailSourceCurrent(snapshot, revision) &&
                   (_loader is null || _thumbnailScale != _gallery.ThumbnailScale))
            {
                DetachThumbnailOwners();
                await RetireThumbnailOwnersAsync();
                if (!IsThumbnailSourceCurrent(snapshot, revision))
                {
                    break;
                }
                foreach (var tile in _tiles.ToArray())
                {
                    tile.Reset();
                    if (!IsThumbnailSourceCurrent(snapshot, revision))
                    {
                        break;
                    }
                }
                if (!IsThumbnailSourceCurrent(snapshot, revision))
                {
                    break;
                }
                try
                {
                    CreateThumbnailOwner(snapshot, references, options);
                }
                catch (Exception creationError)
                {
                    DetachThumbnailOwners();
                    try { await RetireThumbnailOwnersAsync(); }
                    catch (Exception cleanupError) { throw new AggregateException(creationError, cleanupError); }
                    throw;
                }
                foreach (var tile in _filter.VisibleItems.ToArray())
                {
                    if (!IsThumbnailSourceCurrent(snapshot, revision))
                    {
                        break;
                    }
                    if (tile.IsRealized && tile.CanRequestThumbnail)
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

    /// <summary>Rejects a scale refresh after its exact original source attachment retires.</summary>
    /// <param name="snapshot">The source opening admitted before the first await.</param>
    /// <param name="revision">The same gallery attachment generation.</param>
    /// <returns>Whether recreating workers can still serve the published rows.</returns>
    private bool IsThumbnailSourceCurrent(BrowserSnapshot snapshot, long revision) =>
        !_disposed && revision == _revision && ReferenceEquals(snapshot, _thumbnailSnapshot) &&
        !snapshot.CancellationToken.IsCancellationRequested;

    /// <summary>Runs the portable cached producer on the dedicated worker; unsupported profiles report unavailable artwork.</summary>
    /// <param name="source">The folder or archive retained by this session's lease.</param>
    /// <param name="reference">The captured original occurrence, independent of sorting and filtering.</param>
    /// <param name="size">The requested device-pixel bound.</param>
    /// <param name="options">The fixed decoder settings for this source session.</param>
    /// <param name="cache">The window's optional persistent storage owner.</param>
    /// <param name="token">The worker token canceled with the source or gallery.</param>
    /// <returns>An owned fitted poster, or null when this adapter cannot produce one.</returns>
    private static DecodedImage? ReadPoster(IAssetSource source, AssetReference reference, int size,
        Vid1DecoderOptions options, ApplicationThumbnailCache cache, CancellationToken token)
    {
        try
        {
            var originalFileName = reference.Path[(reference.Path.LastIndexOf('/') + 1)..];
            var extension = Path.GetExtension(originalFileName);
            ValueTask<DecodedImage?> operation;
            if (extension.Equals(".str", StringComparison.OrdinalIgnoreCase))
            {
                operation = StrCachedPoster.ReadAsync(source, reference, originalFileName, size, cache, token);
            }
            else if (extension.Equals(".vid", StringComparison.OrdinalIgnoreCase))
            {
                operation = Vid1CachedPoster.ReadAsync(source, reference, originalFileName, size, options, cache, token);
            }
            else
            {
                throw new NotSupportedException("This poster requires shared Windows-first media admission.");
            }
            return operation.AsTask().GetAwaiter().GetResult();
        }
        catch (NotSupportedException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>Preserves the existing managed game-codec poster paths independently of ordinary native admission.</summary>
    /// <param name="fileName">The unchanged original input name.</param>
    /// <returns>True only for the existing VID1 and STR poster adapters.</returns>
    private static bool IsManagedPoster(string fileName) =>
        Path.GetExtension(fileName).Equals(".vid", StringComparison.OrdinalIgnoreCase)
        || Path.GetExtension(fileName).Equals(".str", StringComparison.OrdinalIgnoreCase);

    /// <summary>Admits implemented poster formats without reading media on the UI thread.</summary>
    /// <param name="fileName">The original filename, without performing a payload read on the UI thread.</param>
    /// <returns>Whether realization can request managed or external decoding; worker validation checks tools and content.</returns>
    private static bool SupportsPoster(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        return extension.Equals(".vid", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".str", StringComparison.OrdinalIgnoreCase) || FfmpegVideoFormats.HasVideoSuffix(fileName);
    }

    /// <summary>Queues only realized, admitted tiles belonging to the current source projection.</summary>
    /// <param name="sender">The shared native gallery.</param>
    /// <param name="tile">The realized item, whose export check remains independent.</param>
    private void OnThumbnailRequested(object? sender, ThumbnailTile tile)
    {
        if (!_disposed && tile is VideoBrowserTile video && video.CanRequestThumbnail && _tileMembership.Contains(video))
        {
            _loader?.Request(video);
        }
    }

    /// <summary>Detaches tiles and retains each source owner until its dependent thumbnail work retires.</summary>
    /// <returns>The active retirement attempt; later calls retry only unfinished owners after failure.</returns>
    internal Task ClearAsync()
    {
        _revision++;
        return ClearCoreAsync();
    }

    /// <summary>Detaches the current projection and shares cleanup without changing its caller's reserved revision.</summary>
    /// <returns>The active retirement attempt, retaining failed source owners for retry.</returns>
    private async Task ClearCoreAsync()
    {
        _thumbnailSnapshot = null;
        _thumbnailReferences = null;
        _thumbnailOptions = null;
        DetachThumbnailOwners();
        ExceptionDispatchInfo? presentationFailure = null;
        try
        {
            if (!_disposed)
            {
                _gallery.ClearPreviewFocus();
                _filter.ReplaceItems([]);
                _updatingTypes = true;
                try { _typeSelection.ReplaceOptions([]); }
                finally { _updatingTypes = false; }
                foreach (var tile in _tiles)
                {
                    tile.Dispose();
                }
                _tiles.Clear();
                _tileMembership.Clear();
                _gallery.ResetScrollPositions();
            }
        }
        catch (Exception error)
        {
            // Native presentation failures must not bypass accepted refresh or source-owner drainage.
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
        try { await RetireThumbnailOwnersAsync(); }
        catch (Exception cleanupError) when (presentationFailure is not null)
        {
            throw new AggregateException(presentationFailure.SourceException, cleanupError);
        }
        presentationFailure?.Throw();
    }

    /// <summary>Registers current poster ownership before callbacks can start another retirement.</summary>
    private void DetachThumbnailOwners()
    {
        if (_loader is { } loader)
        {
            _retiringOwners.Add(loader);
            _loader = null;
        }
        if (_lease is { } lease)
        {
            _retiringOwners.Add(lease);
            _lease = null;
        }
    }

    /// <summary>Starts or joins the existing serial retirement attempt, retaining failures for explicit retry.</summary>
    /// <returns>Completion of every currently detached poster owner.</returns>
    private Task RetireThumbnailOwnersAsync()
    {
        if (!_retirement.IsCompleted)
        {
            return _retirement;
        }
        if (_retiringOwners.Count == 0 && !_retainedOwners.HasPending)
        {
            return Task.CompletedTask;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _retirement = completion.Task;
        _ = RetireOwnersAsync(completion);
        return _retirement;
    }

    /// <summary>Drains queued owners while Shared retains failed cleanup for later explicit retry.</summary>
    /// <param name="completion">The attempt published before invoking cancellation or release callbacks.</param>
    /// <returns>Completion after all detached owners finish or their retained failures are reported.</returns>
    /// <remarks>Capture the pending batch before retry callbacks. Reentrant arrivals wait for the next successful
    /// batch, and a newly failed current owner is never retried automatically within this drain.</remarks>
    private async Task RetireOwnersAsync(TaskCompletionSource completion)
    {
        try
        {
            var pending = _retiringOwners.ToArray();
            List<Exception> failures = [];
            try { await _retainedOwners.RetryFailedAsync(); }
            catch (Exception error) { failures.Add(error); }
            while (true)
            {
                foreach (var owner in pending)
                {
                    try
                    {
                        var retiring = _retainedOwners.Own(owner)!;
                        _retiringOwners.Remove(owner);
                        await retiring.DisposeAsync();
                    }
                    catch (Exception error) { failures.Add(error); }
                }
                if (failures.Count > 0)
                {
                    throw new AggregateException("Video thumbnail retirement failed.", failures);
                }
                if (_retiringOwners.Count == 0)
                {
                    break;
                }
                pending = _retiringOwners.ToArray();
            }
            completion.TrySetResult();
        }
        catch (Exception error) { completion.TrySetException(error); }
    }

    /// <summary>Searches stable source names and paths without reading media or changing operation checks.</summary>
    /// <param name="tile">The retained adapter.</param>
    /// <returns>The original filename, relative path and complete source path.</returns>
    private static IEnumerable<string?> SearchFields(VideoBrowserTile tile) =>
        [tile.FileName, tile.Reference.RelativePath, tile.FilePath];

    /// <summary>Uses the original extension as an invariant filter identity without inspecting media.</summary>
    /// <param name="entry">The original scanned occurrence.</param>
    /// <returns>The uppercase extension, or the Shared unknown-type label key for an extensionless name.</returns>
    private static string TypeId(SfdFileEntry entry)
    {
        var extension = Path.GetExtension(entry.FileName).ToUpperInvariant();
        return extension.Length == 0 ? "SceneInspection.Unknown" : extension;
    }

    /// <summary>Applies the source's retained type decisions without altering preview or export state.</summary>
    /// <param name="tile">The exact original occurrence in the current projection.</param>
    /// <returns>Whether its type remains selected.</returns>
    private bool MatchesType(VideoBrowserTile tile) => _typeSelection.IsSelected(TypeId(tile.Reference));

    /// <summary>Changes visibility while preserving a hidden preview and all conversion checks.</summary>
    /// <param name="sender">The shared toolbar.</param>
    /// <param name="args">The native query-change notification.</param>
    private void OnSearchChanged(object? sender, EventArgs args)
    {
        if (_disposed || _updatingTypes)
        {
            return;
        }
        _filter.SetFilter(_toolbar.Query, MatchesType);
        // A sorted table queues its source reset first; restore only after that committed projection.
        _gallery.QueuePreviewFocusRestore();
    }

    /// <summary>Forwards one Shared-admitted focus change for the exact original video occurrence.</summary>
    /// <param name="sender">The shared gallery retaining hidden focus and suppressing repeat restoration.</param>
    /// <param name="focused">The current tile admitted by this projection's existing update and membership rules.</param>
    private void OnPreviewFocusChanged(object? sender, ThumbnailTile focused)
    {
        if (_disposed || focused is not VideoBrowserTile tile)
        {
            return;
        }
        PreviewRequested?.Invoke(this, tile.Reference);
    }

    /// <summary>Refreshes existing tile tooltips and captions without resetting query, focus or playback.</summary>
    /// <param name="sender">The window's existing language owner.</param>
    /// <param name="args">The committed display-language notification.</param>
    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        if (_disposed || _localization is null)
        {
            return;
        }
        var language = _localization.Language;
        var shared = SharedStrings.Create(language.Culture, language.IsPseudoLocalized);
        foreach (var tile in _tiles)
        {
            tile.SetDisplayCatalog(language.Catalog, shared);
        }
    }

    /// <summary>Closes admission once and shares a retryable thumbnail and settings retirement attempt.</summary>
    /// <returns>The active or successful shutdown; failed owner releases can be retried.</returns>
    public ValueTask DisposeAsync()
    {
        if (_disposeTask is { IsFaulted: false, IsCanceled: false })
        {
            return new(_disposeTask);
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _disposeTask = completion.Task;
        _ = CompleteDisposalAsync(completion);
        return new(_disposeTask);
    }

    /// <summary>Reports cleanup through the completion published before source cancellation can reenter disposal.</summary>
    /// <param name="completion">The window's retained shutdown completion.</param>
    /// <returns>Completion after either success or cleanup failure has been recorded.</returns>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        try { await DisposeCoreAsync(); completion.TrySetResult(); }
        catch (Exception error) { completion.TrySetException(error); }
    }

    /// <summary>Detaches observers once, retries unfinished owners, and closes the gallery after thumbnail drainage.</summary>
    /// <returns>Completion or the collected thumbnail, settings and native-view cleanup failures.</returns>
    private async Task DisposeCoreAsync()
    {
        var retirement = ClearAsync();
        if (!_disposed)
        {
            _disposed = true;
            _gallery.PreviewFocusChanged -= OnPreviewFocusChanged;
            _toolbar.SearchChanged -= OnSearchChanged;
            _typeSelection.Changed -= OnSearchChanged;
            _gallery.ThumbnailRequested -= OnThumbnailRequested;
            _gallery.ThumbnailScaleChanged -= OnThumbnailScaleChanged;
            if (_localization is not null)
            {
                _localization.Language.Changed -= OnLanguageChanged;
            }
            _localization = null;
            PreviewRequested = null;
            FileTableBehavior.SetIsEnabled(_tableHost, false);
            Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetHeader(_tableHost, null);
            Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetItemsView(_tableHost, null);
            _gallery.ItemsView.ItemsSource = null;
            _filter.Dispose();
        }
        List<Exception> failures = [];
        try { await retirement; } catch (Exception error) { failures.Add(error); }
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
            try { await _toolbar.DisposeAsync(); } catch (Exception error) { failures.Add(error); }
        }
        if (retirement.IsCompletedSuccessfully && !_galleryDisposed)
        {
            try { _gallery.Dispose(); _galleryDisposed = true; }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Video browser cleanup failed.", failures);
        }
    }
}
