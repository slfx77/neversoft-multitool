using Slfx77.Multitool.WinUI.Direct3D12;
using Slfx77.Multitool.WinUI.Workflows;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Concurrency;
using Slfx77.Multitool.Core.Inspection;
using Slfx77.Multitool.Core.Maps;
using Slfx77.Multitool.Core.Lifetime;
using System.Runtime.ExceptionServices;
using Slfx77.Multitool.Core.Settings;
using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Layout;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Workspaces;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Rendering;
using NeversoftMultitool.Core.Rendering.Level2d;

namespace NeversoftMultitool;

/// <summary>
///     World-scale content — level geometry, object banks and worldzones — split
///     out of Meshes &amp; Characters.
/// </summary>
/// <remarks>
///     Levels want a different tool than characters do: a first-person camera, the
///     level's own display layers, and an export that reproduces a view rather than
///     a turntable. They shared a tab with an Animations pane and a skeleton picker
///     that never applied to them.
///     <para>
///         Scanning is shared through <see cref="MeshTabScanSession" /> — the tabs
///         render complementary slices of one scan, so a level can never appear in
///         both lists bound to the same mutable row.
///     </para>
/// </remarks>
public sealed partial class LevelsTab : UserControl, IDisposable, IAsyncDisposable
{
    private const MeshScanSlice Slice = MeshScanSlice.Levels;

    private readonly MeshConverterTabBatchRunner _batchRunner;
    private readonly MeshBrowserPresentation _browser;
    private readonly HashSet<Task> _browserTasks = [];
    private readonly ObservableCollection<MeshFileEntry> _items = [];
    private readonly MeshConverterTabOperationCoordinator _operationCoordinator;
    private readonly MeshExportWorkflow _exportWorkflow;
    private ScopedWindowWorkflowServices? _status;
    private ScopedWindowWorkflowServices? _paneStatus;
    private IExploreSourceActions? _sourceActions;
    private Action<string, BrowserSnapshot>? _navigateSource;
    private bool _previewArchive;
    private ScopedWindowWorkflowServices? _exportStatus;
    private readonly List<Exception> _nonRetryableDisposalFailures = [];
    private MeshTabScanSession? _scan;

    private readonly Dictionary<string, bool> _visibilityOverrides = new(StringComparer.Ordinal);

    /// <summary>Set while the code is driving the pickers, so their handlers stand down.</summary>
    private bool _applyingViewMode;
    private TextBlock? _levelTitle;

    // The Maps page's own parts, as the Control Gallery's Levels page draws them.
    private readonly LevelListHeader _listHeader = new();
    private readonly TextBlock _listCount = PanelRow.Note(string.Empty);
    private readonly Button _selectVisible = new();
    private readonly Button _clearChecks = new();
    private readonly TextBlock _levelStatus = new();
    private readonly Border _sceneCamera = new() { Visibility = Visibility.Collapsed };
    private readonly Border _scenePicture = new() { Visibility = Visibility.Collapsed };
    private FrameworkElement? _webCamera;
    private ModelViewerMapCommands? _webCommands;
    private long? _webCameraToken;
    private MapStage? _stage;
    private Slfx77.Multitool.Core.Localization.DisplayLanguage? _hintLanguage;
    private readonly StackPanel _sourceFiles = new();
    private Grid? _worldzoneLightingField;
    private PanelSection? _worldSettingsSection;
    private PanelSection? _texturesSection;
    private PanelSection? _sourceSection;
    private MeshFileEntry? _statusEntry;

    private long _browserGeneration;
    private long _previewGeneration;
    private bool _resettingBrowser;

    /// <summary>The 2D source for the selected level, or null when it has no picture.</summary>
    private ILevel2DSource? _level2D;

    private readonly LatestOnlyJob _mapPreparation = new(1);
    private readonly Lock _mapRenderGate = new();
    private readonly RetainedAsyncDisposal _retiringMapLeases = new();
    private readonly List<IAsyncDisposable> _pendingMapLeaseAttempts = [];
    private readonly Dictionary<(ILevel2DRegionSource Source, Level2DLayer Layer), RegionalMapRasterTileSource> _mapTileSources = [];
    private readonly RetainedAsyncDisposal _retiringMapTileSources = new();
    private readonly List<IAsyncDisposable> _pendingMapTileAttempts = [];
    private Task? _mapClearTask;
    private readonly Dictionary<Level2DLayer, (MapPoint Center, double Scale)> _mapViews = [];
    private MediaInputLease? _mapLease;
    private MeshFileEntry? _mapEntry;
    private BrowserSnapshot? _mapSnapshot;
    private InspectionDomain? _mapDomain;
    private string? _mapOccurrence;
    private long _mapGeneration;
    private long _mapRenderGeneration;
    private Exception? _mapDisposalFailure;
    private PgSceneCamera? _mapCamera;
    private long _mapCameraFlyoutGeneration;
    private readonly LevelMapPlayback _mapPlayback = new();
    private long _mapAnimationFlyoutGeneration;
    private int? _mapAnimationMilliseconds;
    private byte[]? _mapAnimationPixels;
    private bool _mapLoadInFlight;

    private Level2DLayer _level2DLayer = Level2DLayer.Art;
    private bool _disposed;
    private bool _preferredCompactInspector;
    private MapWorkspace? _map;
    private Task? _disposeTask;
    private Exception? _scanDisposalFailure;
    private Exception? _previewDisposalFailure;
    private Exception? _browserDisposalFailure;
    private MeshConverterTabPreview? _preview;
    private readonly long _previewVisibilityToken;
    private BrowserSnapshot? _previewSnapshot;
    private Func<BrowserSnapshot, AssetReference, Task>? _openAsset;

    /// <summary>The window-owned localization controller used by retained export choices.</summary>
    private LocalizationController? _localization;

    /// <summary>Set while the projection change is refilling the direction picker.</summary>
    private bool _refillingDirections;


    /// <summary>The user's explicit choice, once made; null means "use the level's default".</summary>
    private bool? _userChoseTwoDimensional;

    private MeshFileEntry? _visibilityEntry;

    /// <summary>Creates retained level tools and routes export failures through the admitted workflow status owner.</summary>
    public LevelsTab()
    {
        InitializeComponent();
        MapViewer.VisibilityChanged += MapVisibilityChanged;
        MapViewer.AddHandler(PointerPressedEvent, new PointerEventHandler(MapPreview_PointerPressed), true);
        Loaded += (_, _) => UpdateMapAnimationPlayButton();
        Unloaded += (_, _) => StopMapAnimation();
        _previewVisibilityToken = RegisterPropertyChangedCallback(VisibilityProperty,
            static (owner, _) =>
            {
                var levels = (LevelsTab)owner;
                levels.UpdatePreviewActivity();
                levels.OpenFirstLevelWhenShown();
            });
        _browser = new MeshBrowserPresentation(LevelsGallery, _listHeader, LevelsCacheActions,
            FilesTableHost, "Levels", ReportBrowserFailure)
        {
            TitlesByLevelName = true
        };
        _browser.PreviewRequested += Browser_PreviewRequested;
        _browser.ChecksChanged += Browser_ChecksChanged;
        // The gallery's list: the search and the view tabs over the shared table, its pictures inset like its rows.
        Grid.SetRow(_listHeader.View, 0);
        LevelsListPart.Children.Add(_listHeader.View);
        LevelsGallery.UseExploreTiles(inset: WorkspaceMetrics.Inset);
        LevelsGallery.RevealUncheckedCheckForSelection = false;
        LevelsGallery.ViewModeChanged += LevelsGallery_ViewModeChanged;

        _operationCoordinator = new MeshConverterTabOperationCoordinator(
            ConversionProgress, ConversionStatusText, ConvertButton, CancelButton, () => ExportStatus);
        _exportWorkflow = new MeshExportWorkflow(
            AcquireExportSourceLease,
            UpdateUiState, error => ExportStatus.SetStatusResource("Status.MeshExportFailed", error.Message),
            _operationCoordinator.Dispose);
        _batchRunner = new MeshConverterTabBatchRunner(_operationCoordinator, DispatcherQueue,
            _exportWorkflow.CaptureInputFailure);


        // Selected here rather than in XAML so SelectionChanged can't fire
        // mid-InitializeComponent against not-yet-created elements.
        _applyingViewMode = true;
        ViewModeSelector.SelectedItem = View3DItem;
        _applyingViewMode = false;
        InitialiseProjectionPickers();
    }

    private MeshConverterTabPreview Preview => _preview!;

    /// <summary>Gets the immutable scope supplied for new source-dependent actions.</summary>
    private ScopedWindowWorkflowServices Status => _status ??
        throw new InvalidOperationException("Workflow status has not been configured.");

    /// <summary>Gets the scope retained when the existing export owner admitted its current action.</summary>
    private ScopedWindowWorkflowServices ExportStatus => _exportStatus ?? Status;

    /// <summary>Hosts the window's retained dependency options beside level export without replacing pane state.</summary>
    /// <param name="content">The native workflow options, supplied once and retained across navigation and language changes.</param>
    /// <exception cref="ArgumentNullException">The options content is null.</exception>
    /// <exception cref="ObjectDisposedException">The pane has begun retirement.</exception>
    /// <exception cref="InvalidOperationException">Different options are already configured for this pane.</exception>
    internal void ConfigureDependencyOptions(FrameworkElement content)
    {
        ArgumentNullException.ThrowIfNull(content);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (WorkflowDependenciesHost.Content is not null && !ReferenceEquals(WorkflowDependenciesHost.Content, content))
        {
            throw new InvalidOperationException("The level pane cannot replace its retained dependency options.");
        }
        WorkflowDependenciesHost.Content ??= content;
    }

    /// <summary>Supplies status authority for future requests without replacing native or localization owners.</summary>
    /// <param name="status">The immutable pane or source scope provided by the owning workspace.</param>
    /// <exception cref="ArgumentNullException">The supplied scope is null.</exception>
    /// <exception cref="ObjectDisposedException">The pane has started retirement.</exception>
    internal void ConfigureStatus(ScopedWindowWorkflowServices status)
    {
        ArgumentNullException.ThrowIfNull(status);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _status = status.WithStatusAuthority(() => !_disposed, CancellationToken.None);
        _paneStatus ??= _status;
        _preview?.ConfigureStatus(_status);
    }

