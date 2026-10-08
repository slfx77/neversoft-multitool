using System.Globalization;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Settings;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.WinUI.Images;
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
    private readonly HashSet<VideoBrowserTile> _tileMembership = new(ReferenceEqualityComparer.Instance);
    private LocalizationController? _localization;
    private VideoBrowserTile? _focused;
    private bool _disposed;
    private Task? _disposeTask;
    private Task _retirement = Task.CompletedTask;
    private ThumbnailLoader<SfdFileEntry>? _loader;
    private BrowserLease? _lease;
    private ApplicationThumbnailCache? _cache;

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
        gallery.ThumbnailRequested += OnThumbnailRequested;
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

    /// <summary>Receives the window's lazy shared cache owner without opening storage on the UI thread.</summary>
    /// <param name="cache">The single cache owner shared by this window's applicable producers.</param>
    internal void ConfigureThumbnailCache(ApplicationThumbnailCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_cache is not null && !ReferenceEquals(_cache, cache))
            throw new InvalidOperationException("The video browser already has a thumbnail cache owner.");
        _cache = cache;
    }

    /// <summary>Replaces presentation adapters and retains the actual source snapshot for lazy video posters.</summary>
    /// <param name="entries">The original operation entries in their existing scan order.</param>
    /// <param name="snapshot">The source being scanned, or null for a legacy scan without source ownership.</param>
    /// <returns>Completion after obsolete thumbnail workers release their source and new tiles are published.</returns>
    internal async Task ReplaceItemsAsync(IEnumerable<SfdFileEntry> entries, BrowserSnapshot? snapshot = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await ClearAsync();
        if (_disposed) return;
        snapshot?.CancellationToken.ThrowIfCancellationRequested();
        var items = entries.ToList();
        var references = new Dictionary<SfdFileEntry, AssetReference>(ReferenceEqualityComparer.Instance);
        try
        {
            if (snapshot?.Source is FolderAssetSource or ExploreArchiveSource && _cache is { } cache)
            {
                _lease = snapshot.AcquireLease();
                var source = snapshot.Source;
                foreach (var entry in items)
                {
                    snapshot.CancellationToken.ThrowIfCancellationRequested();
                    if (SupportsPoster(entry.FileName) &&
                        VideoPosterReference.TryCreate(source, entry.Source, entry.RelativePath) is { } reference)
                        references.TryAdd(entry, reference);
                }
                var options = Vid1DecoderOptions.Capture();
                var scale = _gallery.XamlRoot?.RasterizationScale ?? 1;
                var pixels = Math.Clamp((int)Math.Ceiling(ThumbnailGallery.ThumbnailCellDips * scale),
                    1, Slfx77.Multitool.Media.Video.VideoPoster.MaximumDimension);
                _loader = new ThumbnailLoader<SfdFileEntry>(_gallery.DispatcherQueue, pixels, scale);
                _loader.BeginSession((entry, size, token) => references.TryGetValue(entry, out var reference)
                        ? ReadPoster(source, reference, size, options, cache, token) : null,
                    snapshot.CancellationToken);
            }
            var culture = _localization?.Language.Culture ?? CultureInfo.GetCultureInfo("en-US");
            var pseudo = _localization?.Language.IsPseudoLocalized == true;
            var catalog = _localization?.Language.Catalog ?? ExploreStrings.Create(culture);
            var shared = SharedStrings.Create(culture, pseudo);
            foreach (var entry in items)
                _tiles.Add(new VideoBrowserTile(entry, catalog, shared, references.ContainsKey(entry)));
            _tileMembership.UnionWith(_tiles);
            _filter.ReplaceItems(_tiles);
            _gallery.ResetScrollPositions();
        }
        catch
        {
            await ClearAsync();
            throw;
        }
    }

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
                operation = StrCachedPoster.ReadAsync(source, reference, originalFileName, size, cache, token);
            else if (extension.Equals(".vid", StringComparison.OrdinalIgnoreCase))
                operation = Vid1CachedPoster.ReadAsync(source, reference, originalFileName, size, options, cache, token);
            else
                operation = FfmpegPoster.ReadAsync(source, reference, originalFileName, size, token);
            return operation.AsTask().GetAwaiter().GetResult();
        }
        catch (NotSupportedException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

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
            _loader?.Request(video);
    }

    /// <summary>Detaches tiles immediately, then drains all obsolete decoders before releasing their source leases.</summary>
    /// <returns>Completion shared with overlapping source replacement and window shutdown.</returns>
    internal Task ClearAsync()
    {
        if (_disposed) return _retirement;
        var loader = _loader;
        var lease = _lease;
        _loader = null;
        _lease = null;
        _focused = null;
        _gallery.ItemsView.SelectedItem = null;
        _filter.ReplaceItems([]);
        foreach (var tile in _tiles) tile.Dispose();
        _tiles.Clear();
        _tileMembership.Clear();
        _gallery.ResetScrollPositions();
        if (loader is not null || lease is not null)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _retirement = Task.WhenAll(_retirement, completion.Task);
            _ = RetireSourceAsync(loader, lease, completion);
        }
        return _retirement;
    }

    /// <summary>Retains the source even while an asynchronous decoder or filesystem operation is finishing.</summary>
    /// <param name="loader">The detached source worker and bounded memory cache.</param>
    /// <param name="lease">The source ownership released only after that worker stops.</param>
    /// <param name="completion">The completion published before invoking any cancellation callbacks.</param>
    /// <returns>Completion after worker and source cleanup have been reported to the retained owner.</returns>
    private static async Task RetireSourceAsync(ThumbnailLoader<SfdFileEntry>? loader, BrowserLease? lease,
        TaskCompletionSource completion)
    {
        try
        {
            try
            {
                if (loader is not null) await loader.DisposeAsync();
            }
            finally
            {
                if (lease is not null) await lease.DisposeAsync();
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
            ReferenceEquals(tile, _focused) || !_tileMembership.Contains(tile)) return;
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
    public ValueTask DisposeAsync()
    {
        if (_disposeTask is not null) return new(_disposeTask);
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

    /// <summary>Retires table observers before disposing its source projection and the native gallery.</summary>
    /// <returns>Completion of queued toolbar preference writes.</returns>
    private async Task DisposeCoreAsync()
    {
        var retirement = ClearAsync();
        _disposed = true;
        _gallery.ItemsView.SelectionChanged -= OnSelectionChanged;
        _toolbar.SearchChanged -= OnSearchChanged;
        _gallery.ThumbnailRequested -= OnThumbnailRequested;
        if (_localization is not null) _localization.Language.Changed -= OnLanguageChanged;
        _localization = null;
        PreviewRequested = null;
        FileTableBehavior.SetIsEnabled(_tableHost, false);
        Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetHeader(_tableHost, null);
        Slfx77.Multitool.WinUI.Tables.FileTableBehavior.SetItemsView(_tableHost, null);
        _gallery.ItemsView.ItemsSource = null;
        _filter.Dispose();
        _gallery.Dispose();
        try { await retirement; }
        finally { await _toolbar.DisposeAsync(); }
    }
}
