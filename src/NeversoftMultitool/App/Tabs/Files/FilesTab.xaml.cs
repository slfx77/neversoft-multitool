// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Layout;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>
///     Explore &gt; Assets on BMT's columns (Shared AssetBrowserLayout): the source's tree with Up one level
///     (<see cref="FilesTreeColumn" />); the gallery with search, type filter, list and thumbnail modes and Include
///     subfolders; the preview with the picture, player and 3D surfaces, Contents, and Details and Display in a
///     Properties expander; the Render and Extraction pages (<see cref="FilesViewer" />,
///     <see cref="FilesExtractionPane" />); and BMT's checks and bottom strip (<see cref="FilesGalleryChecks" />).
///     A PSX or an archive opens to its entries in the tree and the gallery; a PSX tile is its model's picture.
/// </summary>
public sealed partial class FilesTab : UserControl, IAsyncDisposable
{
    private readonly FilesActivation _activation;
    private readonly FilesAudioRows _audioRows = new();
    private readonly FilesBitmapRows _bitmapRows = new();
    private readonly FilesBrowserPresentation _browser;
    private readonly FilesGalleryChecks _checks;
    private readonly BrowseClassifier _classifier;
    private readonly FilesModelRows _modelRows = new();
    private readonly FilesNavigation _navigation;
    private readonly FilesPreviewHost _preview;
    private readonly AssetResultsView _results;
    private readonly BrowserTypeFilterControl _typeFilter = new();
    private readonly ThumbnailCacheControl _cacheControl = new();
    private readonly FilesStatusReport _reports = new();
    private readonly FilesTextureRows _textureRows = new();
    private readonly FilesThumbnails _thumbnails;
    private readonly FilesTreeColumn _treeColumn;
    private readonly FilesViewer _viewer;
    private readonly long _visibilityCallback;
    private Func<BrowserSnapshot, AssetReference, Task>? _openLevel;
    private Task? _disposal;
    private bool _disposed;
    private BrowseNode? _focused;
    private CancellationTokenSource? _load;
    private LocalizationController? _localization;
    private Task? _reset;
    private long _revision;
    private ApplicationThumbnailCache? _thumbnailCache;
    private BrowseTree? _tree;