    /// <summary>Borrows source-identified navigation from this pane's owning Explore workspace.</summary>
    /// <param name="navigate">The existing window projection; it owns no source or row selection.</param>
    /// <exception cref="ArgumentNullException">The callback is null.</exception>
    /// <exception cref="InvalidOperationException">Another workspace attempts to replace the captured navigation.</exception>
    internal void ConfigureNavigation(Action<string, BrowserSnapshot> navigate)
    {
        ArgumentNullException.ThrowIfNull(navigate);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_navigateSource is not null && _navigateSource != navigate)
        {
            throw new InvalidOperationException("The level pane cannot change its window navigation owner.");
        }
        _navigateSource = navigate;
    }

    /// <summary>Borrows the owning workspace's source commands without adding a source owner.</summary>
    /// <param name="sourceActions">The existing window workspace that admits complete source commands.</param>
    /// <exception cref="ArgumentNullException">The source command owner is null.</exception>
    /// <exception cref="ObjectDisposedException">The pane has begun retirement.</exception>
    /// <exception cref="InvalidOperationException">A different source command owner is already configured.</exception>
    internal void ConfigureSourceActions(IExploreSourceActions sourceActions)
    {
        ArgumentNullException.ThrowIfNull(sourceActions);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_sourceActions is not null && !ReferenceEquals(_sourceActions, sourceActions))
        {
            throw new InvalidOperationException("The levels pane cannot change its window source owner.");
        }
        _sourceActions = sourceActions;
    }

    /// <summary>Captures status at export admission before retaining input or opening a destination picker.</summary>
    /// <returns>The original source lease owned and drained by the existing export workflow.</returns>
    /// <exception cref="InvalidOperationException">Status or the source catalog has not been configured.</exception>
    private MediaInputLease AcquireExportSourceLease()
    {
        ScopedWindowWorkflowServices? admitted = null;
        admitted = (_paneStatus ?? throw new InvalidOperationException("Workflow status has not been configured."))
            .WithStatusAuthority(() => !_disposed && ReferenceEquals(_exportStatus, admitted), CancellationToken.None);
        _exportStatus = admitted;
        return _scan?.AcquireSourceLease() ?? throw new InvalidOperationException("No mesh scan is available for export.");
    }

    /// <summary>Injects Shared native world presentation without adding another browser or source owner.</summary>
    internal void ConfigureNativePreview(Direct3D12Graphics graphics, IWindowWorkflowServices window)
    {
        if (_preview is not null)
        {
            throw new InvalidOperationException("Level preview is already configured.");
        }
        _preview = new MeshConverterTabPreview(ModelViewer, NativeMapMeshHost, NativeLevelHost, NativeLevelSettings,
            graphics, window, () => _previewSnapshot, OriginalHardwareOptions, RevealPreviewSource, NativePsxAnimationHost);
        _preview.ConfigureStatus(Status);
        // No text about parts a drawn level leaves out (owner rule, December 15).
        _preview.ListsPartsNotDrawn = false;
        // Each view's controls help shows under the stage, not on the picture (design, December 21).
        _preview.ShowWorldControlsHelp = false;
        _preview.WorldControlsHelpChanged += NativeControlsHelp_Changed;
        _preview.PreviewChanged += OnPreviewChanged;
        UpdatePreviewActivity();
    }

    /// <summary>Borrows the same window snapshot even when Models already populated the shared catalog.</summary>
    /// <param name="snapshot">The actual source retained by the existing window session.</param>
    /// <param name="archive">Whether catalog status names the retained archive.</param>
    internal void BindPreviewSource(BrowserSnapshot? snapshot, bool archive)
    {
        _previewSnapshot = snapshot;
        _previewArchive = archive;
        UpdateAssetLink(_browser.SelectedEntry);
    }

    internal void ConfigureAssetNavigation(Func<BrowserSnapshot, AssetReference, Task> openAsset) => _openAsset = openAsset;

    internal bool ShowLevelAsset(BrowserSnapshot snapshot, AssetReference target)
    {
        if (_disposed || !ReferenceEquals(_previewSnapshot, snapshot) || snapshot.CancellationToken.IsCancellationRequested)
        {
            return false;
        }

        var matches = _items.Where(entry => SourceAsset(entry) == target).Take(2).ToArray();
        return matches.Length == 1 && _browser.SelectForPreview(matches[0]);
    }

    private AssetReference? SourceAsset(MeshFileEntry? entry)
    {
        if (entry is not { IsPsx: true, IsLevelContent: true, Source.FileSystemPath: { } path } ||
            _previewSnapshot is not { } snapshot)
        {
            return null;
        }

        return BrowseSourceFiles.ReferenceForPath(snapshot, entry.SourceLifetime?.Snapshot, path);
    }

    private void UpdateAssetLink(MeshFileEntry? entry)
    {
        // As in the gallery the link stays on the header; it opens only a level that Assets lists.
        LevelOpenInAssets.IsEnabled = SourceAsset(entry) is not null;
        _levelTitle?.Text = entry is null ? string.Empty : _browser.LevelLabelOf(entry) ?? entry.FileName;
        UpdateLevelStatus(entry);
    }

    /// <summary>Shows the open level's format and, once its picture is drawn, its triangle count under the stage.</summary>
    /// <param name="entry">The open level, or null.</param>
    private void UpdateLevelStatus(MeshFileEntry? entry)
    {
        if (!ReferenceEquals(_statusEntry, entry))
        {
            if (_statusEntry is not null)
            {
                _statusEntry.PropertyChanged -= StatusEntry_PropertyChanged;
            }
            _statusEntry = entry;
            if (entry is not null)
            {
                entry.PropertyChanged += StatusEntry_PropertyChanged;
            }
        }

        if (entry is { TriangleCount: > 0 })
        {
            Localization.Bind(_levelStatus, TextBlock.TextProperty, "Levels.Status", entry.FormatDisplay, entry.TriangleCount);
        }
        else
        {
            Localization.SetRaw(_levelStatus, TextBlock.TextProperty, entry?.FormatDisplay ?? string.Empty);
        }
    }

    private void StatusEntry_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(MeshFileEntry.TriangleCount) || _disposed)
        {
            return;
        }
        if (DispatcherQueue.HasThreadAccess)
        {
            UpdateLevelStatus(_statusEntry);
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => UpdateLevelStatus(_statusEntry));
        }
    }

    /// <summary>Opens the first listed level once the page shows and nothing is open, as every Explore list opens its first entry.</summary>
    /// <remarks>Waits for the page to show, so opening a source never loads a level nobody looks at.</remarks>
    private void OpenFirstLevelWhenShown()
    {
        if (_disposed || Visibility != Visibility.Visible || _browser.SelectedEntry is not null)
        {
            return;
        }
        if (_browser.FirstVisibleEntry is { } first)
        {
            _browser.SelectForPreview(first);
        }
    }

    private async void LevelOpenInAssets_Click(object sender, RoutedEventArgs args)
    {
        if (!_disposed && _openAsset is { } open && _previewSnapshot is { } snapshot &&
            SourceAsset(_browser.SelectedEntry) is { } asset)
        {
            await open(snapshot, asset);
        }
    }

    /// <summary>Reports whether the window can release its graphics after this pane's native work drains.</summary>
    internal bool NativeResourcesRetired => _preview?.NativeResourcesRetired != false;

    /// <summary>Reveals the selected source without changing export checks or reloading the viewport.</summary>
    private void RevealPreviewSource(MeshFileEntry entry)
    {
        if (_disposed || _previewSnapshot is null || _previewSnapshot.CancellationToken.IsCancellationRequested ||
            !ReferenceEquals(_browser.SelectedEntry, entry) || !_items.Any(item => ReferenceEquals(item, entry)))
        {
            return;
        }
        if (_map is not null)
        {
            _map.IsListOpen = true;
        }
        _browser.Reveal(entry);
    }

    /// <summary>Stops hidden native presentation while retaining the pane's source and camera.</summary>
    private void UpdatePreviewActivity()
    {
        var active = !_disposed && Visibility == Visibility.Visible;
        _preview?.SetPresentationActive(active && !ShowingTwoDimensional);
        MapViewer?.SetPresentationActive(active && ShowingTwoDimensional);
        if (!active || !ShowingTwoDimensional)
        {
            StopMapAnimation();
        }
    }

    /// <summary>Refreshes native visibility and export readiness after adoption or deferred fallback.</summary>
    private void OnPreviewChanged(object? sender, EventArgs args)
    {
        UpdatePreviewSurfaces();
        UpdateRenderButtons();
    }

    /// <summary>Shows only the selected retained surface and its applicable camera controls.</summary>
    private void UpdatePreviewSurfaces()
    {
        // Native adoption waits for a measured viewport even if the user switches back to the map.
        var threeD = !ShowingTwoDimensional;
        ThreeDimensionalSurface.Opacity = threeD ? 1 : 0;
        ThreeDimensionalSurface.IsEnabled = threeD;
        ThreeDimensionalSurface.IsHitTestVisible = threeD;
        var world = _preview?.IsWorldPreview == true;
        if (_preview?.IsAdoptingPresentation != true)
        {
            // The native mesh host also carries the message of a row that has no picture.
            var mesh = _preview?.IsNativeMeshPreview == true || _preview?.ShowsNativeMessage == true;
            ModelViewer.Visibility = world || mesh ? Visibility.Collapsed : Visibility.Visible;
            NativeMapMeshHost.Visibility = mesh ? Visibility.Visible : Visibility.Collapsed;
            NativeLevelHost.Visibility = world ? Visibility.Visible : Visibility.Collapsed;
        }
        NativeLevelSettings.Visibility = threeD && world ? Visibility.Visible : Visibility.Collapsed;
        var meshShown = threeD && NativeMapMeshHost.Visibility == Visibility.Visible;
        _worldSettingsSection?.Visibility = NativeLevelSettings.Visibility;
        _texturesSection?.Visibility = meshShown && !world ? Visibility.Visible : Visibility.Collapsed;
        UpdateCameraCommands();
        UpdatePreviewActivity();
    }

    /// <summary>
    ///     Shows the camera commands of the 3D view that draws the level on the stage, the native mesh view's or the
    ///     WebView viewer's, and the native view's wireframe toggle and Overlays menu at the row's end; the world viewer
    ///     keeps its own in Settings. The page's Back and Forward are the title bar's: neither view keeps camera moves.
    /// </summary>
    private void UpdateCameraCommands()
    {
        var threeD = !ShowingTwoDimensional;
        var mesh = threeD && NativeMapMeshHost.Visibility == Visibility.Visible;
        var web = threeD && ModelViewer.Visibility == Visibility.Visible;
        var native = mesh ? Visibility.Visible : Visibility.Collapsed;
        _sceneCamera.Visibility = native;
        _scenePicture.Visibility = native;
        _webCamera?.Visibility = web ? Visibility.Visible : Visibility.Collapsed;
        // How to move the camera of the view on the stage, said under the stage for every view.
        var world = threeD && NativeLevelHost.Visibility == Visibility.Visible;
        _stage?.Hint = web && _hintLanguage is { } language
            ? language.GetString(ModelViewer.ControlMode switch
            {
                "orbit" => "Levels.Hint.Orbit",
                "walk" => "Levels.Hint.Walk",
                _ => "Levels.Hint.Fly"
            })
            : mesh ? NativeMapMeshHost.ControlsHelpText
            : world ? _preview?.WorldControlsHelpText ?? string.Empty
            : string.Empty;
        UpdateStageCommands();
    }

    private void ModelViewer_ControlModeChanged(object? sender, EventArgs args) => UpdateCameraCommands();

    private void NativeControlsHelp_Changed(object? sender, EventArgs args)
    {
        if (!_disposed)
        {
            UpdateCameraCommands();
        }
    }

    private void HintLanguage_Changed(object? sender, EventArgs args)
    {
        if (!_disposed)
        {
            UpdateCameraCommands();
        }
    }

    /// <summary>Takes room for the stage's command row only while one of its commands shows.</summary>
    private void UpdateStageCommands()
    {
        if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(MapStateSelector) is not Panel row)
        {
            return;
        }

        var shown = row.Children.Any(static command => command.Visibility == Visibility.Visible) ||
            _scenePicture.Visibility == Visibility.Visible;
        row.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        // The row stands in a line with the commands at its end, whose margin goes with it.
        if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(row) is Grid line)
        {
            line.Visibility = row.Visibility;
        }
    }


    /// <summary>Borrows the window's bounded thumbnail cache for level artwork.</summary>
    /// <param name="cache">The application cache retained until browser retirement completes.</param>
    internal void ConfigureThumbnailCache(ApplicationThumbnailCache cache)
    {
        _browser.ConfigureThumbnailCache(cache);
    }

    /// <summary>Initializes shared panels and binds existing export choices without changing their selections.</summary>
    /// <param name="localization">The containing window's retained localization owner.</param>
    /// <returns>Completion after the saved browser mode has been restored.</returns>
    internal Task InitializeBrowserAsync(LocalizationController localization)
    {
        _map ??= CreateMapWorkspace(localization);
        _localization = localization;
        foreach (var item in ProjectionCombo.Items)
        {
            if (item is ComboBoxItem { Tag: LevelExportProjection projection } choice)
            {
                localization.BindChoice(choice, $"Levels.Render.Projection.{projection}");
            }
        }
        foreach (var item in DirectionCombo.Items)
        {
            if (item is ComboBoxItem { Tag: LevelExportView view } choice)
            {
                localization.BindChoice(choice, $"Levels.Render.Direction{view.StemSuffix}");
            }
        }
        return _browser.InitializeAsync(localization);
    }

    /// <summary>Refreshes export availability without replacing the selected preview.</summary>
    /// <param name="sender">The retained browser adapter.</param>
    /// <param name="args">The committed check notification.</param>
    private void Browser_ChecksChanged(object? sender, EventArgs args) => UpdateUiState();

    /// <summary>Reports observed browser failures through the existing window status and diagnostic trace.</summary>
    /// <param name="error">The original asynchronous browser failure.</param>
    private void ReportBrowserFailure(Exception error)
    {
        System.Diagnostics.Trace.TraceError("Level browser failed: {0}", error);
        _paneStatus?.SetStatusResource("MeshBrowser.Failed", error.Message);
    }

    private bool ShowingTwoDimensional =>
        ReferenceEquals(ViewModeSelector.SelectedItem, View2DItem);

    private LevelExportProjection SelectedProjection =>
        (ProjectionCombo.SelectedItem as ComboBoxItem)?.Tag is LevelExportProjection p
            ? p
            : LevelExportProjection.Isometric;

    private LevelExportView SelectedDirection =>
        (DirectionCombo.SelectedItem as ComboBoxItem)?.Tag is LevelExportView v
            ? v
            : LevelExportProjections.Directions(SelectedProjection)[0];

    /// <summary>Binds the catalog owned by this window before either pane loads a source.</summary>
    /// <param name="scan">The same scan owner supplied to Models and Levels.</param>
    internal void BindScanSession(MeshTabScanSession scan)
    {
        ArgumentNullException.ThrowIfNull(scan);
        if (_scan is not null)
        {
            _scan.Changed -= OnScanSessionChanged;
        }
        _scan = scan;
        _scan.Changed += OnScanSessionChanged;
        OnScanSessionChanged();
    }

    /// <summary>Clears stale browsing previews when the window publishes another source.</summary>
    internal async Task ResetExploreAsync()
    {
        _previewSnapshot = null;
        _resettingBrowser = true;
        _browserGeneration++;
        _previewGeneration++;
        List<Exception> failures = [];
        try
        {
            try { await ClearTwoDimensionalAsync(); }
            catch (Exception error) { failures.Add(error); }
            var browserDrain = _browser.ClearAsync();
            var previewDrain = _preview?.ClearAsync() ?? Task.CompletedTask;
            try { await browserDrain; }
            catch (Exception error) { failures.Add(error); }
            try { await previewDrain; }
            catch (Exception error) { failures.Add(error); }
            await DrainBrowserTasksAsync();
            if (_scan is not null)
            {
                try { await _scan.CancelAndDrainAsync(); }
                catch (Exception error) { failures.Add(error); }
            }
            _items.Clear();
            _visibilityEntry = null;
            _visibilityOverrides.Clear();
            UpdateAssetLink(null);
            PopulateVisibilityGroups(null);
            ConfigureTwoDimensionalMode(null);
            UpdateDisplaySettingsVisibility(null);
            UpdateUiState();
        }
        finally { _resettingBrowser = false; }
        if (failures.Count > 0)
        {
            throw new AggregateException("Level browser retirement failed.", failures);
        }
    }

    /// <summary>Starts observed asynchronous shutdown for legacy synchronous callers.</summary>
    public void Dispose() => _ = ObserveDisposalAsync();

    /// <summary>Reports asynchronous cleanup failures without blocking the UI context.</summary>
    private async Task ObserveDisposalAsync()
    {
        try { await DisposeAsync(); }
        catch (Exception error) { System.Diagnostics.Trace.TraceError("Mesh pane retirement failed: {0}", error); }
    }

    /// <summary>Closes preview admission before awaiting conversions and releasing the renderer.</summary>
    public ValueTask DisposeAsync()
    {
        if (_disposeTask is null)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposeTask = completion.Task;
            _disposed = true;
            UnregisterPropertyChangedCallback(VisibilityProperty, _previewVisibilityToken);
            if (_webCameraToken is { } webCameraToken)
            {
                ModelViewer.UnregisterPropertyChangedCallback(VisibilityProperty, webCameraToken);
            }
            ModelViewer.ControlModeChanged -= ModelViewer_ControlModeChanged;
            _webCommands?.Detach();
            NativeMapMeshHost.ControlsHelpChanged -= NativeControlsHelp_Changed;
            _hintLanguage?.Changed -= HintLanguage_Changed;
            if (_preview is not null)
            {
                _preview.PreviewChanged -= OnPreviewChanged;
                _preview.WorldControlsHelpChanged -= NativeControlsHelp_Changed;
            }
            _browserGeneration++;
            _previewGeneration++;
            _ = CompleteDisposalAsync(completion);
        }
        else if (_disposeTask.IsFaulted)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposeTask = completion.Task;
            _ = RetrySourceDisposalAsync(completion);
        }
        return new ValueTask(_disposeTask);
    }

    /// <summary>Retries failed input owners without repeating successful control teardown or hiding other failures.</summary>
    /// <param name="completion">The published retry marker, visible before cleanup callbacks can reenter.</param>
    private async Task RetrySourceDisposalAsync(TaskCompletionSource completion)
    {
        List<Exception> failures = [.. _nonRetryableDisposalFailures];
        try { await ClearTwoDimensionalAsync(); _mapDisposalFailure = null; }
        catch (Exception error) { _mapDisposalFailure = error; failures.Add(error); }
        if (_browserDisposalFailure is not null)
        {
            try { await _browser.DisposeAsync(); _browserDisposalFailure = null; }
            catch (Exception error) { _browserDisposalFailure = error; failures.Add(error); }
        }
        if (_scanDisposalFailure is not null)
        {
            try
            {
                await _scan!.CancelAndDrainAsync();
                _scanDisposalFailure = null;
            }
            catch (Exception error) { _scanDisposalFailure = error; failures.Add(error); }
        }
        try { await _exportWorkflow.DisposeAsync(); }
        catch (Exception error) { failures.Add(error); }
        if (_previewDisposalFailure is not null)
        {
            try
            {
                await _preview!.DisposeAsync();
                _previewDisposalFailure = null;
            }
            catch (Exception error) { _previewDisposalFailure = error; failures.Add(error); }
        }
        if (failures.Count > 0)
        {
            completion.TrySetException(new AggregateException("Mesh pane retirement failed.", failures));
        }
        else
        {
            completion.TrySetResult();
        }
    }

    /// <summary>Visits each preview owner even when cancellation or renderer cleanup fails.</summary>
    /// <param name="completion">The published pane shutdown marker.</param>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        List<Exception> failures = [];
        var exportDrain = _exportWorkflow.DisposeAsync();
        Exception? exportFailure = null;
        MapViewer.VisibilityChanged -= MapVisibilityChanged;
        try { await ClearTwoDimensionalAsync(); }
        catch (Exception error) { _mapDisposalFailure = error; }
        try { await _mapPreparation.DisposeAsync(); }
        catch (Exception error) { failures.Add(error); }
        try { MapViewer.Dispose(); }
        catch (Exception error) { failures.Add(error); }
        _browser.PreviewRequested -= Browser_PreviewRequested;
        _browser.ChecksChanged -= Browser_ChecksChanged;
        LevelsGallery.ViewModeChanged -= LevelsGallery_ViewModeChanged;
        if (_statusEntry is not null)
        {
            _statusEntry.PropertyChanged -= StatusEntry_PropertyChanged;
            _statusEntry = null;
        }
        if (_scan is not null)
        {
            _scan.Changed -= OnScanSessionChanged;
        }
        var previewDrain = Task.CompletedTask;
        try
        {
            if (_preview is not null)
            {
                var disposal = _preview.DisposeAsync();
                previewDrain = disposal.AsTask();
            }
        }
        catch (Exception error) { _previewDisposalFailure = error; }
        try { await _browser.DisposeAsync(); }
        catch (Exception error) { _browserDisposalFailure = error; }
        // The browser retires its toolbar; the page still owns the header it built, and a second retirement is a no-op.
        try { await _listHeader.DisposeAsync(); }
        catch (Exception error) { failures.Add(error); }
        await DrainBrowserTasksAsync();
        try
        {
            if (_scan is not null)
            {
                await _scan.CancelAndDrainAsync();
            }
        }
        catch (Exception error) { _scanDisposalFailure = error; }
        try { await exportDrain; }
        catch (Exception error) { exportFailure = error; }
        try { await previewDrain; }
        catch (Exception error) { _previewDisposalFailure = error; }
        try { _map?.Dispose(); }
        catch (Exception error) { failures.Add(error); }
        try { ModelViewer.Dispose(); }
        catch (Exception error) { failures.Add(error); }
        _nonRetryableDisposalFailures.AddRange(failures);
        if (_browserDisposalFailure is not null)
        {
            failures.Add(_browserDisposalFailure);
        }
        if (_scanDisposalFailure is not null)
        {
            failures.Add(_scanDisposalFailure);
        }
        if (_previewDisposalFailure is not null)
        {
            failures.Add(_previewDisposalFailure);
        }
        if (_mapDisposalFailure is not null)
        {
            failures.Add(_mapDisposalFailure);
        }
        if (exportFailure is not null)
        {
            failures.Add(exportFailure);
        }
        if (failures.Count == 0)
        {
            completion.TrySetResult();
        }
        else
        {
            completion.TrySetException(new AggregateException("Mesh pane retirement failed.", failures));
        }
    }

    // ---- Scanning ----

    /// <summary>Admits source selection through the owning workspace before opening the picker.</summary>
    private async void InputBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || _sourceActions is not { } commands || _paneStatus is not { } status)
        {
            return;
        }
        await commands.RunAsync(async () =>
        {
            if (_disposed)
            {
                return null;
            }
            var path = await status.PickFolderAsync();
            return _disposed || path is null ? null : new ExploreSourceRequest(path, false);
        });
    }

    /// <summary>Requires the exact Explore generation rather than reopening a path-only source.</summary>
    internal Task LoadExploreFolderAsync(string path) => LoadExploreFolderAsync(path, null);

    /// <summary>Loads the shared window catalog from its retained folder generation.</summary>
    internal Task LoadExploreFolderAsync(string path, BrowserSnapshot? snapshot) => LoadScanAsync(path, false, snapshot);

    /// <summary>Admits source selection through the owning workspace before opening the picker.</summary>
    private async void SelectArchive_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || _sourceActions is not { } commands || _paneStatus is not { } status)
        {
            return;
        }
        await commands.RunAsync(async () =>
        {
            if (_disposed)
            {
                return null;
            }
            var path = await status.PickFileAsync(
            [
                ".ps2", ".ps3", ".psp", ".xen", ".ngc", ".pak", ".wad", ".pre", ".prx", ".pkr", ".z64", ".gba", ".gbc",
                ".dat", ".nds", ".gob", ".dz", ".jar", ".0", ".zip", PspLevelFile.Suffix
            ]);
            return _disposed || path is null || Ps3ParkRows.IsOtherPs3File(path) || Xbox360ParkRows.IsOtherXenFile(path)
                ? null : new ExploreSourceRequest(path, true);
        });
    }

    /// <summary>Requires the exact Explore generation rather than reopening a path-only source.</summary>
    internal Task LoadExploreArchiveAsync(string path) => LoadExploreArchiveAsync(path, null);

    /// <summary>Loads the shared window catalog from its retained archive generation.</summary>
    internal Task LoadExploreArchiveAsync(string path, BrowserSnapshot? snapshot) => LoadScanAsync(path, true, snapshot);

    /// <summary>Delegates discovery and cancellation to the single window-owned scan coordinator.</summary>
    /// <param name="path">The original folder or archive path.</param>
    /// <param name="archive">Whether the source is an archive.</param>
    /// <param name="snapshot">The exact source retained through scanning.</param>
    private async Task LoadScanAsync(string path, bool archive, BrowserSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _previewSnapshot = snapshot;
        if (_disposed)
        {
            return;
        }
        var scan = _scan ?? throw new InvalidOperationException("The mesh scan session is not bound.");
        InputPathText.Text = path;
        var status = Status.WithStatusAuthority(() => !_disposed &&
            ReferenceEquals(_previewSnapshot, snapshot) && !snapshot.CancellationToken.IsCancellationRequested, CancellationToken.None);
        await scan.LoadAsync(path, archive, snapshot,
            () => ReportScanResult(status, archive ? Path.GetFileName(path) : null), status.SetStatusResource);
        if (!_disposed && !snapshot.CancellationToken.IsCancellationRequested)
        {
            UpdateUiState();
        }
    }

    /// <summary>Captures actual slice counts as a live resource message without retaining the scan owner.</summary>
    /// <param name="status">The existing request authority, including source and pane guards.</param>
    /// <param name="archiveName">The unchanged archive label, or null for a folder scan.</param>
    private void ReportScanResult(ScopedWindowWorkflowServices status, string? archiveName)
    {
        var models = _scan?.CountIn(MeshScanSlice.Models) ?? 0;
        var levels = _scan?.CountIn(MeshScanSlice.Levels) ?? 0;
        var key = levels switch
        {
            0 when models == 0 => "MeshBrowser.Scan.Empty",
            0 => "Levels.Scan.ModelsOnly",
            _ when models == 0 => "Levels.Scan.Found",
            _ => "Levels.Scan.Mixed"
        };
        status.SetStatusResource(archiveName is null ? key : key + ".Archive", models, levels, archiveName);
    }


    private void OnScanSessionChanged()
    {
        if (_disposed || _resettingBrowser)
        {
            return;
        }
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(OnScanSessionChanged);
            return;
        }

        if (_scan is null)
        {
            return;
        }
        var previousEntries = _items.ToArray();
        _scan.FillSlice(Slice, _items);
        var scan = _scan;
        var entries = _items.ToArray();
        if (scan.SourceSnapshot is { } snapshot && ReferenceEquals(_previewSnapshot, snapshot))
        {
            var status = Status.WithStatusAuthority(() => !_disposed &&
                ReferenceEquals(_scan, scan) && ReferenceEquals(scan.SourceSnapshot, snapshot), CancellationToken.None);
            ReportScanResult(status, _previewArchive ? Path.GetFileName(scan.SourcePath) : null);
        }
        if (InputPathText != null && _scan.SourcePath.Length > 0)
        {
            InputPathText.Text = _scan.SourcePath;
        }

        UpdateUiState();
        if (previousEntries.SequenceEqual(entries, ReferenceEqualityComparer.Instance))
        {
            return;
        }
        var generation = ++_browserGeneration;
        _previewGeneration++;
        StartBrowserTask(() => ReplaceBrowserItemsAsync(scan, entries, generation),
            () => !_disposed && !_resettingBrowser && generation == _browserGeneration && ReferenceEquals(_scan, scan));
    }

    /// <summary>Publishes only the current scan slice after prior thumbnail ownership has drained.</summary>
    /// <param name="scan">The captured window-owned scan session.</param>
    /// <param name="entries">The exact original rows for this publication.</param>
    /// <param name="generation">The pane's captured browser publication generation.</param>
    /// <returns>Completion after current browser and empty-selection preview updates.</returns>
    private async Task ReplaceBrowserItemsAsync(MeshTabScanSession scan, MeshFileEntry[] entries, long generation)
    {
        if (_disposed || _resettingBrowser || generation != _browserGeneration || !ReferenceEquals(_scan, scan))
        {
            return;
        }
        await _browser.ReplaceItemsAsync(entries);
        if (_disposed || _resettingBrowser || generation != _browserGeneration || !ReferenceEquals(_scan, scan))
        {
            return;
        }
        if (_browser.SelectedEntry is null)
        {
            await PreviewSelectionAsync(null, ++_previewGeneration);
        }
        if (!_disposed && generation == _browserGeneration)
        {
            UpdateUiState();
            OpenFirstLevelWhenShown();
        }
    }

    /// <summary>Publishes complete callback work before browser or preview events can reenter the pane.</summary>
    /// <param name="action">The complete browser or selection callback.</param>
    /// <param name="isCurrent">Whether a failure may still update this pane's status.</param>
    private void StartBrowserTask(Func<Task> action, Func<bool> isCurrent)
    {
        var status = Status.WithStatusAuthority(isCurrent, CancellationToken.None);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _browserTasks.Add(completion.Task);
        _ = CompleteBrowserTaskAsync(action, isCurrent, status, completion);
    }

    /// <summary>Observes event failures and settles the admitted marker after all callback work ends.</summary>
    /// <param name="action">The complete admitted callback.</param>
    /// <param name="isCurrent">Whether this callback still owns status updates.</param>
    /// <param name="status">The immutable source and request authority captured before the callback began.</param>
    /// <param name="completion">The marker published before invoking callbacks.</param>
    /// <returns>Completion after callback failures have been reported.</returns>
    private async Task CompleteBrowserTaskAsync(Func<Task> action, Func<bool> isCurrent,
        ScopedWindowWorkflowServices status, TaskCompletionSource completion)
    {
        try { await action(); }
        catch (Exception error)
        {
            if (error is not OperationCanceledException)
            {
                if (isCurrent())
                {
                    System.Diagnostics.Trace.TraceError("Level browser failed: {0}", error);
                    status.SetStatusResource("MeshBrowser.Failed", error.Message);
                }
                else
                {
                    System.Diagnostics.Trace.TraceError("Retired level browser request failed: {0}", error);
                }
            }
        }
        finally
        {
            completion.TrySetResult();
            _browserTasks.Remove(completion.Task);
        }
    }

    /// <summary>Drains event continuations before the borrowed source and preview controls can retire.</summary>
    /// <returns>Completion after every admitted browser callback ends.</returns>
    private async Task DrainBrowserTasksAsync()
    {
        while (_browserTasks.Count > 0)
        {
            await Task.WhenAll(_browserTasks.ToArray());
        }
    }

    /// <summary>Opens the retained model route for the exact source whose scan contains models but no levels.</summary>
    private void GoToModels_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || _previewSnapshot is not { } snapshot
            || !ReferenceEquals(_scan?.SourceSnapshot, snapshot) || snapshot.CancellationToken.IsCancellationRequested)
        {
            return;
        }
        _navigateSource?.Invoke("MeshConverter", snapshot);
    }

    // ---- List state ----

    private void UpdateUiState()
    {
        var hasFiles = _items.Count > 0;

        FileListCard.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        EmptyStatePanel.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;
        _listHeader.View.Visibility = FileListCard.Visibility;
        UpdateListCount();

        var models = (_scan?.CountIn(MeshScanSlice.Models) ?? 0);
        if (!hasFiles && models > 0)
        {
            Localization.Bind(EmptyStateTitle, TextBlock.TextProperty, "Levels.Empty.ModelsOnlyTitle");
            Localization.Bind(EmptyStateDetail, TextBlock.TextProperty, "Levels.Empty.ModelsOnlyDetail", models);
            GoToModelsButton.Visibility = Visibility.Visible;
        }
        else if (!hasFiles)
        {
            Localization.Bind(EmptyStateTitle, TextBlock.TextProperty, "UI.NoLevelsLoaded");
            Localization.Bind(EmptyStateDetail, TextBlock.TextProperty,
                "UI.SelectAFolderScannedRecursivelyOrAGameArchiveLevelGeometryObjectBanksAnd");
            GoToModelsButton.Visibility = Visibility.Collapsed;
        }

        ConvertButton.IsEnabled = !_disposed && _exportWorkflow?.IsBusy != true
                                  && _items.Any(i => i is { IsChecked: true, IsImageOnlyLevel: false })
                                  && SelectedOutputFormat() != null;
        ExportGlbCheckbox.IsEnabled = _items.Any(i => !i.IsImageOnlyLevel);
        ExportBlendCheckbox.IsEnabled = ExportGlbCheckbox.IsEnabled;
        UpdateWorldzoneExportSettingsVisibility();
        UpdateLevelObjectExportAvailability();
        UpdateCollisionOverlayExportAvailability();
        UpdateOutputSizeText();
        UpdateRenderButtons();
    }

    /// <summary>Counts the listed and checked levels under the list and enables the list's commands.</summary>
    private void UpdateListCount()
    {
        var visible = _items.Count(_browser.MatchesFilter);
        var checkedLevels = _items.Count(static entry => entry.IsChecked);
        Localization.Bind(_listCount, TextBlock.TextProperty, "Levels.List.Count", visible, checkedLevels);
        _selectVisible.IsEnabled = !_disposed && visible > 0;
        _clearChecks.IsEnabled = !_disposed && _browser.VisibleCheckState != false;
    }

    /// <summary>The chosen output format, or null when neither box is ticked.</summary>
    private MeshOutputFormat? SelectedOutputFormat()
    {
        var glb = ExportGlbCheckbox.IsChecked == true;
        var blend = ExportBlendCheckbox.IsChecked == true;
        return (glb, blend) switch
        {
            (true, true) => MeshOutputFormat.Both,
            (true, false) => MeshOutputFormat.Glb,
            (false, true) => MeshOutputFormat.Blend,
            _ => null
        };
    }

    /// <summary>Refreshes export availability and the live caption for the currently displayed dimensional view.</summary>
    private void UpdateRenderButtons()
    {
        var available = !_disposed && _exportWorkflow?.IsBusy != true;
        if (ShowingTwoDimensional)
        {
            RenderPngButton.IsEnabled = available && _level2D != null;
            Localization.Bind(RenderPngButton, ContentControl.ContentProperty, "Levels.Render.ExportImage");
            RenderSettingsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        // Only a drawn picture counts; the viewer keeps the bytes of a model it could not draw.
        var hasGlb = _preview?.HasPreview == true;
        var checkedCount = _items.Count(i => i is { IsChecked: true, IsImageOnlyLevel: false });
        RenderPngButton.IsEnabled = available && (hasGlb || checkedCount > 0);
        Localization.Bind(RenderPngButton, ContentControl.ContentProperty, "UI.ExportRenderAsPNG");
        RenderSettingsPanel.Visibility = Visibility.Visible;
        UpdateOutputSizeText();
    }

    /// <summary>
    ///     Export settings apply to checked rows, which need not be the row
    ///     currently selected for preview. Keep the viewport control tied to
    ///     selection, but expose export lighting/scale whenever the operation
    ///     scope contains an actual content-detected worldzone.
    /// </summary>
    private void UpdateWorldzoneExportSettingsVisibility()
    {
        if (WorldzoneExportSettingsSection == null)
        {
            return;
        }

        WorldzoneExportSettingsSection.Visibility = _items.Any(static entry =>
            entry is { IsChecked: true, IsPakWorldzone: true })
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    // The include checks stay in Convert as the gallery shows them; they apply once a checked level has the file.
    private void UpdateLevelObjectExportAvailability() =>
        ExportIncludeLevelObjectsCheckbox.IsEnabled = _items.Any(static entry =>
            entry is { IsChecked: true, HasSupportedLevelObjectCompanion: true });

    private void UpdateCollisionOverlayExportAvailability() =>
        ExportIncludeCollisionOverlayCheckbox.IsEnabled = _items.Any(static entry =>
            entry is { IsChecked: true, HasSupportedCollisionOverlayCompanion: true });

    private void UpdateDisplaySettingsVisibility(MeshFileEntry? entry)
    {
        PreferInspectorAtCompactWidth(LevelsHost.ActualWidth, entry);
        _worldzoneLightingField?.Visibility = entry?.IsPakWorldzone == true
            ? Visibility.Visible
            : Visibility.Collapsed;
        // The Scene checks stay as the gallery shows them; they apply only to a level that has the companion file.
        DisplayIncludeLevelObjectsCheckbox.IsEnabled = entry?.HasSupportedLevelObjectCompanion == true;
        DisplayIncludeCollisionOverlayCheckbox.IsEnabled = entry?.HasSupportedCollisionOverlayCompanion == true;
        UpdateSourceFiles(entry);
    }

    /// <summary>Names the open level's files in the Source section.</summary>
    /// <param name="entry">The open level, or null.</param>
    private void UpdateSourceFiles(MeshFileEntry? entry)
    {
        _sourceFiles.Children.Clear();
        _sourceSection?.Visibility = entry is null ? Visibility.Collapsed : Visibility.Visible;
        if (entry is null || _localization is not { } localization)
        {
            return;
        }

        var language = localization.Language;
        AddSourceFile(language.GetString("UI.Level"), entry.FileName);
        if (PsxCompanionFiles(entry) is { } companions)
        {
            AddSourceFile(language.GetString("Levels.Files.Objects"), companions.Objects);
            if (companions.Triggers is { } triggers)
            {
                AddSourceFile(language.GetString("Levels.Files.Triggers"), triggers);
            }
        }

        void AddSourceFile(string label, string name) => _sourceFiles.Children.Add(new ExplorePropertyRow(label,
            new TextBlock { Text = name, Style = (Style)Application.Current.Resources["ExplorePropertyValueStyle"] }));
    }

    /// <summary>The object bank and trigger file a PlayStation level is read with, when the scan found the bank.</summary>
    /// <param name="entry">The open level.</param>
    /// <returns>The bank and the trigger file, which is null when no such file lies beside the level, or null.</returns>
    private static (string Objects, string? Triggers)? PsxCompanionFiles(MeshFileEntry entry)
    {
        if (entry is not { IsPsx: true, HasSupportedLevelObjectCompanion: true })
        {
            return null;
        }

        try
        {
            if (!MeshCompanionResolver.TryResolvePsxLevelCompanions(entry.Source, entry.FileName, out var companions))
            {
                return null;
            }

            var triggers = companions.LevelStem + "_t.trg";
            return (companions.BankCompanionName, entry.Source.CompanionExists(triggers) ? triggers : null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void LevelsWorkspace_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (_localization is not null && !_disposed)
        {
            PreferInspectorAtCompactWidth(args.NewSize.Width, _browser.SelectedEntry);
        }
    }

    private void PreferInspectorAtCompactWidth(double width, MeshFileEntry? entry)
    {
        // The existing workspace retains both side panels and their user-operated collapse commands.
        // At a compact width, first give an opened map's preview and inspector room together.
        const double expanded = ListMinimum + MapMinimum + PanelMinimum;
        if (width <= 0 || width >= expanded)
        {
            _preferredCompactInspector = false;
            return;
        }

        if (_preferredCompactInspector || entry is null)
        {
            return;
        }

        _preferredCompactInspector = true;
        if (_map is not null)
        {
            _map.IsListOpen = false;
            _map.IsPanelOpen = true;
        }
    }

    private const double ListMinimum = 190;
    private const double MapMinimum = 300;
    private const double PanelMinimum = 255;

    /// <summary>Composes the shared Maps page as the Control Gallery's Levels page lays it out.</summary>
    /// <param name="localization">The window's display language.</param>
    /// <returns>The page, shown in place of its parts.</returns>
    /// <remarks>
    ///     The list with its commands and count, the open level's name with the link to Assets, the stage with the
    ///     2D and 3D tabs and its commands, the format and triangle count under it, and the Settings and Export pages
    ///     in the gallery's sections. Section titles are read once, as the list's title is.
    /// </remarks>
    private MapWorkspace CreateMapWorkspace(LocalizationController localization)
    {
        LevelsHost.Children.Clear();
        _selectVisible.Click += FilesSelectAll_Click;
        _clearChecks.Click += FilesSelectNone_Click;
        localization.Bind(_selectVisible, ContentControl.ContentProperty, "Levels.List.SelectVisible");
        localization.Bind(_clearChecks, ContentControl.ContentProperty, "Levels.List.ClearChecks");
        AutomationProperties.SetAutomationId(_selectVisible, "Levels.SelectVisible");
        AutomationProperties.SetAutomationId(_clearChecks, "Levels.ClearChecks");
        AutomationProperties.SetAutomationId(_listCount, "Levels.Count");
        _levelStatus.Style = (Style)Application.Current.Resources["ExploreMetadataStyle"];
        AutomationProperties.SetAutomationId(_levelStatus, "Levels.Status");
        var map = new MapWorkspace(localization, new MapWorkspaceParts
        {
            List = LevelsListPart,
            ListTitle = localization.Language.GetString("UI.Levels"),
            ListCommands = new ResponsiveCommandPanel { Gap = WorkspaceMetrics.Gap, Children = { _selectVisible, _clearChecks } },
            ListFooter = _listCount,
            Commands = CreateHeader(),
            Map = CreateStage(localization),
            Status = _levelStatus,
            Pages = new Dictionary<MapPanelPage, UIElement>
            {
                [MapPanelPage.Settings] = CreateSettingsPage(localization),
                [MapPanelPage.Export] = CreateExportPage(localization)
            },
            Sizes = new WorkspaceColumnSizes(List: 234, Main: 573, Panel: 255, ListMinimum: ListMinimum,
                PanelMinimum: PanelMinimum, ListMaximum: 310, PanelMaximum: 310)
        }, "Levels");
        LevelsHost.Children.Add(map);
        UpdateListCount();
        UpdatePreviewSurfaces();
        return map;
    }

    /// <summary>Takes one part of the page out of the panel that holds it until the page is composed.</summary>
    /// <typeparam name="T">The part's type.</typeparam>
    /// <param name="part">A part declared in LevelsPageParts.</param>
    /// <returns>The part, without a parent.</returns>
    private T Take<T>(T part) where T : FrameworkElement
    {
        LevelsPageParts.Children.Remove(part);
        return part;
    }

    /// <summary>The open level's name over the stage, and the link to its file at the right.</summary>
    private Grid CreateHeader()
    {
        _levelTitle = WorkspacePane.Title(string.Empty);
        _levelTitle.Margin = new Thickness(0);
        var link = Take(LevelOpenInAssets);
        Grid.SetColumn(link, 1);
        return new Grid
        {
            ColumnSpacing = 5,
            Padding = new Thickness(WorkspaceMetrics.Inset, 0, WorkspaceMetrics.Inset, 0),
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
            Children = { _levelTitle, link }
        };
    }

    /// <summary>The picture in the stage's frame under the 2D and 3D tabs, with the view's commands over it.</summary>
    /// <param name="localization">The window's display language.</param>
    private MapStage CreateStage(LocalizationController localization)
    {
        // One row for both 3D views: navigation, View and Frame from the left, and the native view's wireframe toggle
        // and Overlays menu at the right end; nothing lies over the picture. The 2D and 3D tabs
        // choose the view, so the native view's own scene or map list stays off the page, and its Save image is on
        // the Export page.
        _sceneCamera.Child = NativeMapMeshHost.DetachCameraControls();
        _scenePicture.Child = NativeMapMeshHost.DetachPictureCommands();
        _ = NativeMapMeshHost.DetachViewMode();
        // The WebView viewer draws a level the native view declines. Its toolbar stays the Models page's; here the same
        // commands as the native view's drive it.
        _ = ModelViewer.DetachCameraToolbar();
        _webCommands = new ModelViewerMapCommands(ModelViewer, localization);
        _webCamera = _webCommands.View;
        _webCamera.Visibility = Visibility.Collapsed;
        _webCameraToken = ModelViewer.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => UpdateCameraCommands());
        ModelViewer.ControlModeChanged += ModelViewer_ControlModeChanged;
        // The status line under the stage names the format and the triangles; neither view repeats them, and the
        // stage carries no text about parts a view leaves out (owner rule, December 15).
        ModelViewer.HideModelInfo();
        NativeMapMeshHost.ShowStatistics = false;
        NativeMapMeshHost.ShowControlsHelp = false;
        NativeMapMeshHost.ControlsHelpChanged += NativeControlsHelp_Changed;
        _hintLanguage = localization.Language;
        _hintLanguage.Changed += HintLanguage_Changed;
        UIElement[] commands =
        [
            Take(MapStateSelector), Take(MapCameraButton), Take(MapAnimationPlayButton), Take(MapAnimationTimeButton),
            _sceneCamera, _webCamera
        ];
        _stage = new MapStage(LevelsMapPart, commands, Take(ViewModeSelector), endCommands: [_scenePicture]);
        return _stage;
    }

    /// <summary>Settings: Scene, the world viewer's settings, Textures, Original hardware, Surface animations, Source.</summary>
    /// <param name="localization">The window's display language.</param>
    private StackPanel CreateSettingsPage(LocalizationController localization)
    {
        var language = localization.Language;
        _worldzoneLightingField = PanelRow.Field(language.GetString("UI.Lighting"), Take(WorldzoneTimeCombo));
        _worldzoneLightingField.Visibility = Visibility.Collapsed;
        var scene = new PanelSection(language.GetString("Levels.Settings.Scene"), Take(DisplayIncludeLevelObjectsCheckbox),
            Take(DisplayIncludeCollisionOverlayCheckbox), _worldzoneLightingField, Take(VisibilityGroupsList));
        _worldSettingsSection = PanelSection.Untitled(Take(NativeLevelSettings));
        // The native mesh view draws textures as the original did and offers no other filtering.
        _texturesSection = new PanelSection(language.GetString("Levels.Settings.Textures"),
            FixedCheck(localization, "WorldScene.PointSampling", true, shared: true),
            FixedCheck(localization, "WorldScene.DistantFiltering", false, shared: true));

        var hardware = Take(OriginalHardwareOptions);
        // The section's heading names the choices, so the control's own caption stands down and the two stack.
        if (hardware.Content is CommunityToolkit.WinUI.Controls.WrapPanel options && options.Children.Count > 0 &&
            options.Children[0] is TextBlock caption)
        {
            caption.Visibility = Visibility.Collapsed;
            options.Orientation = Orientation.Vertical;
            options.VerticalSpacing = WorkspaceMetrics.Gap;
        }
        var originalHardware = new PanelSection(language.GetString("Psx.OriginalHardware.Title"), hardware)
        {
            Visibility = hardware.Visibility
        };
        hardware.RegisterPropertyChangedCallback(VisibilityProperty,
            (_, _) => originalHardware.Visibility = hardware.Visibility);

        // A live PlayStation level runs its colour pulses and texture wibbles all the time; its clock is under them.
        var animations = Take(NativePsxAnimationHost);
        var surfaceAnimations = new PanelSection(language.GetString("Levels.Settings.SurfaceAnimations"),
            FixedCheck(localization, "Levels.Settings.ColorPulses", true, shared: false),
            FixedCheck(localization, "Levels.Settings.TextureWibbles", true, shared: false), animations)
        {
            Visibility = animations.Content is null ? Visibility.Collapsed : Visibility.Visible
        };
        animations.RegisterPropertyChangedCallback(ContentControl.ContentProperty,
            (_, _) => surfaceAnimations.Visibility = animations.Content is null ? Visibility.Collapsed : Visibility.Visible);

        // The level's files, then the jumps the gallery offers; no page opens a level record or a trigger file yet.
        var jumps = new StackPanel { Spacing = 2, Margin = new Thickness(0, 5, 0, 0) };
        foreach (var key in new[] { "Levels.Files.OpenRecord", "Levels.Files.OpenTriggers" })
        {
            var jump = PanelRow.Jump(language.GetString(key), static () => { });
            jump.IsEnabled = false;
            jumps.Children.Add(jump);
        }
        _sourceSection = new PanelSection(language.GetString("Levels.Settings.Source"),
            new StackPanel { Children = { _sourceFiles, jumps } })
        {
            Visibility = Visibility.Collapsed
        };
        return new StackPanel
        {
            Children = { scene, _worldSettingsSection, _texturesSection, originalHardware, surfaceAnimations, _sourceSection }
        };
    }

    /// <summary>A check the user cannot change, for a setting the view always applies.</summary>
    /// <param name="localization">The window's display language.</param>
    /// <param name="key">The caption's key.</param>
    /// <param name="isOn">Whether the view applies it.</param>
    /// <param name="shared">Whether the key is in Shared's catalog rather than this tool's.</param>
    private static CheckBox FixedCheck(LocalizationController localization, string key, bool isOn, bool shared)
    {
        var check = new CheckBox { IsChecked = isOn, IsEnabled = false, MinWidth = 0 };
        if (shared)
        {
            Localization.SetContext(check, localization);
            Localization.BindShared(check, ContentControl.ContentProperty, key);
        }
        else
        {
            localization.Bind(check, ContentControl.ContentProperty, key);
        }
        return check;
    }

    /// <summary>Export: Convert, then Render.</summary>
    /// <param name="localization">The window's display language.</param>
    private StackPanel CreateExportPage(LocalizationController localization)
    {
        var language = localization.Language;
        var worldzone = Take(WorldzoneExportSettingsSection);
        worldzone.Children.Add(PanelRow.Field(language.GetString("UI.Lighting"), Take(ExportWorldzoneNightToggle)));
        var scale = Take(WorldzoneScaleText);
        scale.Width = 144;
        worldzone.Children.Add(PanelRow.Field(language.GetString("UI.Scale"), scale));
        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Gap };
        commands.Children.Add(Take(ConvertButton));
        commands.Children.Add(Take(CancelButton));
        var convert = new PanelSection(language.GetString("UI.Convert"), Take(ExportIncludeLevelObjectsCheckbox),
            Take(ExportIncludeCollisionOverlayCheckbox), worldzone, Take(ExportGlbCheckbox), Take(ExportBlendCheckbox),
            Take(WorkflowDependenciesHost), commands);

        var settings = Take(RenderSettingsPanel);
        settings.Children.Add(PanelRow.Field(language.GetString("UI.Projection"), Take(ProjectionCombo)));
        settings.Children.Add(PanelRow.Field(language.GetString("UI.Direction"), Take(DirectionCombo)));
        settings.Children.Add(PanelRow.Field(language.GetString("Levels.Render.LongEdge"), Take(RenderSizeBox)));
        settings.Children.Add(Take(OutputSizeText));
        // The native view's Save image, with its Copy entry, saves the 3D view as it stands.
        var render = new PanelSection(language.GetString("UI.Render"), settings, Take(RenderPngButton),
            NativeMapMeshHost.RenderControls.DetachCaptureCommand());
        return new StackPanel { Children = { convert, render } };
    }

    /// <summary>Puts the pictures 4 px under the view tabs and the table's header right under them, as the gallery does.</summary>
    private void LevelsGallery_ViewModeChanged(object? sender, EventArgs args) =>
        FilesTableHost.Margin = new Thickness(0, LevelsGallery.ViewMode == BrowserViewMode.List ? 0 : 4, 0, 0);

    private WorldzoneTimeOfDay GetSelectedPreviewWorldzoneTimeOfDay()
    {
        var tag = (WorldzoneTimeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        return tag == "night" ? WorldzoneTimeOfDay.Night : WorldzoneTimeOfDay.Day;
    }

    private string GetSelectedPreviewLightingMode() =>
        GetSelectedPreviewWorldzoneTimeOfDay() == WorldzoneTimeOfDay.Night ? "night" : "day";

    private WorldzoneTimeOfDay GetSelectedExportWorldzoneTimeOfDay() =>
        ExportWorldzoneNightToggle.IsOn ? WorldzoneTimeOfDay.Night : WorldzoneTimeOfDay.Day;

    private bool ShouldIncludeLevelObjectsInExport() =>
        ExportIncludeLevelObjectsCheckbox.IsChecked != false;

    private bool ShouldIncludeLevelObjectsInPreview() =>
        DisplayIncludeLevelObjectsCheckbox.IsChecked != false;

    private bool ShouldIncludeCollisionOverlayInExport() =>
        ExportIncludeCollisionOverlayCheckbox.IsChecked == true;

    private bool ShouldIncludeCollisionOverlayInPreview() =>
        DisplayIncludeCollisionOverlayCheckbox.IsChecked == true;

    /// <summary>The preview time of day for one entry: only a worldzone has one.</summary>
    private WorldzoneTimeOfDay PreviewTimeFor(MeshFileEntry entry) =>
        entry.IsPakWorldzone ? GetSelectedPreviewWorldzoneTimeOfDay() : WorldzoneTimeOfDay.All;

    private bool TryGetWorldzoneScale(out float scale)
    {
        var text = WorldzoneScaleText.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            scale = 1f;
            return true;
        }

        return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out scale)
               && float.IsFinite(scale)
               && scale > 0f;
    }

    private bool TryGetWorldzoneScale(IEnumerable<MeshFileEntry> entries, out float scale)
    {
        if (!entries.Any(entry => entry.IsPakWorldzone))
        {
            scale = 1f;
            return true;
        }

        return TryGetWorldzoneScale(out scale);
    }

    private async void DisplayIncludeLevelObjectsCheckbox_Click(object sender, RoutedEventArgs e)
    {
        if (_browser.SelectedEntry is not MeshFileEntry
            {
                HasSupportedLevelObjectCompanion: true
            } entry)
        {
            return;
        }

        await ReloadPreviewAsync(entry, preserveCamera: true);
    }

    private async void DisplayIncludeCollisionOverlayCheckbox_Click(object sender, RoutedEventArgs e)
    {
        if (_browser.SelectedEntry is not MeshFileEntry entry ||
            !entry.HasSupportedCollisionOverlayCompanion)
        {
            return;
        }

        await ReloadPreviewAsync(entry, preserveCamera: true);
    }

    private async void WorldzoneTimeCombo_SelectionChanged(
        object sender, SelectionChangedEventArgs e)
    {
        if (WorldzoneTimeCombo == null || ModelViewer == null)
        {
            return;
        }

        var selectedTime = GetSelectedPreviewWorldzoneTimeOfDay();
        if (_browser?.SelectedEntry is not MeshFileEntry { IsPakWorldzone: true } entry)
        {
            await ModelViewer.SetLightingModeAsync("day");
            return;
        }

        await ModelViewer.SetLightingModeAsync(
            selectedTime == WorldzoneTimeOfDay.Night ? "night" : "day");

        await Preview.InitializeAsync();
        // A newer selection or another lighting change may have landed while the
        // viewer round-tripped; that request owns the preview, not this one.
        if (!ReferenceEquals(_browser.SelectedEntry, entry) ||
            GetSelectedPreviewWorldzoneTimeOfDay() != selectedTime)
        {
            return;
        }

        await ReloadPreviewAsync(entry, preserveCamera: false);
    }

    private void ViewModeSelector_SelectionChanged(
        SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_applyingViewMode || MapViewer == null || ModelViewer == null)
        {
            return;
        }

        _userChoseTwoDimensional = ShowingTwoDimensional;
        ApplyViewMode();
    }

    /// <summary>
    ///     Show the surface the current mode selects and hide the other.
    /// </summary>
    /// <remarks>
    ///     Focus and input admission follow the visible surface. Native map state remains retained while
    ///     the three-dimensional viewer is active or the pane is hidden.
    /// </remarks>
    private void ApplyViewMode()
    {
        var twoD = ShowingTwoDimensional;
        MapViewer.Visibility = twoD ? Visibility.Visible : Visibility.Collapsed;
        MapStateSelector.Visibility = twoD && MapStateSelector.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        MapCameraButton.Visibility = twoD && _level2D is HandsetLevel2DSource { SupportsNativeCamera: true }
            ? Visibility.Visible
            : Visibility.Collapsed;
        var animationVisible = twoD && _level2D is HandsetLevel2DSource { SupportsNativeAnimation: true }
            ? Visibility.Visible
            : Visibility.Collapsed;
        MapAnimationPlayButton.Visibility = animationVisible;
        MapAnimationTimeButton.Visibility = animationVisible;
        UpdateMapAnimationPlayButton();
        UpdatePreviewSurfaces();

        if (twoD)
        {
            if (MapViewer.Document is null && _level2D is not null)
            {
                var generation = _mapGeneration;
                StartBrowserTask(RenderTwoDimensionalAsync, () => IsMapCurrent(generation));
            }
            MapViewer.Focus(FocusState.Programmatic);
        }
        else
        {
            if (_preview?.IsWorldPreview == true)
            {
                if (!_preview.FocusThawViewport())
                {
                    NativeLevelHost.Focus(FocusState.Programmatic);
                }
            }
            else if (_preview?.IsNativeMeshPreview == true)
            {
                NativeMapMeshHost.Focus(FocusState.Programmatic);
            }
            else
            {
                ModelViewer.Focus(FocusState.Programmatic);
            }
        }

        UpdateRenderButtons();
    }

    /// <summary>
    ///     Point the 2D surface at one level, and choose the opening mode.
    /// </summary>
    /// <remarks>
    ///     The default is per format — a GBA level opens on the picture it was
    ///     authored as — but the user's explicit choice wins for the rest of the
    ///     session. It is deliberately NOT persisted: it is a way of looking at one
    ///     level, not a preference about the app.
    /// </remarks>
    /// <param name="entry">The exact selected original row, or null to retire the previous source.</param>
    /// <param name="generation">The selection request captured before preparation begins.</param>
    /// <returns>Completion after old source retirement and current-only source preparation.</returns>
    private async Task BindTwoDimensionalSourceAsync(MeshFileEntry? entry, long generation)
    {
        await ClearTwoDimensionalAsync();
        if (!IsPreviewCurrent(entry, generation))
        {
            return;
        }
        if (entry is { IsDownhillJamCourse: false } && (entry.IsImageOnlyLevel || Level2DViewPolicy.Supports(entry.FileName))
            && _previewSnapshot is { } snapshot)
        {
            snapshot.CancellationToken.ThrowIfCancellationRequested();
            if (entry.SourceLifetime is { } lifetime && !ReferenceEquals(lifetime.Snapshot, snapshot))
            {
                throw new InvalidOperationException("The selected level belongs to an obsolete source.");
            }
            _mapLease = entry.SourceLifetime?.AcquireLease() ?? _scan?.AcquireSourceLease()
                ?? throw new InvalidOperationException("No level source is available for presentation.");
            _mapEntry = entry;
            _mapSnapshot = snapshot;
            _mapDomain = new InspectionDomain(snapshot.Source, snapshot.Generation, entry, this,
                typeof(Level2DMapAdapter), 0);
            _mapOccurrence = Guid.NewGuid().ToString("N");
            var mapGeneration = _mapGeneration;
            await _mapPreparation.RunAsync(token =>
            {
                token.ThrowIfCancellationRequested();
                var source = TryCreateLevel2DSource(entry, token);
                token.ThrowIfCancellationRequested();
                return source;
            }, source =>
            {
                if (IsMapCurrent(mapGeneration) && IsPreviewCurrent(entry, generation))
                {
                    _level2D = source;
                }
            }, snapshot.CancellationToken);
        }
        if (IsPreviewCurrent(entry, generation))
        {
            ConfigureTwoDimensionalMode(entry);
        }
    }

    /// <summary>Applies format defaults without resetting a retained map on navigation or language changes.</summary>
    /// <param name="entry">The exact selected level, or null after source retirement.</param>
    private void ConfigureTwoDimensionalMode(MeshFileEntry? entry)
    {
        _applyingViewMode = true;
        GbcLevelTabOperations.ConfigureMapStateSelector(MapStateSelector, _level2D as GbcLevel2DSource);
        if (_level2D != null && !_level2D.Layers.Contains(_level2DLayer))
        {
            _level2DLayer = _level2D.Layers[0];
        }

        var imageOnly = entry?.IsImageOnlyLevel == true;
        var wantTwoD = _level2D != null
                       && (imageOnly || (_userChoseTwoDimensional
                                         ?? (entry != null &&
                                             Level2DViewPolicy.DefaultsToTwoDimensional(entry.FileName))));
        ViewModeSelector.SelectedItem = wantTwoD ? View2DItem : View3DItem;
        View2DItem.IsEnabled = _level2D != null;
        View3DItem.IsEnabled = !imageOnly;
        _applyingViewMode = false;

        ApplyViewMode();
    }

    private static ILevel2DSource? TryCreateLevel2DSource(MeshFileEntry? entry, CancellationToken token)
    {
        if (entry?.HandsetLevel is { } handset)
        {
            return handset;
        }
        if (entry?.IsZodiacLevel == true)
        {
            return ZodiacLevel2DSource.Load(entry.Source, token, includeRails: true);
        }
        if (entry?.GbcLevelSource is { } gbc)
        {
            return gbc;
        }

        if (entry == null || !Level2DViewPolicy.Supports(entry.FileName))
        {
            return null;
        }

        try
        {
            var rom = entry.Source.TryReadCompanion(GbaLevelCarver.RomEntryName);
            return rom == null
                ? null
                : GbaLevel2DSource.TryCreate(entry.Source.ReadBytes(), rom, entry.FileName);
        }
        catch (Exception)
        {
            // A picture is an extra, never a reason to fail opening the level.
            return null;
        }
    }

    /// <summary>Requests only the alternative chosen in the shared exclusive-layer panel.</summary>
    /// <param name="sender">The retained shared map control.</param>
    /// <param name="args">The committed visibility notification.</param>
    private void MapVisibilityChanged(object? sender, EventArgs args)
    {
        if (_level2D is null || _disposed || _resettingBrowser)
        {
            return;
        }
        var id = MapViewer.VisibleLayers.FirstOrDefault(value => Level2DMapAdapter.TryGetLayer(value, out _));
        if (!Level2DMapAdapter.TryGetLayer(id, out var layer) || layer == _level2DLayer ||
            !_level2D.Layers.Contains(layer))
        {
            return;
        }
        RememberMapView();
        _level2DLayer = layer;
        var generation = _mapGeneration;
        StartBrowserTask(RenderTwoDimensionalAsync, () => IsMapCurrent(generation));
        UpdateRenderButtons();
    }

    private void MapStateSelector_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        var generation = _mapGeneration;
        if (_applyingViewMode || !IsMapCurrent(generation) ||
            MapStateSelector.SelectedItem is not ComboBoxItem { Tag: GbcLevel2DSource state } ||
            ReferenceEquals(_level2D, state))
        {
            return;
        }

        RememberMapView();
        _level2D = state;
        StartBrowserTask(RenderTwoDimensionalAsync, () => IsMapCurrent(generation));
    }

    private void MapCameraFlyout_Opening(object sender, object args)
    {
        _mapCameraFlyoutGeneration = _mapGeneration;
        MapCameraX.Text = (_mapCamera?.X ?? 0).ToString(CultureInfo.CurrentCulture);
        MapCameraY.Text = (_mapCamera?.Y ?? 0).ToString(CultureInfo.CurrentCulture);
        MapCameraError.Visibility = Visibility.Collapsed;
    }

    private void ApplyMapCamera_Click(object sender, RoutedEventArgs args)
    {
        const int limit = PgSceneCamera.CoordinateLimit;
        if (!int.TryParse(MapCameraX.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var x) ||
            !int.TryParse(MapCameraY.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var y) ||
            x is < -limit or > limit || y is < -limit or > limit)
        {
            MapCameraError.Visibility = Visibility.Visible;
            return;
        }
        SetMapCamera(new PgSceneCamera(x, y));
    }

    private void ResetMapCamera_Click(object sender, RoutedEventArgs args) => SetMapCamera(null);

    private void SetMapCamera(PgSceneCamera? camera)
    {
        var generation = _mapCameraFlyoutGeneration;
        MapCameraFlyout.Hide();
        if (IsMapCurrent(generation) && _level2D is HandsetLevel2DSource { SupportsNativeCamera: true })
        {
            StartBrowserTask(() => RenderTwoDimensionalAsync(camera), () => IsMapCurrent(generation));
        }
    }

    private void MapPreview_PointerPressed(object sender, PointerRoutedEventArgs args) => StopMapAnimation();

    private void MapAnimationPlay_Click(object sender, RoutedEventArgs args)
    {
        if (_mapPlayback.IsPlaying)
        {
            StopMapAnimation();
            return;
        }

        var generation = _mapGeneration;
        if (!IsMapAnimationCurrent(generation) || _mapLoadInFlight || MapViewer.Document is null)
        {
            return;
        }

        StartBrowserTask(() => _mapPlayback.RunAsync(_mapAnimationMilliseconds.GetValueOrDefault(),
            (time, token) => RenderTwoDimensionalAsync(null, time, token),
            () => IsMapAnimationCurrent(generation), UpdateMapAnimationPlayButton),
            () => IsMapAnimationCurrent(generation));
    }

    private bool IsMapAnimationCurrent(long generation) =>
        IsLoaded && IsMapCurrent(generation) && ShowingTwoDimensional && Visibility == Visibility.Visible &&
        _level2D is HandsetLevel2DSource { SupportsNativeAnimation: true };

    private void StopMapAnimation()
    {
        if (_mapPlayback.IsPlaying)
        {
            _mapPlayback.Stop();
            UpdateMapAnimationPlayButton();
        }
    }

    private void UpdateMapAnimationPlayButton()
    {
        var playing = _mapPlayback.IsPlaying;
        var resource = playing ? "Playback.Pause" : "Playback.Play";
        LiveText.SetKeys(MapAnimationPlayButton, $"Content={resource};AutomationProperties.Name={resource}");
        MapAnimationPlayButton.IsEnabled = playing || (!_mapLoadInFlight && MapViewer.Document is not null &&
            IsMapAnimationCurrent(_mapGeneration));
    }

    private void MapAnimationTime_Opening(object sender, object args)
    {
        _mapAnimationFlyoutGeneration = _mapGeneration;
        MapAnimationMilliseconds.Text = _mapAnimationMilliseconds.GetValueOrDefault().ToString(CultureInfo.CurrentCulture);
        MapAnimationTimeError.Visibility = Visibility.Collapsed;
    }

    private void ApplyMapAnimationTime_Click(object sender, RoutedEventArgs args)
    {
        if (!int.TryParse(MapAnimationMilliseconds.Text, NumberStyles.Integer, CultureInfo.CurrentCulture,
                out var milliseconds) || milliseconds < 0)
        {
            MapAnimationTimeError.Visibility = Visibility.Visible;
            return;
        }

        SetMapAnimationTime(milliseconds);
    }

    private void ResetMapAnimationTime_Click(object sender, RoutedEventArgs args) => SetMapAnimationTime(null);

    private void SetMapAnimationTime(int? milliseconds)
    {
        var generation = _mapAnimationFlyoutGeneration;
        MapAnimationTimeFlyout.Hide();
        if (IsMapAnimationCurrent(generation))
        {
            StopMapAnimation();
            StartBrowserTask(() => RenderTwoDimensionalAsync(null, milliseconds),
                () => IsMapAnimationCurrent(generation));
        }
    }

    private Task RenderTwoDimensionalAsync() => RenderTwoDimensionalAsync(_mapCamera, _mapAnimationMilliseconds);

    /// <summary>Prepares one native-resolution raster off the UI thread and rejects obsolete layer or source work.</summary>
    /// <param name="camera">The requested handset camera, or null for its default.</param>
    /// <param name="milliseconds">The requested animation time, or null for the authored reset image.</param>
    /// <param name="playbackToken">Cancels a pending live frame when playback stops.</param>
    /// <returns>Completion after bounded preparation and current-only shared map publication.</returns>
    private async Task RenderTwoDimensionalAsync(PgSceneCamera? camera, int? milliseconds = null,
        CancellationToken playbackToken = default)
    {
        if (_mapClearTask is { IsCompleted: false } ||
            _level2D is not { } source || _mapDomain is not { } domain ||
            _mapSnapshot is not { } snapshot || _mapOccurrence is not { } occurrence)
        {
            return;
        }
        var generation = _mapGeneration;
        var request = ++_mapRenderGeneration;
        var layer = _level2DLayer;
        var overlay = (source as ZodiacLevel2DSource)?.RailLayer;
        var tileWidth = 0;
        var tileHeight = 0;
        var tiles = source is ILevel2DRegionSource regional && regional.TryGetLayerSize(layer, out tileWidth, out tileHeight)
            ? GetMapTileSource(regional, layer, snapshot)
            : null;
        var status = Status.WithStatusAuthority(() => IsMapCurrent(generation) &&
            request == _mapRenderGeneration, CancellationToken.None);
        var playback = playbackToken.CanBeCanceled;
        var previousAnimationPixels = _mapAnimationPixels;
        using var frameCancellation = playback
            ? CancellationTokenSource.CreateLinkedTokenSource(snapshot.CancellationToken, playbackToken)
            : null;
        if (!playback)
        {
            _mapLoadInFlight = true;
            MapViewer.SetLoading(true);
            UpdateMapAnimationPlayButton();
        }

        try
        {
            await _mapPreparation.RunAsync(token =>
            {
                token.ThrowIfCancellationRequested();
                if (tiles is not null)
                {
                    return (Document: (MapDocument?)Level2DMapAdapter.CreateTiledDocument(
                        domain, occurrence, source.Layers, layer, tiles, tileWidth, tileHeight, overlay),
                        AnimationPixels: (byte[]?)null);
                }
                Level2DRender? render;
                lock (_mapRenderGate)
                {
                    token.ThrowIfCancellationRequested();
                    render = source switch
                    {
                        HandsetLevel2DSource handset when milliseconds is { } time => handset.RenderAtTime(layer, time, token),
                        HandsetLevel2DSource handset => handset.Render(layer, camera, token),
                        GbcLevel2DSource gbc => gbc.Render(layer, token),
                        _ => source.Render(layer)
                    };
                }
                token.ThrowIfCancellationRequested();
                var pixels = milliseconds.HasValue ? render?.Rgba : null;
                var document = pixels is not null && ReferenceEquals(previousAnimationPixels, pixels)
                    ? null
                    : Level2DMapAdapter.CreateDocument(domain, occurrence, source.Layers, layer, render, overlay);
                return (Document: document, AnimationPixels: pixels);
            }, result =>
            {
                if (!IsMapCurrent(generation) || request != _mapRenderGeneration || layer != _level2DLayer ||
                    playbackToken.IsCancellationRequested)
                {
                    return;
                }

                if (result.Document is { } document)
                {
                    RememberMapView();
                    MapViewer.SetDocument(document, preserveView: true, sourceCancellation: snapshot.CancellationToken);
                    if (_mapViews.TryGetValue(layer, out var view))
                    {
                        MapViewer.TrySetView(view.Center, view.Scale);
                    }
                }

                _mapCamera = camera;
                _mapAnimationMilliseconds = milliseconds;
                _mapAnimationPixels = result.AnimationPixels;
                if (!playback && MapViewer.Document is { } published)
                {
                    status.SetStatusResource(published.Layers.Any(static candidate => candidate.Rasters.Count > 0 || candidate.TileSource is not null)
                        ? "Levels.Map.Ready" : "Levels.Map.Empty", source.DisplayName, MapLayerCaption(layer),
                        published.Bounds.Width, published.Bounds.Height);
                }
            }, frameCancellation?.Token ?? snapshot.CancellationToken);
        }
        finally
        {
            if (!playback && IsMapCurrent(generation) && request == _mapRenderGeneration)
            {
                _mapLoadInFlight = false;
                MapViewer.SetLoading(false);
                UpdateMapAnimationPlayButton();
            }
        }
    }

    /// <summary>Retains one regional producer per layer under the exact original source snapshot.</summary>
    /// <param name="source">The immutable selected level's regional rendering adapter.</param>
    /// <param name="layer">The original requested picture kind.</param>
    /// <param name="snapshot">The same source generation that owns the current map domain.</param>
    /// <returns>A retained tiled producer, or null when the input lacks exact source ownership.</returns>
    /// <remarks>No pixels are decoded on the UI thread. Each tile acquires its own original input lease;
    /// clearing the map drains these producers before releasing the encompassing map lease.</remarks>
    private RegionalMapRasterTileSource? GetMapTileSource(ILevel2DRegionSource source, Level2DLayer layer,
        BrowserSnapshot snapshot)
    {
        if (!source.TryGetLayerSize(layer, out var width, out var height) ||
            _mapEntry?.SourceLifetime is not { } lifetime || !ReferenceEquals(lifetime.Snapshot, snapshot))
        {
            return null;
        }
        var key = (source, layer);
        if (_mapTileSources.TryGetValue(key, out var retained))
        {
            return retained;
        }
        var tiles = new RegionalMapRasterTileSource(width, height, snapshot.Generation,
            (left, top, regionWidth, regionHeight, destination, token) =>
                source.RenderRegion(layer, left, top, regionWidth, regionHeight, destination, token),
            () => lifetime.AcquireLease(), snapshot.CancellationToken);
        _mapTileSources.Add(key, tiles);
        return tiles;
    }

    /// <summary>Captures a live layer caption without retaining its source, document or selection.</summary>
    /// <param name="layer">The same layer admitted by the completed map request.</param>
    /// <returns>An existing localized resource argument, or the unchanged fallback label for an unknown kind.</returns>
    private static object MapLayerCaption(Level2DLayer layer) => layer switch
    {
        Level2DLayer.Art => new ResourceArgument("Levels.Layer.Art"),
        Level2DLayer.CollisionHeightfield => new ResourceArgument("Levels.Layer.CollisionHeightfield"),
        Level2DLayer.CollisionOverArt => new ResourceArgument("Levels.Layer.CollisionOverArt"),
        Level2DLayer.CollisionDiagnostic => new ResourceArgument("Levels.Layer.CollisionDiagnostic"),
        _ => Level2DViewPolicy.LayerLabel(layer)
    };

    /// <summary>Saves the displayed layer's session-only pan and zoom without assuming cross-layer registration.</summary>
    private void RememberMapView()
    {
        if (MapViewer.Document is { } document && MapViewer.ViewState is { } view &&
            Level2DMapAdapter.TryGetLayer(document.Coordinates.CellId, out var layer))
        {
            _mapViews[layer] = (view.Center, view.Scale);
        }
    }

    /// <summary>Checks exact selection and source authority before publishing asynchronous map work.</summary>
    /// <param name="generation">The map binding captured before preparation.</param>
    /// <returns>True while the same original row and uncanceled snapshot own presentation.</returns>
    private bool IsMapCurrent(long generation) => !_disposed && !_resettingBrowser &&
        _mapClearTask is not { IsCompleted: false } &&
        generation == _mapGeneration && ReferenceEquals(_mapEntry, _browser.SelectedEntry) &&
        _mapSnapshot is { } snapshot && ReferenceEquals(snapshot, _previewSnapshot) &&
        !snapshot.CancellationToken.IsCancellationRequested;

    /// <summary>Invalidates map publication and shares complete retirement with overlapping native clear requests.</summary>
    /// <returns>The marker published before callbacks, retained through preparation and both cleanup stages.</returns>
    /// <remarks>Every request invalidates generations immediately. A new map must await this complete clear and
    /// recheck its original selection/source authority before it acquires inputs.</remarks>
    private Task ClearTwoDimensionalAsync()
    {
        ++_mapGeneration;
        ++_mapRenderGeneration;
        StopMapAnimation();
        if (_mapClearTask is { IsCompleted: false } active)
        {
            return active;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mapClearTask = completion.Task;
        _ = CompleteTwoDimensionalRetirementAsync(completion);
        return completion.Task;
    }

    /// <summary>Captures only the retiring map, drains its users and retires all tile siblings before source leases.</summary>
    /// <param name="completion">The shared clear marker published before any cancellation or native callback.</param>
    /// <returns>Completion after publishing the original or aggregated retirement outcome.</returns>
    private async Task CompleteTwoDimensionalRetirementAsync(TaskCompletionSource completion)
    {
        try
        {
            if (_mapLease is { } lease)
            {
                _pendingMapLeaseAttempts.Add(_retiringMapLeases.Own(lease)!);
                _mapLease = null;
            }
            foreach (var tiles in _mapTileSources.Values)
            {
                _pendingMapTileAttempts.Add(_retiringMapTileSources.Own(tiles)!);
            }
            _mapTileSources.Clear();
            var tileAttempts = _pendingMapTileAttempts.ToArray();
            var leaseAttempts = _pendingMapLeaseAttempts.ToArray();
            var drain = _mapPreparation.CancelAndDrainAsync();
            ExceptionDispatchInfo? clearFailure = null;
            try
            {
                MapViewer.Clear();
                _level2D = null;
                MapStateSelector.Items.Clear();
                MapStateSelector.Visibility = Visibility.Collapsed;
                MapCameraFlyout.Hide();
                MapCameraButton.Visibility = Visibility.Collapsed;
                MapAnimationTimeFlyout.Hide();
                MapAnimationTimeButton.Visibility = Visibility.Collapsed;
                MapAnimationPlayButton.Visibility = Visibility.Collapsed;
                _mapLoadInFlight = false;
                _mapCamera = null;
                _mapAnimationMilliseconds = null;
                _mapAnimationPixels = null;
                _mapEntry = null;
                _mapSnapshot = null;
                _mapDomain = null;
                _mapOccurrence = null;
                _mapViews.Clear();
            }
            catch (Exception failure) { clearFailure = ExceptionDispatchInfo.Capture(failure); }
            try { await drain; }
            catch (Exception drainFailure)
            {
                if (clearFailure is not null)
                {
                    throw new AggregateException("Level map clearing and preparation retirement failed.",
                        clearFailure.SourceException, drainFailure);
                }
                throw;
            }
            clearFailure?.Throw();
            // Retry old failures only after the captured users drain and before any first attempt.
            // The complete shared clear blocks a newer map from entering either retirement registry.
            await RetireMapTileSourcesAsync(tileAttempts);
            await RetireMapLeasesAsync(leaseAttempts);
            completion.TrySetResult();
        }
        catch (Exception failure) { completion.TrySetException(failure); }
    }

    /// <summary>Visits old failed tile cleanup and every captured first attempt before allowing source release.</summary>
    /// <param name="attempts">Only first-attempt handles captured before cancellation and native callbacks.</param>
    /// <returns>Completion after all tile siblings settle, with failed owners retained by Shared for explicit retry.</returns>
    /// <exception cref="AggregateException">One or more tile producers still require cleanup.</exception>
    private async Task RetireMapTileSourcesAsync(IReadOnlyList<IAsyncDisposable> attempts)
    {
        List<Exception> failures = [];
        try { await _retiringMapTileSources.RetryFailedAsync(); }
        catch (Exception error) { failures.Add(error); }
        foreach (var attempt in attempts)
        {
            // Remove only when the first attempt begins; a failed preparation drain leaves this queue reachable.
            _pendingMapTileAttempts.Remove(attempt);
            try { await attempt.DisposeAsync(); }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Level map tile retirement failed.", failures);
        }
    }

    /// <summary>Visits captured source leases only after every captured tile producer retires successfully.</summary>
    /// <param name="attempts">Only first-attempt handles captured before the preparation drain.</param>
    /// <returns>Completion after old failed leases and all captured first attempts settle.</returns>
    /// <exception cref="AggregateException">One or more original leases remain retained for explicit retry.</exception>
    private async Task RetireMapLeasesAsync(IReadOnlyList<IAsyncDisposable> attempts)
    {
        List<Exception> failures = [];
        try { await _retiringMapLeases.RetryFailedAsync(); }
        catch (Exception error) { failures.Add(error); }
        foreach (var attempt in attempts)
        {
            _pendingMapLeaseAttempts.Remove(attempt);
            try { await attempt.DisposeAsync(); }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Level map source retirement failed.", failures);
        }
    }

    /// <summary>
    ///     Fill the projection picker and select isometric — a straight-down view
    ///     flattens every wall to nothing, which makes one building look like the next.
    /// </summary>
    private void InitialiseProjectionPickers()
    {
        _refillingDirections = true;
        foreach (var projection in Enum.GetValues<LevelExportProjection>())
        {
            ProjectionCombo.Items.Add(new ComboBoxItem
            {
                Content = LevelExportProjections.Label(projection),
                Tag = projection
            });
        }

        ProjectionCombo.SelectedIndex = (int)LevelExportProjection.Isometric;
        _refillingDirections = false;
        RefillDirections();
    }

    /// <summary>
    ///     Rebuilds choices for the current projection and selects the first direction.
    ///     New captions use the window's localization owner; later language changes update them in place.
    /// </summary>
    private void RefillDirections()
    {
        _refillingDirections = true;
        DirectionCombo.Items.Clear();
        foreach (var view in LevelExportProjections.Directions(SelectedProjection))
        {
            var choice = new ComboBoxItem { Content = view.Label, Tag = view };
            _localization?.BindChoice(choice, $"Levels.Render.Direction{view.StemSuffix}");
            DirectionCombo.Items.Add(choice);
        }

        DirectionCombo.SelectedIndex = 0;
        _refillingDirections = false;
        UpdateOutputSizeText();
    }

    private void ProjectionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refillingDirections || DirectionCombo == null)
        {
            return;
        }

        RefillDirections();
    }

    private void DirectionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refillingDirections)
        {
            return;
        }

        UpdateOutputSizeText();
    }

    private void RenderSizeBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (OutputSizeText == null)
        {
            return;
        }

        UpdateOutputSizeText();
    }

    /// <summary>Names the chosen direction's camera angles under the render settings, as the gallery's note does.</summary>
    private void UpdateOutputSizeText()
    {
        if (OutputSizeText == null)
        {
            return;
        }

        var view = SelectedDirection;
        Localization.Bind(OutputSizeText, TextBlock.TextProperty, "Levels.Render.Angles", view.Azimuth, view.Elevation);
    }

    private void ExportFormatCheckbox_Changed(object sender, RoutedEventArgs e)
    {
        if (ConvertButton == null)
        {
            return;
        }

        UpdateUiState();
    }

    /// <summary>Initializes a recycled list checkbox without changing its original entry.</summary>
    /// <param name="sender">The loaded checkbox in the shared gallery's list template.</param>
    /// <param name="args">The completed load notification.</param>
    private void FileCheckbox_Loaded(object sender, RoutedEventArgs args)
    {
        if (!_disposed && sender is CheckBox check)
        {
            LevelsGallery.InitializeExportCheck(check);
        }
    }

    /// <summary>Applies one explicit export check independently of preview focus.</summary>
    /// <param name="sender">The checkbox activated by the user.</param>
    /// <param name="args">The completed click notification.</param>
    private void FileCheckbox_Click(object sender, RoutedEventArgs args)
    {
        if (!_disposed && sender is CheckBox check)
        {
            LevelsGallery.ApplyExportCheck(check);
        }
    }

    private void FilesSelectAll_Click(object sender, RoutedEventArgs e) => _browser.CheckVisible(true);

    private void FilesSelectNone_Click(object sender, RoutedEventArgs e) => _browser.CheckVisible(false);

    // ---- Preview ----

    private void Browser_PreviewRequested(object? sender, MeshFileEntry? entry)
    {
        if (_disposed || _resettingBrowser)
        {
            return;
        }
        UpdateAssetLink(entry);
        var generation = ++_previewGeneration;
        StartBrowserTask(() => PreviewSelectionAsync(entry, generation), () => IsPreviewCurrent(entry, generation));
    }

    /// <summary>Changes the central preview only for the adapter's exact current original entry.</summary>
    /// <param name="entry">The retained original selection, or null to clear the preview.</param>
    /// <param name="generation">The captured selection generation.</param>
    /// <returns>Completion after current selection presentation or retirement.</returns>
    private async Task PreviewSelectionAsync(MeshFileEntry? entry, long generation)
    {
        if (!IsPreviewCurrent(entry, generation))
        {
            return;
        }
        if (!ReferenceEquals(entry, _visibilityEntry))
        {
            _visibilityEntry = entry;
            _visibilityOverrides.Clear();
            PopulateVisibilityGroups(null);
        }

        if (entry == null)
        {
            UpdateDisplaySettingsVisibility(null);
            await BindTwoDimensionalSourceAsync(null, generation);
            if (!IsPreviewCurrent(entry, generation))
            {
                return;
            }
            await ModelViewer.SetLightingModeAsync("day");
            if (!IsPreviewCurrent(entry, generation))
            {
                return;
            }
            await Preview.ClearAsync();
            if (IsPreviewCurrent(entry, generation))
            {
                UpdateRenderButtons();
            }
            return;
        }

        UpdateDisplaySettingsVisibility(entry);
        await BindTwoDimensionalSourceAsync(entry, generation);
        if (!IsPreviewCurrent(entry, generation))
        {
            return;
        }
        if (entry.IsImageOnlyLevel)
        {
            PopulateVisibilityGroups(null);
            if (_preview != null)
            {
                await _preview.ClearAsync();
            }

            if (IsPreviewCurrent(entry, generation))
            {
                UpdateUiState();
            }
            return;
        }

        await ModelViewer.SetLightingModeAsync(
            entry.IsPakWorldzone ? GetSelectedPreviewLightingMode() : "day");
        if (!IsPreviewCurrent(entry, generation))
        {
            return;
        }
        await Preview.InitializeAsync();
        if (!IsPreviewCurrent(entry, generation))
        {
            return;
        }
        await ReloadPreviewAsync(entry, preserveCamera: false);
    }

    /// <summary>Rejects late selection continuations while preserving focus hidden by filters or view changes.</summary>
    /// <param name="entry">The captured original selection.</param>
    /// <param name="generation">The captured selection generation.</param>
    /// <returns>Whether the callback still owns central preview updates.</returns>
    private bool IsPreviewCurrent(MeshFileEntry? entry, long generation) => !_disposed && !_resettingBrowser &&
        generation == _previewGeneration && ReferenceEquals(_browser.SelectedEntry, entry);

    /// <summary>
    ///     Rebuild the preview for one entry with the current worldzone lighting
    ///     and level-object settings, then refresh the visibility list from it.
    /// </summary>
    private async Task ReloadPreviewAsync(MeshFileEntry entry, bool preserveCamera)
    {
        if (_disposed || entry.IsImageOnlyLevel || !ReferenceEquals(_browser.SelectedEntry, entry))
        {
            return;
        }

        var groups = await Preview.LoadPreviewAsync(
            entry,
            PreviewTimeFor(entry),
            _visibilityOverrides.Count == 0 ? null : _visibilityOverrides,
            preserveCamera,
            ShouldIncludeLevelObjectsInPreview(),
            includeCollisionOverlay: ShouldIncludeCollisionOverlayInPreview());
        if (!_disposed && groups != null && ReferenceEquals(_browser.SelectedEntry, entry))
        {
            PopulateVisibilityGroups(groups);
        }

        UpdateRenderButtons();
    }

    private void PopulateVisibilityGroups(IReadOnlyList<ModelVisibilityGroup>? groups)
    {
        VisibilityGroupsList.ItemsSource = null;
        // A level's own groups join the Scene section; a level without groups adds nothing to it.
        if (groups is not { Count: > 0 })
        {
            return;
        }

        var checkboxes = new List<CheckBox>();
        foreach (var group in groups)
        {
            var box = new CheckBox
            {
                MinWidth = 0,
                Content = group.Label,
                IsChecked = _visibilityOverrides.TryGetValue(group.Id, out var on)
                    ? on
                    : group.DefaultEnabled,
                Tag = group.Id
            };
            box.Click += VisibilityGroupCheckbox_Click;
            checkboxes.Add(box);
        }

        VisibilityGroupsList.ItemsSource = checkboxes;
    }

    private async void VisibilityGroupCheckbox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string key } box || _visibilityEntry == null)
        {
            return;
        }

        _visibilityOverrides[key] = box.IsChecked == true;

        await ReloadPreviewAsync(_visibilityEntry, preserveCamera: true);
    }

    // ---- Export ----

    private async void Convert_Click(object sender, RoutedEventArgs e) => await _exportWorkflow.RunAsync(ExportCheckedLevelsAsync);

    /// <summary>Captures the checked levels and workflow options before choosing the output directory.</summary>
    private async Task ExportCheckedLevelsAsync()
    {
        var status = ExportStatus;
        var entries = _items.Where(i => i is { IsChecked: true, IsImageOnlyLevel: false }).ToList();
        if (entries.Count == 0)
        {
            return;
        }

        var format = SelectedOutputFormat();
        if (format == null)
        {
            return;
        }

        if (!TryGetWorldzoneScale(entries, out var worldzoneScale))
        {
            status.SetStatusResource("Levels.Export.InvalidWorldzoneScale");
            return;
        }

        var timeOfDay = GetSelectedExportWorldzoneTimeOfDay();
        var visibilityEntry = _visibilityEntry;
        var overrides = _visibilityOverrides.Count == 0
            ? null : new Dictionary<string, bool>(_visibilityOverrides, StringComparer.Ordinal);
        var includeLevelObjects = ShouldIncludeLevelObjectsInExport();
        var includeCollisionOverlay = ShouldIncludeCollisionOverlayInExport();
        var outputDir = await status.PickFolderAsync();
        if (_disposed || outputDir == null)
        {
            return;
        }

        await _batchRunner.ConvertAsync(
            entries, outputDir, timeOfDay, worldzoneScale, format.Value,
            visibilityEntry: visibilityEntry,
            visibilityOverrides: overrides,
            includeLevelObjects: includeLevelObjects,
            includeCollisionOverlay: includeCollisionOverlay);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _operationCoordinator.CancelCurrent();
    }

    private async void RenderPng_Click(object sender, RoutedEventArgs e) => await _exportWorkflow.RunAsync(RenderPngAsync);

    /// <summary>Captures the active layer or scene and render settings before destination selection.</summary>
    private async Task RenderPngAsync()
    {
        var status = ExportStatus;
        if (ShowingTwoDimensional)
        {
            await ExportTwoDimensionalAsync();
            return;
        }

        var view = SelectedDirection;
        var size = (int)Math.Clamp(RenderSizeBox.Value, 64, LevelExportProjections.MaxLongEdge);
        var azimuth = view.Azimuth;
        var elevation = view.Elevation;
        var checkedEntries = _items.Where(i => i is { IsChecked: true, IsImageOnlyLevel: false }).ToList();
        var selected = _browser.SelectedEntry;
        var overrides = !ReferenceEquals(_visibilityEntry, selected) || _visibilityOverrides.Count == 0
            ? null : new Dictionary<string, bool>(_visibilityOverrides, StringComparer.Ordinal);
        var timeOfDay = GetSelectedExportWorldzoneTimeOfDay();
        var includeLevelObjects = ShouldIncludeLevelObjectsInExport();
        var includeCollisionOverlay = ShouldIncludeCollisionOverlayInExport();

        IEnumerable<MeshFileEntry> scope = checkedEntries;
        if (checkedEntries.Count <= 1 && selected != null)
        {
            scope = [selected];
        }

        if (!TryGetWorldzoneScale(scope, out var worldzoneScale))
        {
            status.SetStatusResource("Levels.Export.InvalidWorldzoneScale");
            return;
        }

        if (checkedEntries.Count > 1)
        {
            var outputDir = await status.PickFolderAsync();
            if (_disposed || outputDir == null)
            {
                return;
            }

            await _batchRunner.RenderPngBatchAsync(
                checkedEntries, outputDir, size, azimuth, elevation, false,
                timeOfDay, worldzoneScale, selected, overrides,
                includeLevelObjects: includeLevelObjects,
                includeCollisionOverlay: includeCollisionOverlay);
            return;
        }

        var entry = selected ?? checkedEntries.FirstOrDefault();
        if (entry == null)
        {
            return;
        }

        var stem = MeshConverterTabFileScanner.StripCompoundExtension(entry.FileName)
                   + view.StemSuffix;
        var requiresEntryRebuild = (entry.IsRwBsp && !includeLevelObjects) || MeshGuiRenderPolicy.RequiresEntryRebuild(
            entry.IsPakWorldzone, entry.HasSupportedLevelObjectCompanion,
            entry.SupportsExplicitXbxSkeleton, entry.HasSupportedCollisionOverlayCompanion);
        var previewGlb = !requiresEntryRebuild && !entry.IsDownhillJamCourse &&
            ReferenceEquals(entry, selected) && _preview is not null
            ? await _preview.GetCaptureGlbAsync() : null;
        if (_disposed)
        {
            return;
        }
        var target = await status.PickSaveFileAsync(
            Path.GetFileName(stem), "PNG image", [".png"], CancellationToken.None);
        if (_disposed || target == null)
        {
            return;
        }

        var dir = Path.GetDirectoryName(target) ?? ".";
        var saveStem = Path.GetFileNameWithoutExtension(target);

        if (previewGlb is not { Length: > 0 } glb)
        {
            await _batchRunner.RenderPngEntryAsync(
                entry, dir, saveStem, size, azimuth, elevation, false,
                timeOfDay, worldzoneScale, overrides,
                includeLevelObjects: includeLevelObjects,
                includeCollisionOverlay: includeCollisionOverlay);
            return;
        }

        await _batchRunner.RenderPngSingleAsync(glb, dir, saveStem, size, azimuth, elevation, false);
    }

    /// <summary>
    ///     Write the 2D layer currently on screen, at its native resolution.
    /// </summary>
    /// <remarks>
    ///     No scaling: the art has one true size and upscaling it would invent
    ///     detail the cartridge never had. The checkerboard the preview draws behind
    ///     transparency is a viewing aid and is not baked in.
    /// </remarks>
    private async Task ExportTwoDimensionalAsync()
    {
        var status = ExportStatus;
        if (_level2D is not { } source || !IsMapCurrent(_mapGeneration))
        {
            return;
        }

        StopMapAnimation();
        var selectedLayer = _level2DLayer;
        var selectedCamera = _mapCamera;
        var selectedMilliseconds = _mapAnimationMilliseconds;
        var selectedEntry = _browser.SelectedEntry;

        if (selectedEntry is MeshFileEntry { IsImageOnlyLevel: true } imageEntry)
        {
            await using var lease = imageEntry.SourceLifetime?.AcquireLease();
            var layer = selectedLayer;
            var stemName = source is GbcLevel2DSource gbc
                ? gbc.EntryName[..^GbcLevel2DSource.EntrySuffix.Length]
                : source.DisplayName;
            var imageStem = stemName + Level2DViewPolicy.LayerStemSuffix(layer);
            var imageTarget = await status.PickSaveFileAsync(
                Path.GetFileName(imageStem), "PNG image", [".png"], CancellationToken.None);
            if (_disposed || imageTarget == null)
            {
                return;
            }

            var operation = _operationCoordinator.BeginResource("Progress.LevelExportingPng", indeterminate: true);
            try
            {
                var size = await Task.Run(() =>
                {
                    lock (_mapRenderGate)
                    {
                        return ImageLevelExport.WritePng(imageEntry, source, layer, imageTarget, selectedCamera,
                            selectedMilliseconds, operation.Token);
                    }
                }, operation.Token);
                operation.TrySetSuccessStatusResource("Levels.Export.ImageWritten",
                    size.Width, size.Height, Path.GetFileName(imageTarget));
            }
            catch (OperationCanceledException) when (operation.Token.IsCancellationRequested)
            {
                operation.SetStatusResource("Status.MeshExportCanceled");
            }
            catch (Exception ex)
            {
                operation.SetStatusResource("Status.MeshExportFailed", ex.Message);
            }
            finally
            {
                operation.Complete();
            }

            return;
        }

        var render = await Task.Run(() =>
        {
            lock (_mapRenderGate)
            {
                return source.Render(selectedLayer);
            }
        }, CancellationToken.None); // The admitted export owns its input independently of browsing cancellation.
        if (_disposed)
        {
            return;
        }
        if (render == null)
        {
            status.SetStatusResource("Levels.Export.EmptyView");
            return;
        }

        var stem = MeshConverterTabFileScanner.StripCompoundExtension(
                       selectedEntry is MeshFileEntry entry
                           ? entry.FileName
                           : source.DisplayName)
                   + Level2DViewPolicy.LayerStemSuffix(selectedLayer);

        var target = await status.PickSaveFileAsync(
            Path.GetFileName(stem), "PNG image", [".png"], CancellationToken.None);
        if (_disposed || target == null)
        {
            return;
        }

        var imageOperation = _operationCoordinator.BeginResource("Progress.LevelExportingPng", indeterminate: true);
        try
        {
            var image = render.Value;
            await Task.Run(() => ImageWriter.WritePng(target, image.Width, image.Height, image.Rgba), imageOperation.Token);
            imageOperation.TrySetSuccessStatusResource("Levels.Export.ImageWritten",
                image.Width, image.Height, Path.GetFileName(target));
        }
        catch (OperationCanceledException) when (imageOperation.Token.IsCancellationRequested)
        {
            imageOperation.SetStatusResource("Status.MeshExportCanceled");
        }
        catch (Exception ex)
        {
            imageOperation.SetStatusResource("Status.MeshExportFailed", ex.Message);
        }
        finally
        {
            imageOperation.Complete();
        }
    }
}

