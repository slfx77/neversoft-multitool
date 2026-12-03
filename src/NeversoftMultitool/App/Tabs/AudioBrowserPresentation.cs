using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Lifetime;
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
    private readonly RetainedAsyncDisposal _retiring = new();
    private IReadOnlyList<AudioFileEntry> _parents = [];
    private IStringCatalog _catalog = ExploreStrings.Create();
    private LocalizationController? _localization;
    private ApplicationThumbnailCache? _cache;
    private DecodedMediaProviderChain? _decoders;
    private ExploreSourceLifetime? _source;
    private AssetSelectionCatalog<AudioFileEntry, AudioFileEntry>? _checks;
    private ThumbnailLoader<IListEntry>? _loader;
    private MediaInputOwner? _owner;
    private long _revision;
    private bool _refreshQueued;
    private bool _disposed;
    private bool _galleryDisposed;
    private Task? _disposal;
    private Task? _thumbnailRefresh;
    private double _thumbnailScale = 1;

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
        gallery.ConfigurePreviewFocus(
            () => !IsCurrent || _filter.IsUpdating || SharedTable.GetIsUpdating(_tableHost),
            tile => IsCurrent && tile is AudioBrowserTile audio && _tiles.TryGetValue(audio.Reference, out var current)
                && ReferenceEquals(audio, current));
        gallery.PreviewFocusChanged += OnPreviewFocusChanged;
        gallery.ThumbnailRequested += OnThumbnailRequested;
        gallery.ThumbnailScaleChanged += OnThumbnailScaleChanged;
        gallery.ItemContextRequested += OnContextRequested;
        toolbar.SearchChanged += OnSearchChanged;
        _types.Changed += OnSearchChanged;
        toolbar.Filters = _typeFilters;
        toolbar.SettingsFailed += OnFailure;
        cacheControl.Failed += OnFailure;
    }

    /// <summary>The exact focused source row, including while it is hidden by search or collapse.</summary>
    internal IListEntry? SelectedEntry => (_gallery.PreviewFocusedItem as AudioBrowserTile)?.Reference;
    /// <summary>Requests playback only for an actual different user-selected original occurrence.</summary>
    internal event EventHandler<IListEntry>? PreviewRequested;
    /// <summary>Requests lazy expansion through the existing pane decoder without selecting or playing the bank.</summary>
    internal event EventHandler<AudioFileEntry>? ExpansionRequested;
    /// <summary>Reports committed parent-file export checks without changing focused playback or bank expansion.</summary>
    internal event EventHandler? ChecksChanged;
    /// <summary>Counts exact checked parent occurrences, including those hidden by search, filters or collapse.</summary>
    internal int CheckedCount => IsCurrent ? _checks?.SelectedCount ?? 0 : 0;
    /// <summary>Captures the checked original files and banks independently of later visibility or preview changes.</summary>
    /// <returns>Shared's immutable capture, or no inputs when the attached source is no longer current.</returns>
    internal IReadOnlyList<AudioFileEntry> CaptureChecked() => IsCurrent ? _checks?.CaptureSelected() ?? [] : [];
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
        var checks = CreateChecks(source, entries);
        await CreateThumbnailOwnerAsync(source);
        _source = source;
        _checks = checks;
        _parents = entries;
        try
        {
            foreach (var parent in entries)
            {
                parent.PropertyChanged += OnParentChanged;
            }
            _types.ReplaceOptions(entries.GroupBy(FormatIdentity, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => new BrowserTypeFilterOption(group.Key, group.Key, group.LongCount())));
            Refresh();
            RefreshChecks();
        }
        catch (Exception failure)
        {
            try { await ClearCoreAsync(); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }

    /// <summary>Creates bounded artwork workers only after the previous readers, producer and source lease drain.</summary>
    /// <param name="source">The exact retained audio source.</param>
    /// <returns>Completion after ownership and the source callback are registered.</returns>
    private async Task CreateThumbnailOwnerAsync(ExploreSourceLifetime source)
    {
        source.Snapshot.CancellationToken.ThrowIfCancellationRequested();
        var decoders = _decoders ?? throw new InvalidOperationException("Audio browser services have not been configured.");
        MediaInputLease? lease = null;
        AudioBrowserThumbnailProducer? producer = null;
        ThumbnailLoader<IListEntry>? loader = null;
        try
        {
            lease = source.AcquireLease();
            producer = new AudioBrowserThumbnailProducer(source, _cache, decoders);
            var scale = _gallery.ThumbnailScale;
            var pixels = Math.Clamp((int)Math.Ceiling(ThumbnailGallery.ThumbnailCellDips * scale), 1, 1024);
            loader = new ThumbnailLoader<IListEntry>(_gallery.DispatcherQueue, pixels, scale);
            _thumbnailScale = scale;
        }
        catch (Exception failure)
        {
            List<IAsyncDisposable> owners = [];
            if (loader is not null) { owners.Add(loader); }
            if (producer is not null) { owners.Add(producer); }
            if (lease is not null) { owners.Add(lease); }
            var retiring = _retiring.Own(new MediaInputOwner([.. owners]));
            try { await RetireOwnersAsync(retiring); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
        _owner = new MediaInputOwner(loader, producer, lease);
        _loader = loader;
        try
        {
            loader.BeginContentSession(producer.Produce, source.Snapshot.CancellationToken);
        }
        catch (Exception failure)
        {
            var retiring = _retiring.Own(_owner);
            _owner = null;
            _loader = null;
            try { await RetireOwnersAsync(retiring); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }

    /// <summary>Coalesces display-scale changes through one observed thumbnail-only replacement.</summary>
    /// <param name="sender">The retained gallery.</param>
    /// <param name="args">The actual display-scale change.</param>
    private async void OnThumbnailScaleChanged(object? sender, EventArgs args)
    {
        if (!IsCurrent || _source is not { } source || (_loader is not null && _thumbnailScale == _gallery.ThumbnailScale) ||
            _thumbnailRefresh is { IsCompleted: false })
        {
            return;
        }
        var revision = _revision;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _thumbnailRefresh = completion.Task;
        _ = RefreshThumbnailScaleAsync(source, revision, completion);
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
    private async Task RefreshThumbnailScaleAsync(ExploreSourceLifetime source, long revision,
        TaskCompletionSource completion)
    {
        try
        {
            while (IsCurrent && revision == _revision && ReferenceEquals(source, _source) &&
                   (_loader is null || _thumbnailScale != _gallery.ThumbnailScale))
            {
                var retiring = _owner is { } owner ? _retiring.Own(owner) : null;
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
                    if (!IsCurrent || revision != _revision || !ReferenceEquals(source, _source))
                    {
                        break;
                    }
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

    /// <summary>Registers each original file or bank against its retained source occurrence without opening children.</summary>
    /// <param name="source">The completed scan owning all supplied rows and archive ancestry.</param>
    /// <param name="parents">Original parent handles in scan order; display names do not identify occurrences.</param>
    /// <returns>An initially unchecked Shared catalog canceled by the original source generation.</returns>
    /// <exception cref="ArgumentException">An input does not belong to the supplied folder or raw-file source.</exception>
    /// <exception cref="NotSupportedException">A physical input has no supported retained source identity.</exception>
    private static AssetSelectionCatalog<AudioFileEntry, AudioFileEntry> CreateChecks(
        ExploreSourceLifetime source, IReadOnlyList<AudioFileEntry> parents)
    {
        var references = new Dictionary<AudioFileEntry, AssetReference>(ReferenceEqualityComparer.Instance);
        foreach (var parent in parents)
        {
            references.Add(parent, GetReference(source, parent));
        }
        return new AssetSelectionCatalog<AudioFileEntry, AudioFileEntry>(source.Snapshot, parents,
            parent => references[parent].Path,
            parent => [new KeyValuePair<AudioFileEntry, AssetReference>(parent, references[parent])]);
    }

    /// <summary>Resolves the original archive ancestry, folder-relative file or directly opened raw-file root.</summary>
    /// <param name="source">The current scan whose exact source identity is retained by the browser.</param>
    /// <param name="entry">An original parent file or bank; cached child rows are never registered.</param>
    /// <returns>The source's existing occurrence-qualified reference or its validated physical-file reference.</returns>
    /// <exception cref="ArgumentException">A physical entry is outside the retained folder or differs from the raw root.</exception>
    /// <exception cref="NotSupportedException">The entry has no supported original source identity.</exception>
    private static AssetReference GetReference(ExploreSourceLifetime source, AudioFileEntry entry)
    {
        var original = source.Snapshot.Source;
        if (entry.Source is ProvingGroundWiiStereoSource stereo)
        {
            if (original is FolderAssetSource folderSource)
            {
                var folderRoot = new Uri(folderSource.Id).LocalPath;
                var index = AssetPath.Normalize(Path.GetRelativePath(folderRoot, stereo.IndexPath));
                _ = AssetPath.Normalize(Path.GetRelativePath(folderRoot, stereo.WadPath));
                return new AssetReference(original.Id, Path.Combine(index, stereo.EntryName));
            }
            if (original is ExploreArchiveSource &&
                (original.PathComparer.Equals(original.Id, new Uri(stereo.IndexPath).AbsoluteUri) ||
                 original.PathComparer.Equals(original.Id, new Uri(stereo.WadPath).AbsoluteUri)))
            {
                return new AssetReference(original.Id, Path.Combine(Path.GetFileName(stereo.IndexPath), stereo.EntryName));
            }
            throw new ArgumentException("The Wii stereo cue does not belong to its retained stream archive.", nameof(entry));
        }
        if (entry.Source is NintendoSfxSampleSource sample)
        {
            if (original is FolderAssetSource)
            {
                // The retained folder scan supplied the relative physical bank path and sample occurrence.
                return new AssetReference(original.Id, entry.RelativePath);
            }
            if (original is ExploreArchiveSource && original.PathComparer.Equals(original.Id, new Uri(sample.BankPath).AbsoluteUri))
            {
                return new AssetReference(original.Id, Path.Combine(original.DisplayName, sample.EntryName));
            }
            throw new ArgumentException("The Nintendo sound sample does not belong to its retained bank.", nameof(entry));
        }
        if (entry.Source is ArchiveAssetSource archive)
        {
            var occurrence = source.GetReference(archive);
            if (source.Snapshot.Source is FolderAssetSource folder)
            {
                // Selection belongs to the folder; retain the cartridge path and complete nested slot chain.
                var cartridgePath = Path.GetRelativePath(new Uri(folder.Id).LocalPath, archive.Backend.ArchivePath);
                return new AssetReference(folder.Id, Path.Combine(cartridgePath, occurrence.Path), occurrence.OccurrenceId);
            }
            return occurrence;
        }
        if (entry.Source.FileSystemPath is not { } path)
        {
            throw new NotSupportedException("The audio selection input has no retained occurrence identity.");
        }
        var fullPath = Path.GetFullPath(path);
        if (original is FolderAssetSource)
        {
            return new AssetReference(original.Id, Path.GetRelativePath(new Uri(original.Id).LocalPath, fullPath));
        }
        if (original is ExploreArchiveSource root && root.BorrowFileSystem() is null
            && original.PathComparer.Equals(original.Id, new Uri(fullPath).AbsoluteUri))
        {
            // Raw-ROM sources enumerate this exact physical root as a path-only asset, never as an archive slot.
            return new AssetReference(original.Id, original.DisplayName);
        }
        throw new ArgumentException("The audio selection input does not belong to its retained source.", nameof(entry));
    }

    /// <summary>Reprojects only already cached children, retaining expansion, exact focus and existing artwork.</summary>
    internal void Refresh()
    {
        if (!IsCurrent)
        {
            return;
        }
        _filter.ReplaceItems(_parents.Select(GetTile));
        _gallery.QueuePreviewFocusRestore();
    }

    /// <summary>Creates one retained adapter per exact parent or child reference.</summary>
    /// <param name="entry">The original row from the completed catalog.</param>
    /// <returns>Its stable presentation wrapper.</returns>
    private AudioBrowserTile GetTile(IListEntry entry)
    {
        if (!_tiles.TryGetValue(entry, out var tile))
        {
            tile = new AudioBrowserTile(entry, _catalog);
            if (entry is AudioFileEntry parent && _checks is { } checks)
            {
                var parentTile = tile;
                tile.BindExportCheck(
                    () => IsCurrent && ReferenceEquals(_checks, checks) && checks.Contains(parent, parent)
                        && checks.IsChecked(parent, parent),
                    value =>
                    {
                        if (IsCurrent && ReferenceEquals(_checks, checks) && checks.Contains(parent, parent)
                            && _tiles.TryGetValue(parent, out var current) && ReferenceEquals(current, parentTile))
                        {
                            checks.SetChecked(parent, parent, value);
                            RefreshChecks();
                        }
                    });
            }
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

    /// <summary>Checks only currently visible original parents while retaining hidden checks and focused playback.</summary>
    internal void CheckVisible()
    {
        if (!IsCurrent)
        {
            return;
        }
        _checks?.SetChecked(_filter.VisibleItems.Where(static tile => tile.IsParent)
            .Select(static tile => (tile.Parent, tile.Parent)), true);
        RefreshChecks();
    }

    /// <summary>Clears every parent-file check, including hidden occurrences, and reports even an already empty selection.</summary>
    internal void ClearChecks()
    {
        if (!IsCurrent)
        {
            return;
        }
        _checks?.Clear();
        RefreshChecks();
    }

    /// <summary>Refreshes existing parent check bindings after Shared commits selection without rebuilding the projection.</summary>
    private void RefreshChecks()
    {
        foreach (var tile in _tiles.Values)
        {
            if (tile.IsParent)
            {
                tile.RefreshExportCheck();
            }
        }
        ChecksChanged?.Invoke(this, EventArgs.Empty);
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
            _gallery.QueuePreviewFocusRestore();
        }
    }

    /// <summary>Forwards one Shared-admitted focus change for the exact original audio occurrence.</summary>
    /// <param name="sender">The Shared gallery retaining hidden focus and suppressing repeated restoration.</param>
    /// <param name="focused">The current tile admitted by the existing source, filter and table update rules.</param>
    private void OnPreviewFocusChanged(object? sender, ThumbnailTile focused)
    {
        if (!IsCurrent || focused is not AudioBrowserTile tile)
        {
            return;
        }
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
        IAsyncDisposable? retiring = null;
        if (_owner is { } owner)
        {
            retiring = _retiring.Own(owner);
            _owner = null;
        }
        ExceptionDispatchInfo? presentationFailure = null;
        try
        {
            _source = null;
            _checks = null;
            _gallery.ClearPreviewFocus();
            _loader = null;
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
            ChecksChanged?.Invoke(this, EventArgs.Empty);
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
            throw new AggregateException("Audio check presentation and artwork retirement failed.",
                presentationFailure.SourceException, cleanup);
        }
        presentationFailure?.Throw();
    }

    /// <summary>Retries previous failures and separately releases the captured ordered owner once.</summary>
    /// <param name="retiring">The just-detached owner handle, excluded from Shared's earlier-failure snapshot.</param>
    /// <returns>Completion or the original retained cleanup failures.</returns>
    private async Task RetireOwnersAsync(IAsyncDisposable? retiring)
    {
        List<Exception> failures = [];
        try { await _retiring.RetryFailedAsync(); }
        catch (Exception error) { failures.Add(error); }
        if (retiring is not null)
        {
            try { await retiring.DisposeAsync(); }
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
            _gallery.PreviewFocusChanged -= OnPreviewFocusChanged;
            _gallery.ThumbnailRequested -= OnThumbnailRequested;
            _gallery.ThumbnailScaleChanged -= OnThumbnailScaleChanged;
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