    /// <summary>Creates the view and its collaborators; nothing is listed until Explore loads a source.</summary>
    public FilesTab()
    {
        InitializeComponent();
        var viewSelector = new BrowserViewSelector(thumbnailsFirst: true);
        FilesGalleryHost.Children.Remove(FilesTableHost);
        _results = new AssetResultsView(viewSelector, FilesTableHost);
        _results.SelectFolder.IsEnabled = false;
        _results.Filter.Flyout = new Flyout
        {
            Content = new StackPanel { Spacing = 8, MinWidth = 208, MaxWidth = 400, Children = { _typeFilter, _cacheControl } }
        };
        AutomationProperties.SetAutomationId(_results, "Files.BrowserToolbar");
        AutomationProperties.SetAutomationId(_results.Filter, "Browser.Filters");
        AutomationProperties.SetAutomationId(_results.Search, "Browser.Search");
        AutomationProperties.SetAutomationId(_results.ToggleTree, "Files.Tree.Toggle");
        AutomationProperties.SetAutomationId(_results.Recursive, "Browser.IncludeSubfolders");
        AutomationProperties.SetAutomationId(_results.SelectVisible, "Files.SelectVisible");
        AutomationProperties.SetAutomationId(_results.SelectFolder, "Browser.SelectFolderContents");
        AutomationProperties.SetAutomationId(_results.FoldersHeading, "Files.LocationShortcuts.Heading");
        AutomationProperties.SetAutomationId(_results.Status, "Files.Status");
        AutomationProperties.SetAutomationId(_results.CheckedStatus, "Files.CheckedCount");
        AutomationProperties.SetLiveSetting(_results.Status, AutomationLiveSetting.Polite);
        FilesLayout.GalleryContent = _results;
        FilesLayout.UseTreeToolbarButton(_results.ToggleTree);
        _classifier = new BrowseClassifier(
            [TextureMemberProvider.NameRule, FilesVideoFiles.NameRule, FilesAudioFiles.NameRule],
            [
                new FilesMemberProviders(new TextureMemberProvider(_textureRows),
                    new AudioMemberProvider(_audioRows, () => _tree))
            ]);
        FilesImage.Configure(_textureRows, _bitmapRows, () => _reports.Current);
        // Lanes in the order a node asks them: a PSX gets its model's isometric picture, its members their textures.
        _thumbnails = new FilesThumbnails(FilesGallery,
        [
            new FilesThumbnailLane(FilesThumbnailLanes.Models,
                tree => new FilesModelProducer(tree, _modelRows, _thumbnailCache)),
            new FilesThumbnailLane(FilesThumbnailLanes.Pictures,
                tree => new FilesPictureProducer(tree, _textureRows, _bitmapRows)),
            new FilesThumbnailLane(BrowseMedia.Video, tree => new FilesVideoPosterProducer(tree))
        ]);
        _checks = new(FilesGallery, FilesLayout, FilesExtractionPage,
            _results.SelectVisible, FilesSelectNone, FilesExtractSelected);
        _browser = new FilesBrowserPresentation(FilesGallery, _results, viewSelector, _typeFilter, FilesTableHost,
            new FilesFolderColumn(FilesFolderColumnDefinition, FilesFolderHeader),
            new FilesSortHeader(FilesNameHeader, FilesTypeHeader, FilesSizeHeader, FilesFolderHeader), _thumbnails,
            _checks);
        _navigation = new FilesNavigation(FilesLocation, _results.Recursive);
        _preview = new FilesPreviewHost(FilesPlaceholder, FilesContents, FilesDetails,
            new FilesPreviewMode(FilesPreviewModeBar, FilesPreviewModePreview, FilesPreviewModeContents));
        _activation = new FilesActivation(_navigation, _browser, _preview, _reports, () => _tree,
            node => ReferenceEquals(_focused, node));
        _results.SelectFolder.Click += OnSelectFolderContents;
        _treeColumn = new FilesTreeColumn(FilesTree, _navigation, _browser, _activation, ShowLevelPreviewAsync,
            FilesTreeExpandAll, FilesTreeCollapseAll, new FilesMemberListing(_textureRows));
        FilesExtraction.Configure(_textureRows, _bitmapRows, _audioRows, _checks, _treeColumn.Refresh);
        _cacheControl.Failed += static (_, error) =>
            System.Diagnostics.Trace.TraceError("Files thumbnail cache could not be cleared: {0}", error);
        _preview.AddSurface(FilesImage);
        _preview.AddSurface(FilesModel);
        _preview.AddSurface(FilesVideo);
        _preview.AddSurface(FilesAudio);
        FilesVideo.Configure(_preview.Reroute);
        FilesAudio.Configure(_audioRows, _preview.Reroute);
        FilesAudio.VabRateChanged += OnVabRateChanged;
        _viewer = new FilesViewer(this, FilesModel, FilesDisplay, FilesRender,
            new FilesInspector(FilesPanels, FilesDetailsPanelItem, FilesDisplayPanelItem, FilesDetails, FilesDisplay,
                FilesProperties, FilesPropertiesRow, FilesLayout, FilesRenderPage), _modelRows, _preview.Reroute);
        _browser.FocusChanged += OnFocusChanged;
        _browser.Activated += OnActivated;
        _browser.Failed += _reports.SettingsFailed;
        _browser.OrderFailed += _reports.OrderFailed;
        _browser.SelectionMissed += OnSelectionMissed;
        _thumbnails.Failed += _reports.ThumbnailsFailed;
        _treeColumn.Failed += _reports.PreviewFailed;
        FilesLayout.SettingsFailed += _reports.SettingsFailed;
        FilesImage.BitmapWidthChanged += OnBitmapWidthChanged;
        _navigation.LevelChanged += OnLevelChanged;
        _navigation.IncludeSubfoldersChanged += OnIncludeSubfoldersChanged;
        _activation.Declined += OnLocationOpenDeclined;
        _preview.Failed += _reports.PreviewFailed;
        _visibilityCallback = RegisterPropertyChangedCallback(VisibilityProperty, OnVisibilityChanged);
    }

    /// <summary>Changes the retained gallery's scope without scanning the source again.</summary>
    /// <param name="variant">Models for the 3D files view, null for the ordinary Files view.</param>
    internal void SelectVariant(string? variant)
    {
        if (_disposed)
        {
            return;
        }

        var modelsOnly = variant == "Models";
        if (modelsOnly && !BrowseTypeChoices.IsModelContainer(_browser.Level) && _focused is { IsFolder: false } node &&
            (node.Media & FilesThumbnailLanes.Models) == 0 && _navigation.Current is { } level)
        {
            _ = ShowLevelPreviewAsync(level);
        }
        _browser.SelectModels(modelsOnly);
    }