/// <summary>
///     The search box and the Details and Thumbnails tabs over the level table, as the Maps page of the Control
///     Gallery draws them.
/// </summary>
/// <remarks>
///     Shared's <see cref="BrowserFilterToolbar" /> draws icon buttons, a size slider and a Filters menu over a table;
///     the Maps page shows only the search and the two named tabs. The browser's type filter is kept but not shown: the
///     search also matches a level's format. The chosen view is saved as the toolbar saves it.
/// </remarks>
internal sealed class LevelListHeader : IGalleryFilterHeader
{
    private readonly TextBox _search = new();
    private readonly SelectorBarItem _details;
    private readonly SelectorBarItem _thumbnails;
    private readonly SelectorBar _views;
    private ThumbnailGallery? _gallery;
    private BrowserViewSettings? _settings;
    private Task _saving = Task.CompletedTask;
    private int _choices;
    private bool _syncing;
    private bool _disposed;

    /// <summary>Creates the search box and the tabs; they show the gallery's view once connected.</summary>
    internal LevelListHeader()
    {
        var resources = Application.Current.Resources;
        _details = new SelectorBarItem { Style = (Style)resources["ExploreChoiceStyle"] };
        _thumbnails = new SelectorBarItem { Style = (Style)resources["ExploreChoiceStyle"] };
        _views = new SelectorBar { Style = (Style)resources["WorkspacePanelTabsStyle"], Padding = new Thickness(0) };
        _views.Items.Add(_details);
        _views.Items.Add(_thumbnails);
        _views.SelectedItem = _details;
        AutomationProperties.SetAutomationId(_search, "Levels.Search");
        AutomationProperties.SetAutomationId(_views, "Levels.ViewMode");
        AutomationProperties.SetAutomationId(_details, "Levels.ViewMode.Details");
        AutomationProperties.SetAutomationId(_thumbnails, "Levels.ViewMode.Thumbnails");
        View = new StackPanel { Spacing = 8, Padding = new Thickness(12, 8, 12, 8), Children = { _search, _views } };
        _search.TextChanged += OnSearchTextChanged;
        _views.SelectionChanged += OnViewChosen;
    }