    /// <summary>Keeps the window's status for this pane: the first for settings, the newest for the source.</summary>
    /// <param name="status">The pane's status service.</param>
    internal void ConfigureStatus(ScopedWindowWorkflowServices status)
    {
        _reports.Configure(status);
        _viewer.ConfigureStatus(status);
        FilesExtraction.ConfigureStatus(status);
    }

    /// <summary>Shares the window's thumbnail cache with the model lane and the Filters flyout.</summary>
    /// <param name="cache">The window's cache.</param>
    internal void ConfigureThumbnailCache(ApplicationThumbnailCache cache) => _thumbnailCache = cache;

    /// <summary>The 3D preview, its tab and its page; MainWindow gives it the window's graphics and retires them through it.</summary>
    internal FilesViewer Viewer => _viewer;

    internal void ConfigureLevelNavigation(Func<BrowserSnapshot, AssetReference, Task> openLevel) => _openLevel = openLevel;

    /// <summary>Shows the exact file referenced by another view of this source.</summary>
    internal async Task<bool> ShowAssetAsync(BrowserSnapshot snapshot, AssetReference target)
    {
        if (_disposed || _tree is not { } tree || !ReferenceEquals(tree.Snapshot, snapshot) ||
            tree.Find(target.Path) is not { Parent: { } parent } node)
        {
            return false;
        }

        var reference = node.Origin switch
        {
            SourceEntryOrigin loose => loose.Reference,
            ArchiveEntryOrigin archived when snapshot.Source is ExploreArchiveSource archive &&
                                             ReferenceEquals(archive.BorrowFileSystem(), archived.FileSystem) =>
                RootArchiveReference(archive, archived),
            _ => null
        };
        if (reference != target)
        {
            return false;
        }

        await _treeColumn.FocusFileAsync(parent, node);
        return ReferenceEquals(_tree, tree);
    }

    private void SetFocused(BrowseNode? node)
    {
        _focused = node;
        FilesOpenInMaps.Visibility = CurrentLevelAsset() is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private AssetReference? CurrentLevelAsset() =>
        !_disposed && _tree is { Snapshot.Source: FolderAssetSource } tree &&
        !tree.Snapshot.CancellationToken.IsCancellationRequested &&
        _focused is { LevelName: not null, Origin: SourceEntryOrigin source }
            ? source.Reference : null;

    private async void FilesOpenInMaps_Click(object sender, RoutedEventArgs args)
    {
        if (_openLevel is { } open && _tree is { } tree && CurrentLevelAsset() is { } asset)
        {
            await open(tree.Snapshot, asset);
        }
    }

    private static AssetReference RootArchiveReference(ExploreArchiveSource source, ArchiveEntryOrigin node)
    {
        var index = source.BorrowEntryIndex(node.FileSystem);
        return index.GetReference(index.GetOrdinal(node.Entry));
    }

    /// <summary>The video player surface; MainWindow gives it the window's codecs.</summary>
    internal FilesVideoSurface Video => FilesVideo;

    /// <summary>The sound player surface; MainWindow gives it the window's codecs.</summary>
    internal FilesAudioSurface Audio => FilesAudio;

    /// <summary>
    ///     Connects the window's language and restores the saved pane widths, collapsed panes, view mode and Include
    ///     subfolders choice.
    /// </summary>
    /// <param name="localization">The window's language owner.</param>
    /// <returns>Completion after the settings are read.</returns>
    internal async Task InitializeBrowserAsync(LocalizationController localization)
    {
        ArgumentNullException.ThrowIfNull(localization);
        if (_disposed || _localization is not null)
        {
            return;
        }

        _localization = localization;
        // Files.Layout, Files.TreePanel, Files.PreviewPanel, Files.PreviewRail; widths under Browser.Files.*.
        FilesLayout.Initialize(localization, FilesViewSettings.OpenStore(), "Files");
        _treeColumn.Initialize(localization);
        FilesLocation.Initialize(localization);
        FilesLocation.AcceleratorScope = FilesLayout;
        localization.Bind(_results.SelectFolder, ContentControl.ContentProperty, "Browser.SelectFolderContents");
        localization.Bind(_results.SelectFolder, ToolTipService.ToolTipProperty, "Browser.SelectFolderContentsHelp");
        localization.Bind(_results.SelectFolder, AutomationProperties.HelpTextProperty, "Browser.SelectFolderContentsHelp");
        localization.Bind(_results.Recursive, ContentControl.ContentProperty, "Files.Recursive");
        localization.Bind(_results.Recursive, AutomationProperties.NameProperty, "Browser.IncludeSubfolders");
        localization.Bind(_results.Recursive, ToolTipService.ToolTipProperty, "Browser.IncludeSubfoldersHelp");
        localization.Bind(_results.SelectVisible, ContentControl.ContentProperty, "Files.SelectVisible");
        _preview.Initialize(localization);
        FilesImage.Initialize(localization);
        _viewer.Initialize(localization);
        if (_thumbnailCache is { } cache)
        {
            _cacheControl.Initialize(cache, localization, "Files.ThumbnailCache.Clear");
        }

        var include = await _browser.InitializeAsync(localization);
        if (_disposed)
        {
            return;
        }

        _navigation.IncludeSubfolders = include;
        if (_tree is { } tree && _navigation.Current is { } level)
        {
            // A source listed before the setting was read is listed again, once, with the saved choice.
            await _browser.ShowLevelAsync(tree, level, null, !ReferenceEquals(level, _browser.Level));
        }
    }

    /// <summary>Path-only dispatch is not used: Files reads the window's leased source.</summary>
    /// <param name="path">The folder path.</param>
    /// <returns>A completed task.</returns>
    internal Task LoadExploreFolderAsync(string path) => LoadExploreFolderAsync(path, null);

    /// <summary>Lists the window's current folder source.</summary>
    /// <param name="path">The folder path, also the source's name.</param>
    /// <param name="snapshot">The window's leased source generation.</param>
    /// <returns>Completion after the root level is shown.</returns>
    internal Task LoadExploreFolderAsync(string path, BrowserSnapshot? snapshot) => LoadAsync(path, snapshot, false);

    /// <summary>Path-only dispatch is not used: Files reads the window's leased source.</summary>
    /// <param name="path">The archive path.</param>
    /// <returns>A completed task.</returns>
    internal Task LoadExploreArchiveAsync(string path) => LoadExploreArchiveAsync(path, null);

    /// <summary>Lists the window's current archive source, or the single file opened as the source.</summary>
    /// <param name="path">The archive path.</param>
    /// <param name="snapshot">The window's leased source generation.</param>
    /// <returns>Completion after the root level is shown.</returns>
    internal Task LoadExploreArchiveAsync(string path, BrowserSnapshot? snapshot) => LoadAsync(path, snapshot, true);

    /// <summary>Stops listing and previewing the old source before Explore replaces it.</summary>
    /// <returns>Completion after the preview's reader is retired; concurrent calls share one reset.</returns>
    internal Task ResetExploreAsync()
    {
        if (_reset is { IsCompleted: false } running)
        {
            return running;
        }

        _reset = ResetCoreAsync();
        return _reset;
    }

    /// <summary>Retires the view: listing, preview, browser and navigation, in that order.</summary>
    /// <returns>The same task on every call.</returns>
    public ValueTask DisposeAsync() => new(_disposal ??= DisposeCoreAsync());

    /// <summary>Lists a source on a worker, then shows its root; a raw file source selects its one entry.</summary>
    /// <param name="path">The opened folder, archive or file.</param>
    /// <param name="snapshot">The source generation.</param>
    /// <param name="archive">Whether the source is an archive or single file.</param>
    /// <returns>Completion after the root is shown, or after a newer source replaced this one.</returns>
    private async Task LoadAsync(string path, BrowserSnapshot? snapshot, bool archive)
    {
        if (_disposed || snapshot is null)
        {
            return;
        }

        await ResetExploreAsync();
        if (_disposed || snapshot.CancellationToken.IsCancellationRequested)
        {
            return;
        }

        var revision = ++_revision;
        var load = new CancellationTokenSource();
        _load = load;
        _browser.ShowNote(DocumentText.Resource("Files.Status.Listing", snapshot.Source.DisplayName));
        BrowseTree tree;
        try
        {
            tree = archive
                ? await BrowseTree.LoadArchiveAsync(snapshot, _classifier, load.Token)
                : await BrowseTree.LoadFolderAsync(snapshot, _classifier, load.Token);
        }
        catch (Exception error) when (error is OperationCanceledException ||
                                      snapshot.CancellationToken.IsCancellationRequested || revision != _revision)
        {
            return;
        }
        catch (Exception error)
        {
            // The note said "Listing..."; it now says why nothing is listed.
            _browser.ShowNote(DocumentText.Resource("Files.Status.ListFailed", snapshot.Source.DisplayName, error.Message));
            _reports.Report("Files.Status.ListFailed", snapshot.Source.DisplayName, error.Message);
            return;
        }
        finally
        {
            if (ReferenceEquals(_load, load))
            {
                _load = null;
            }

            load.Dispose();
        }

        if (_disposed || revision != _revision)
        {
            await tree.DisposeAsync();
            return;
        }

        _tree = tree;
        FilesExtraction.ShowSource();
        _navigation.Attach(tree);
        _treeColumn.Bind(tree, archive, _checks.Attach(tree));
        _thumbnails.Attach(tree);
        var root = tree.Root;
        var single = archive && root.Children.Count == 1 && !root.Children[0].IsFolder ? root.Children[0] : null;
        await ShowLevelAsync(root, single);
    }

    /// <summary>
    ///     Shows the level navigation shows: its rows, and the level placeholder unless a row is selected; the tree
    ///     selects the level, or that row. The rows are listed at once, in navigation order, while the preview may still
    ///     wait for a page being read.
    /// </summary>
    /// <param name="level">The level; a level navigation has already left is not shown.</param>
    /// <param name="select">A row to select, or null.</param>
    /// <returns>Completion after the rows and the placeholder are shown.</returns>
    private async Task ShowLevelAsync(BrowseNode level, BrowseNode? select)
    {
        if (_disposed || _tree is not { } tree || !ReferenceEquals(_navigation.Current, level))
        {
            return;
        }

        // The old row's preview is stale; selecting the row (or missing it) replaces it.
        SetFocused(null);
        _results.SelectFolder.IsEnabled = true;
        _treeColumn.Show(level, select);
        ShowLocationShortcuts(level);
        var placeholder = select is null ? _preview.ShowLevelAsync(level, tree) : Task.CompletedTask;
        await Task.WhenAll(_browser.ShowLevelAsync(tree, level, select, true), placeholder);
    }

    /// <summary>Cancels the listing, forgets the tree and retires the preview's reader and the tile pictures' readers.</summary>
    /// <returns>Completion; collected failures are rethrown together.</returns>
    private async Task ResetCoreAsync()
    {
        _revision++;
        CancelLoad();
        var tree = _tree;
        _tree = null;
        SetFocused(null);
        _results.SelectFolder.IsEnabled = false;
        _navigation.Detach();
        ShowLocationShortcuts(null);
        _treeColumn.Unbind();
        _checks.Detach();
        var cleanup = new FilesCleanup();
        await cleanup.RunAsync(_treeColumn.WaitForMemberListingsAsync);
        // A running export keeps its leases, so the tree retires after it.
        await cleanup.RunAsync(FilesExtraction.ResetAsync);
        cleanup.Run(_browser.Clear);
        await cleanup.RunAsync(_preview.ClearAsync);
        // Pictures release their leases before the tree retires its scopes, and the model rows their loose files.
        await cleanup.RunAsync(_thumbnails.DetachAsync);
        await cleanup.RunAsync(() => _viewer.ReleaseSourceAsync().AsTask());
        if (tree is not null)
        {
            await cleanup.RunAsync(() => tree.DisposeAsync().AsTask());
        }

        cleanup.ThrowIfFailed("Files could not release the previous source.");
    }

    /// <summary>Cancels a listing in progress; its own call disposes it.</summary>
    private void CancelLoad()
    {
        var load = _load;
        _load = null;
        load?.Cancel();
    }

    /// <summary>Previews the selected row and selects it in the tree, silently.</summary>
    /// <param name="sender">The browser.</param>
    /// <param name="node">The selected node.</param>
    private void OnFocusChanged(object? sender, BrowseNode node)
    {
        if (!_disposed && _tree is { } tree)
        {
            SetFocused(node);
            _treeColumn.Mirror(node);
            _ = node.IsFolder ? _preview.ShowLevelAsync(node, tree) : _preview.ShowAsync(node, tree);
        }
    }

    /// <summary>
    ///     Previews the level the gallery already lists, as the tree's pick of that level asks. The gallery's selected
    ///     row is let go without a preview, so a click on it previews it again.
    /// </summary>
    /// <param name="level">The level listed.</param>
    /// <returns>Completion after the placeholder is shown.</returns>
    private Task ShowLevelPreviewAsync(BrowseNode level)
    {
        if (_disposed || _tree is not { } tree)
        {
            return Task.CompletedTask;
        }

        FilesGallery.ClearPreviewFocus();
        SetFocused(null);
        return _preview.ShowLevelAsync(level, tree);
    }

    /// <summary>A double-click, double-tap or Enter on a gallery row: enters, opens or lists it (<see cref="FilesActivation" />).</summary>
    /// <param name="sender">The browser.</param>
    /// <param name="node">The activated node.</param>
    private void OnActivated(object? sender, BrowseNode node) => _ = _activation.ActivateAsync(node, null);

    /// <summary>
    ///     Cancels the archive opens, the gallery's and the tree's, when Files is no longer shown; each archive can be
    ///     opened again.
    /// </summary>
    /// <param name="sender">This view.</param>
    /// <param name="property">The Visibility property.</param>
    private void OnVisibilityChanged(DependencyObject sender, DependencyProperty property)
    {
        if (Visibility != Visibility.Visible)
        {
            _results.Filter.Flyout?.Hide();
            _navigation.CancelOpen();
            _treeColumn.CancelOpenings();
        }
        else
        {
            _treeColumn.ListCurrentMembers();
        }
    }

    /// <summary>Shows the level entered or returned to and highlights the previous location in the tree.</summary>
    /// <param name="sender">The navigation.</param>
    /// <param name="change">The new level and the row to select.</param>
    private async void OnLevelChanged(object? sender, FilesLevelChange change)
    {
        try
        {
            await ShowLevelAsync(change.Level, change.Select);
        }
        catch (Exception error)
        {
            _reports.Report("Files.Status.PreviewFailed", error.Message);
        }
    }

    private void ShowLocationShortcuts(BrowseNode? level)
    {
        var locations = level?.Children.Where(static node => node.IsEnterable && BrowseNavigation.CanEnter(node)).ToArray() ?? [];
        _results.Shortcuts.Show(locations, static node => node.DisplayName, OpenLocationShortcut,
            automationIdPrefix: "Browser.LocationChip",
            isContainer: static node => node.Kind != BrowseNodeKind.Folder);
    }

    private void OpenLocationShortcut(BrowseNode node)
    {
        if (!_disposed && _navigation.Current is { } level && ReferenceEquals(node.Parent, level))
        {
            _ = _activation.ActivateAsync(node, null);
        }
    }

    private void OnLocationOpenDeclined(object? sender, BrowseNode node)
    {
        if (_navigation.Current is { } level && ReferenceEquals(node.Parent, level))
        {
            ShowLocationShortcuts(level);
        }
    }

    private void OnSelectFolderContents(object sender, RoutedEventArgs args)
    {
        if (_checks.Current is { } current && _navigation.Current is { } level)
        {
            current.Checks.Set(level, true);
        }
    }

    /// <summary>
    ///     Lists the level navigation shows again with the person's Include subfolders choice, and saves it. A selected
    ///     row the new listing leaves out gives way to the level's placeholder.
    /// </summary>
    /// <param name="sender">The navigation.</param>
    /// <param name="args">Unused.</param>
    private async void OnIncludeSubfoldersChanged(object? sender, EventArgs args)
    {
        try
        {
            var include = _navigation.IncludeSubfolders;
            var level = _navigation.Current;
            await _browser.SetIncludeSubfoldersAsync(include, level);
            if (!_disposed && _tree is { } tree && level is not null &&
                ReferenceEquals(_navigation.Current, level) && _focused is { } focused &&
                !FilesListing.IsListed(level, focused, include))
            {
                SetFocused(null);
                await _preview.ShowLevelAsync(level, tree);
            }
        }
        catch (Exception error)
        {
            _reports.Report("Files.Status.PreviewFailed", error.Message);
        }
    }

    /// <summary>
    ///     A row to select is not shown, for example one the type filter hides: a file picked in the tree is previewed
    ///     all the same; after Up the level's placeholder is shown, unless the person selected a row meanwhile.
    /// </summary>
    /// <param name="sender">The browser.</param>
    /// <param name="node">The row that was not selected.</param>
    private void OnSelectionMissed(object? sender, BrowseNode node)
    {
        if (_disposed || _tree is not { } tree)
        {
            return;
        }

        if (ReferenceEquals(node, _treeColumn.PickedFile))
        {
            SetFocused(node);
            _ = node.IsFolder ? _preview.ShowLevelAsync(node, tree) : _preview.ShowAsync(node, tree);
        }
        else if (_focused is null && _navigation.Current is { } level)
        {
            _ = _preview.ShowLevelAsync(level, tree);
        }
    }

    /// <summary>Shows a realized list row's check (<see cref="FilesGalleryChecks.InitializeCheck" />).</summary>
    /// <param name="sender">The row's check box.</param>
    /// <param name="args">Unused.</param>
    private void FilesCheck_Loaded(object sender, RoutedEventArgs args) => _checks.InitializeCheck(sender);

    /// <summary>Commits a click on a list row's check (<see cref="FilesGalleryChecks.ApplyCheck" />).</summary>
    /// <param name="sender">The row's check box.</param>
    /// <param name="args">Unused.</param>
    private void FilesCheck_Click(object sender, RoutedEventArgs args) => _checks.ApplyCheck(sender);

    /// <summary>Draws a bitmap's tile again at its new width; failures reach the thumbnails' Failed event.</summary>
    /// <param name="sender">The picture surface.</param>
    /// <param name="node">The bitmap's node.</param>
    private void OnBitmapWidthChanged(object? sender, BrowseNode node) =>
        _ = _disposed ? Task.CompletedTask : _thumbnails.RefreshAsync(node);

    private void OnVabRateChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_focused is { } node)
        {
            _preview.Reroute(node);
        }
    }

    /// <summary>
    ///     Retires the listing, preview, browser, pictures, tree, navigation and layout; collected failures are rethrown
    ///     together.
    /// </summary>
    /// <returns>Completion after every collaborator was visited.</returns>
    private async Task DisposeCoreAsync()
    {
        var cleanup = new FilesCleanup();
        // Cancels a running export first, so its leases do not hold the tree's retirement.
        var extraction = FilesExtraction.DisposeAsync();
        await cleanup.RunAsync(ResetExploreAsync);
        await cleanup.RunAsync(() => extraction.AsTask());
        _disposed = true;
        _reports.Stop();
        _browser.FocusChanged -= OnFocusChanged;
        _browser.Activated -= OnActivated;
        _browser.Failed -= _reports.SettingsFailed;
        _browser.OrderFailed -= _reports.OrderFailed;
        _browser.SelectionMissed -= OnSelectionMissed;
        _thumbnails.Failed -= _reports.ThumbnailsFailed;
        _treeColumn.Failed -= _reports.PreviewFailed;
        FilesLayout.SettingsFailed -= _reports.SettingsFailed;
        FilesImage.BitmapWidthChanged -= OnBitmapWidthChanged;
        FilesAudio.VabRateChanged -= OnVabRateChanged;
        _navigation.LevelChanged -= OnLevelChanged;
        _navigation.IncludeSubfoldersChanged -= OnIncludeSubfoldersChanged;
        _activation.Declined -= OnLocationOpenDeclined;
        _results.SelectFolder.Click -= OnSelectFolderContents;
        _activation.Stop();
        _preview.Failed -= _reports.PreviewFailed;
        UnregisterPropertyChangedCallback(VisibilityProperty, _visibilityCallback);
        await cleanup.RunAsync(() => _preview.DisposeAsync().AsTask());
        cleanup.Run(FilesImage.Dispose);
        await cleanup.RunAsync(() => FilesVideo.DisposeAsync().AsTask());
        await cleanup.RunAsync(() => FilesAudio.DisposeAsync().AsTask());
        await cleanup.RunAsync(() => _cacheControl.DisposeAsync().AsTask());
        await cleanup.RunAsync(() => _browser.DisposeAsync().AsTask());
        await cleanup.RunAsync(() => _thumbnails.DisposeAsync().AsTask());
        await cleanup.RunAsync(() => _viewer.DisposeAsync().AsTask());
        cleanup.Run(() =>
        {
            _treeColumn.Dispose();
            _checks.Dispose();
            _navigation.Dispose();
        });
        // Writes the last pane width or collapsed pane before the layout retires.
        await cleanup.RunAsync(() => FilesLayout.DisposeAsync().AsTask());
        cleanup.ThrowIfFailed("The Files view could not be retired.");
    }
}