    /// <summary>The search box over the tabs, for the list's first row.</summary>
    internal FrameworkElement View { get; }

    /// <inheritdoc />
    public string Query
    {
        get => _search.Text;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentNullException.ThrowIfNull(value);
            _search.Text = value;
        }
    }

    /// <inheritdoc />
    /// <remarks>Retained for its owner; the Maps page shows no Filters menu.</remarks>
    public UIElement? Filters { get; set; }

    /// <inheritdoc />
    public event EventHandler? SearchChanged;

    /// <inheritdoc />
    public event EventHandler<Exception>? SettingsFailed;

    /// <inheritdoc />
    public async Task InitializeAsync(ThumbnailGallery gallery, LocalizationController localization,
        BrowserViewSettings? settings = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(gallery);
        ArgumentNullException.ThrowIfNull(localization);
        if (_gallery is not null)
        {
            throw new InvalidOperationException("The level list header is already connected.");
        }

        _gallery = gallery;
        _settings = settings;
        localization.Bind(_search, TextBox.PlaceholderTextProperty, "Levels.Search");
        localization.Bind(_search, AutomationProperties.NameProperty, "Levels.Search");
        Localization.SetContext(_details, localization);
        Localization.SetContext(_thumbnails, localization);
        Localization.BindShared(_details, SelectorBarItem.TextProperty, "Browser.View.Details");
        Localization.BindShared(_thumbnails, SelectorBarItem.TextProperty, "Browser.View.ThumbnailsLabel");
        gallery.ViewModeChanged += OnGalleryViewModeChanged;
        ShowMode(gallery.ViewMode);
        if (settings is null)
        {
            return;
        }

        var choices = _choices;
        try
        {
            var saved = await settings.LoadAsync(gallery.ViewMode);
            if (!_disposed && choices == _choices)
            {
                gallery.ViewMode = saved;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            if (!_disposed)
            {
                SettingsFailed?.Invoke(this, error);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _search.TextChanged -= OnSearchTextChanged;
        _views.SelectionChanged -= OnViewChosen;
        if (_gallery is { } gallery)
        {
            gallery.ViewModeChanged -= OnGalleryViewModeChanged;
        }

        SearchChanged = null;
        await _saving;
        SettingsFailed = null;
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs args)
    {
        if (!_disposed)
        {
            SearchChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Applies a tab the user chose and saves it after earlier choices.</summary>
    private void OnViewChosen(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_syncing || _disposed || _gallery is not { } gallery)
        {
            return;
        }

        var mode = ReferenceEquals(_views.SelectedItem, _thumbnails) ? BrowserViewMode.Thumbnails : BrowserViewMode.List;
        if (gallery.ViewMode == mode)
        {
            return;
        }

        _choices++;
        gallery.ViewMode = mode;
        if (_settings is { } settings)
        {
            _saving = SaveAfterAsync(_saving, settings, mode);
        }
    }

    private async Task SaveAfterAsync(Task earlier, BrowserViewSettings settings, BrowserViewMode mode)
    {
        await earlier;
        try
        {
            await settings.SaveAsync(mode);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            if (!_disposed)
            {
                SettingsFailed?.Invoke(this, error);
            }
        }
    }

    private void OnGalleryViewModeChanged(object? sender, EventArgs args)
    {
        if (_gallery is { } gallery)
        {
            ShowMode(gallery.ViewMode);
        }
    }

    private void ShowMode(BrowserViewMode mode)
    {
        _syncing = true;
        try
        {
            _views.SelectedItem = mode == BrowserViewMode.Thumbnails ? _thumbnails : _details;
        }
        finally
        {
            _syncing = false;
        }
    }
}
