using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.WinUI.Direct3D12;
using Slfx77.Multitool.WinUI.Workflows;
using Slfx77.Multitool.Core.Media;
using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.Settings;

namespace NeversoftMultitool;

/// <summary>
///     Merged mesh + character tab: one file list (with batch checkboxes), one
///     3D viewer, and a tabbed right panel (Animations / Display Settings / Export).
///     Selecting a skinned character resolves its skeleton and populates the
///     Animations pane; everything else previews statically.
/// </summary>
public sealed partial class MeshConverterTab : UserControl, IDisposable, IAsyncDisposable
{
    // ─── Blender availability (drives the Blend export controls) ─────────

    private const string BlenderMissingTooltip =
        "Blender installation not found. Please install Blender 3.2+ to enable " +
        "Blender exporting. If Blender is installed, please indicate the install " +
        "location in the Settings pane.";

    private const MeshScanSlice Slice = MeshScanSlice.Models;

    private readonly MeshConverterTabAnimationExporter _animExporter;
    private readonly MeshConverterTabAnimationPanel _animPanel;
    private readonly MeshConverterTabBatchRunner _batchRunner;
    private readonly ObservableCollection<MeshFileEntry> _items = [];
    private readonly MeshBrowserPresentation _browser;
    private readonly Button _noTree = new();
    private readonly J2meRiderPosePreview _j2meRiderPreview;
    private readonly HashSet<Task> _browserTasks = [];
    private readonly MeshConverterTabOperationCoordinator _operationCoordinator;
    private readonly MeshExportWorkflow _exportWorkflow;
    private ScopedWindowWorkflowServices? _status;
    private ScopedWindowWorkflowServices? _paneStatus;
    private IExploreSourceActions? _sourceActions;
    private bool _previewArchive;
    private ScopedWindowWorkflowServices? _exportStatus;
    private readonly List<Exception> _nonRetryableDisposalFailures = [];

    // One scan serves both 3D tabs; this one renders its own slice of it.
    // Levels live in the Levels tab, and the two slices are exact complements,
    // so a row can never appear in both lists bound to the same mutable entry.
    private MeshTabScanSession? _scan;

    private readonly Dictionary<string, bool> _visibilityOverrides =
        new(StringComparer.Ordinal);

    private bool _blendExportAvailable = true;
    private long _browserGeneration;
    private long _previewGeneration;
    private bool _resettingBrowser;
    private Exception? _browserDisposalFailure;
    private bool _disposed;
    private Task? _disposeTask;
    private Exception? _scanDisposalFailure;
    private Exception? _previewDisposalFailure;
    private Exception? _animationDisposalFailure;
    private bool _animationRetirementDeferred;
    private MeshConverterTabPreview? _preview;
    private BrowserSnapshot? _previewSnapshot;
    private readonly long _previewVisibilityToken;
    private bool _suppressAnimationSelectionChanged;
    private readonly MeshPreviewAdmission<AnimationListEntry> _animationAdmission = new();
    private MeshFileEntry? _visibilityEntry;
    private long _xbxSkeletonGeneration;
    private CancellationTokenSource? _xbxSkeletonLoadCts;
    private MeshFileEntry? _xbxSkeletonPreviewEntry;
    private XbxSkeletonSelection? _xbxSkeletonPreviewSelection;

    /// <summary>Creates retained model tools and routes export failures through the admitted workflow status owner.</summary>
    public MeshConverterTab()
    {
        InitializeComponent();
        _previewVisibilityToken = RegisterPropertyChangedCallback(VisibilityProperty,
            static (owner, _) => ((MeshConverterTab)owner).UpdatePreviewActivity());
        _browser = new MeshBrowserPresentation(FilesGallery, FilesSearchToolbar, FilesCacheActions,
            FilesTableHost, "Models", ReportBrowserFailure);
        _browser.PreviewRequested += Browser_PreviewRequested;
        _browser.ChecksChanged += Browser_ChecksChanged;
        _j2meRiderPreview = new J2meRiderPosePreview(PgRiderControls, PgRiderClip, PgRiderKey, PgRiderPhase, PgRiderMirror,
            PgRiderPlayPause, PgRiderUnavailable, SkaterSelectPortrait, StartBrowserTask, UpdateRenderButtons);

        _animPanel = new MeshConverterTabAnimationPanel(
            AnimDiscoveryStatusText,
            AnimSourceRigControls,
            AnimSourceRigText,
            ChooseAnimSourceRigButton,
            ChooseAnimArchiveSourceRigButton,
            ClearAnimSourceRigButton,
            AddAnimFolderButton,
            AddAnimArchiveButton,
            ConvertGlbButton,
            ConvertBlendButton,
            AnimBankControls,
            ShowAllAnimsCheckBox,
            OneShotCheckBox,
            AnimFilterCombo,
            () => _blendExportAvailable);
        AnimationListView.ItemsSource = _animPanel.Animations;

        // Selected in code (like PanelSelector below) so the initial
        // SelectionChanged can't fire before _animPanel exists.
        AnimFilterCombo.SelectedIndex = 0;

        RefreshBlendExportAvailability();
        UserSettings.Changed += OnUserSettingsChanged;

        _operationCoordinator = new MeshConverterTabOperationCoordinator(
            ConversionProgress, ConversionStatusText, ConvertButton, CancelButton, () => ExportStatus,
            ConversionDiagnosticsButton, ConversionDiagnosticsDetails, ConversionDiagnosticsPages);
        _exportWorkflow = new MeshExportWorkflow(
            AcquireExportSourceLease,
            UpdateUiState, error => ExportStatus.SetStatusResource("Status.MeshExportFailed", error.Message),
            _operationCoordinator.Dispose);
        _animExporter = new MeshConverterTabAnimationExporter(
            _operationCoordinator,
            _animPanel.AcquireSourceLeasesAsync,
            () => _disposed, () => ExportStatus, _exportWorkflow.CaptureInputFailure);
        _batchRunner = new MeshConverterTabBatchRunner(_operationCoordinator, DispatcherQueue,
            _exportWorkflow.CaptureInputFailure);

        ModelViewer.ModelLoaded += ModelViewer_ModelLoaded;

        // The displayed view's Save image command sits with the other renders, not above the picture.
        NativeCaptureHost.Content = NativeModelHost.RenderControls.DetachCaptureCommand();

        // Selected here rather than in XAML so SelectionChanged can't fire
        // mid-InitializeComponent against not-yet-created elements.
        PanelSelector.SelectedItem = ExportPanelItem;
    }

    /// <summary>Borrows the window's bounded thumbnail cache for model artwork.</summary>
    internal void ConfigureThumbnailCache(ApplicationThumbnailCache cache)
    {
        _browser.ConfigureThumbnailCache(cache);
    }

    /// <summary>Initializes retained layout and browser preferences with the same borrowed window localization.</summary>
    /// <param name="localization">The window display owner, retained until this pane is disposed.</param>
    /// <returns>Completion of the existing browser preference initialization.</returns>
    internal Task InitializeBrowserAsync(LocalizationController localization)
    {
        localization.Bind(RenderAzimuthBox, NumberBox.PlaceholderTextProperty, "UI.Auto");
        // Models are grouped by container in the gallery, so the layout's tree pane stays hidden.
        ModelsWorkspace.UseTreeToolbarButton(_noTree);
        ModelsWorkspace.Initialize(localization, null, "Models");
        ModelsWorkspace.TreePanel.SetCollapsed(true);
        var selectVisible = FilesSearchToolbar.Results.SelectVisible;
        selectVisible.Visibility = Visibility.Visible;
        localization.Bind(selectVisible, ContentControl.ContentProperty, "Models.SelectVisible");
        AutomationProperties.SetAutomationId(selectVisible, "Models.CheckVisible");
        selectVisible.Click += SelectVisible_Click;
        RefreshSelectVisible();
        Localization.SetContext(ConversionDiagnosticsDetails, localization);
        return _browser.InitializeAsync(localization);
    }

    /// <summary>Constrains the native diagnostics flyout to the current window without clipping long warning text.</summary>
    /// <param name="sender">The retained native flyout.</param>
    /// <param name="args">The opening notification, including keyboard activation.</param>
    private void ConversionDiagnosticsFlyout_Opening(object sender, object args)
    {
        var available = XamlRoot?.Size.Width ?? ActualWidth;
        ConversionDiagnosticsHost.Width = Math.Max(0, Math.Min(560, available - 48));
    }

    /// <summary>Changes the bounded diagnostics page through its existing retained presentation owner.</summary>
    /// <param name="sender">The native page selector, including keyboard selection changes.</param>
    /// <param name="args">The original native selection notification.</param>
    private void ConversionDiagnosticsPages_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        try { _operationCoordinator?.SelectDiagnosticsPage(); }
        catch (Exception failure) { ReportBrowserFailure(failure); }
    }

    /// <summary>Updates export availability while retaining the selected preview.</summary>
    private void Browser_ChecksChanged(object? sender, EventArgs args)
    {
        UpdateUiState();
        RefreshSelectVisible();
    }

    /// <summary>Shows whether the visible models are all, some or none checked.</summary>
    private void RefreshSelectVisible()
    {
        var selectVisible = FilesSearchToolbar.Results.SelectVisible;
        selectVisible.IsChecked = _browser.VisibleCheckState;
        selectVisible.IsEnabled = _browser.HasVisible;
    }

    /// <summary>Checks every visible model, or clears them when all were checked.</summary>
    private void SelectVisible_Click(object sender, RoutedEventArgs args) =>
        _browser.CheckVisible(_browser.VisibleCheckState != true);

    /// <summary>Reports browser failures through the existing status and diagnostic services.</summary>
    private void ReportBrowserFailure(Exception error)
    {
        System.Diagnostics.Trace.TraceError("Model browser failed: {0}", error);
        _paneStatus?.SetStatusResource("MeshBrowser.Failed", error.Message);
    }

    /// <summary>Gets the immutable scope supplied for new source-dependent actions.</summary>
    private ScopedWindowWorkflowServices Status => _status ??
        throw new InvalidOperationException("Workflow status has not been configured.");

    /// <summary>Gets the scope retained when the existing export owner admitted its current action.</summary>
    private ScopedWindowWorkflowServices ExportStatus => _exportStatus ?? Status;

    /// <summary>Hosts the window's retained dependency options beside model export without replacing pane state.</summary>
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
            throw new InvalidOperationException("The model pane cannot replace its retained dependency options.");
        }
        WorkflowDependenciesHost.Content ??= content;
    }

    /// <summary>Borrows the existing window source commands without acquiring another source owner.</summary>
    /// <param name="sourceActions">The source command admission supplied by the owning Explore workspace.</param>
    /// <exception cref="ArgumentNullException">The borrowed source commands are null.</exception>
    /// <exception cref="ObjectDisposedException">The pane has begun retirement.</exception>
    /// <exception cref="InvalidOperationException">Another window attempts to replace the source command owner.</exception>
    internal void ConfigureSourceActions(IExploreSourceActions sourceActions)
    {
        ArgumentNullException.ThrowIfNull(sourceActions);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_sourceActions is not null && !ReferenceEquals(_sourceActions, sourceActions))
        {
            throw new InvalidOperationException("The mesh pane cannot change its window source owner.");
        }
        _sourceActions = sourceActions;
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
        _animPanel.ConfigureWindowServices(_paneStatus);
        _preview?.ConfigureStatus(_status);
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

    /// <summary>Injects the existing window's graphics and presentation services into the retained model preview.</summary>
    /// <param name="graphics">The window graphics owner, released only after this pane retires.</param>
    /// <param name="window">The owning window's localization, status and diagnostics.</param>
    internal void ConfigureNativePreview(Direct3D12Graphics graphics, IWindowWorkflowServices window)
    {
        if (_preview is not null)
        {
            throw new InvalidOperationException("Model preview is already configured.");
        }
        _preview = new MeshConverterTabPreview(ModelViewer, NativeModelHost, graphics, window,
            () => _previewSnapshot, OriginalHardwareOptions, RevealPreviewSource);
        _preview.ConfigurePlacedModels(NativePlacedModelHost, NativePlacedModelSettings, graphics, window);
        _preview.ConfigureStatus(Status);
        _preview.PreviewChanged += ModelViewer_ModelLoaded;
        UpdatePreviewActivity();
    }

    /// <summary>Reveals the selected preview's original row without changing checks, selection or the mounted renderer.</summary>
    /// <param name="entry">The exact retained catalog entry authorized by the native preview's current inspection.</param>
    private void RevealPreviewSource(MeshFileEntry entry)
    {
        var snapshot = _previewSnapshot;
        if (_disposed || snapshot is null || snapshot.CancellationToken.IsCancellationRequested ||
            !ReferenceEquals(_browser.SelectedEntry, entry) ||
            !_items.Any(item => ReferenceEquals(item, entry)))
        {
            return;
        }
        _browser.Reveal(entry);
    }

    /// <summary>Binds source identity even when Levels already populated the shared mesh catalog.</summary>
    /// <param name="snapshot">The existing window source, never a newly created session.</param>
    /// <param name="archive">Whether catalog status names the retained archive.</param>
    internal void BindPreviewSource(BrowserSnapshot? snapshot, bool archive)
    {
        _previewSnapshot = snapshot;
        _previewArchive = archive;
    }

    /// <summary>Stops the native presentation when navigation hides this retained pane.</summary>
    private void UpdatePreviewActivity()
    {
        var active = !_disposed && Visibility == Visibility.Visible;
        try
        {
            if (!active)
            {
                _j2meRiderPreview?.PausePlayback();
                ConversionDiagnosticsButton.Flyout?.Hide();
            }
        }
        finally
        {
            _preview?.SetPresentationActive(!_disposed && Visibility == Visibility.Visible);
        }
    }

    /// <summary>Whether the window can safely release the graphics borrowed by this pane.</summary>
    internal bool NativeResourcesRetired => _preview?.NativeResourcesRetired != false;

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
        ClearSkaterSelectPortrait();
        _animationAdmission.Clear();
        _resettingBrowser = true;
        _browserGeneration++;
        _previewGeneration++;
        List<Exception> failures = [];
        try
        {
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
            ResetVisibilityGroups(null);
            _animPanel.Reset(DocumentText.Resource("UI.SelectASkinnedCharacterToScanForAnimations"));
            UpdateUiState();
        }
        finally { _resettingBrowser = false; }
        if (failures.Count > 0)
        {
            throw new AggregateException("Model browser retirement failed.", failures);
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
            _animationAdmission.Clear();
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
        var exportRetired = true;
        try { await _exportWorkflow.DisposeAsync(); }
        catch (Exception error) { exportRetired = false; failures.Add(error); }
        if (_previewDisposalFailure is not null)
        {
            try
            {
                await _preview!.DisposeAsync();
                _previewDisposalFailure = null;
            }
            catch (Exception error) { _previewDisposalFailure = error; failures.Add(error); }
        }
        if (exportRetired && (_animationDisposalFailure is not null || _animationRetirementDeferred))
        {
            try
            {
                await _animPanel.DisposeAsync();
                _animationDisposalFailure = null;
                _animationRetirementDeferred = false;
            }
            catch (Exception error) { _animationDisposalFailure = error; failures.Add(error); }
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
        _browser.PreviewRequested -= Browser_PreviewRequested;
        _browser.ChecksChanged -= Browser_ChecksChanged;
        UserSettings.Changed -= OnUserSettingsChanged;
        ModelViewer.ModelLoaded -= ModelViewer_ModelLoaded;
        ClearSkaterSelectPortrait();
        UnregisterPropertyChangedCallback(VisibilityProperty, _previewVisibilityToken);
        if (_preview is not null)
        {
            _preview.PreviewChanged -= ModelViewer_ModelLoaded;
        }
        _xbxSkeletonGeneration++;
        try { CancelPendingXbxSkeletonLoad(); }
        catch (Exception error) { failures.Add(error); }
        if (_scan is not null)
        {
            _scan.Changed -= OnScanSessionChanged;
        }
        var previewDrain = _preview?.DisposeAsync() ?? ValueTask.CompletedTask;
        try { await _browser.DisposeAsync(); }
        catch (Exception error) { _browserDisposalFailure = error; }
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
        if (exportFailure is null)
        {
            try { await _animPanel.DisposeAsync(); }
            catch (Exception error) { _animationDisposalFailure = error; }
        }
        else
        {
            // A pending writer retains selected animation leases. Waiting for the panel here would wait
            // for a later workflow retry and prevent this retirement attempt from faulting or being retried.
            _animationRetirementDeferred = true;
        }
        FilesSearchToolbar.Results.SelectVisible.Click -= SelectVisible_Click;
        try { await ModelsWorkspace.DisposeAsync(); }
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
        if (_animationDisposalFailure is not null)
        {
            failures.Add(_animationDisposalFailure);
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

    // ─── Scanning ─────────────────────────────────────────────────────────

    /// <summary>Opens a source through the window's shared Explore session.</summary>
    private async void InputBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || _sourceActions is not { } commands || _paneStatus is not { } status)
        {
            return;
        }
        await commands.RunAsync(async () =>
        {
            if (_disposed) { return null; }
            var path = await status.PickFolderAsync();
            return _disposed || path is null ? null : new ExploreSourceRequest(path, false);
        });
    }

    /// <summary>Requires the exact Explore generation rather than reopening a path-only source.</summary>
    internal Task LoadExploreFolderAsync(string path) => LoadExploreFolderAsync(path, null);

    /// <summary>Loads the shared window catalog from its retained folder generation.</summary>
    internal Task LoadExploreFolderAsync(string path, BrowserSnapshot? snapshot) => LoadScanAsync(path, false, snapshot);

    /// <summary>Opens a source through the window's shared Explore session.</summary>
    private async void SelectArchive_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || _sourceActions is not { } commands || _paneStatus is not { } status)
        {
            return;
        }
        await commands.RunAsync(async () =>
        {
            if (_disposed) { return null; }
            var path = await status.PickFileAsync(
                [
                    ".ps2", ".ps3", ".psp", ".xen", ".ngc", ".pak", ".wad", ".pre", ".prx", ".pkr", ".z64", ".gba", ".nds",
                    ".gob", ".dz", ".dat",
                    ".jar", ".0", ".nav", ".wpc"
                ]);
            if (_disposed || path is null || Ps3ParkRows.IsOtherPs3File(path))
            {
                return null;
            }

            if ((Xbox360ParkRows.IsOtherXenFile(path) || path.EndsWith(".wpc", StringComparison.OrdinalIgnoreCase))
                && !QbNavigationMesh.IsCandidateFileName(path))
            {
                return null;
            }

            return new ExploreSourceRequest(path, true);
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
        if (_disposed)
        {
            return;
        }
        var scan = _scan ?? throw new InvalidOperationException("The mesh scan session is not bound.");
        _previewSnapshot = snapshot;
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
        var key = models switch
        {
            0 when levels == 0 => "MeshBrowser.Scan.Empty",
            0 => "Models.Scan.LevelsOnly",
            _ when levels == 0 => "Models.Scan.Found",
            _ => "Models.Scan.Mixed"
        };
        status.SetStatusResource(archiveName is null ? key : key + ".Archive", models, levels, archiveName);
    }


    // ─── I/O + shared UI state ────────────────────────────────────────────

    /// <summary>Updates checked export eligibility and retains a live localized caption for the complete checked batch.</summary>
    private void UpdateUiState()
    {
        var hasFiles = _items.Count > 0;
        var checkedCount = _items.Count(i => i.IsChecked && !i.IsArtworkOnlySkater);
        var hasFormat = ExportGlbCheckbox.IsChecked == true || ExportBlendCheckbox.IsChecked == true;

        EmptyStatePanel.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;
        FileListCard.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        // Conversion operates on every checked entry, including rows the
        // filename filter is hiding — the label calls those out instead of
        // letting the narrowed view misrepresent the batch.
        var hiddenChecked = _browser.Query.Length == 0
            ? 0
            : _items.Count(i => i.IsChecked && !i.IsArtworkOnlySkater && !_browser.MatchesFilter(i));
        var convertKey = (checkedCount, hiddenChecked > 0) switch
        {
            (0, true) => "Models.Convert.NoneHidden",
            (1, true) => "Models.Convert.OneHidden",
            (_, true) => "Models.Convert.ManyHidden",
            (0, false) => "UI.ConvertFiles",
            (1, false) => "Models.Convert.One",
            _ => "Models.Convert.Many"
        };
        Localization.Bind(ConvertButton, Button.ContentProperty, convertKey, checkedCount, hiddenChecked);
        ConvertButton.IsEnabled = !_disposed && _exportWorkflow?.IsBusy != true && checkedCount > 0 && hasFormat;
        UpdateAnimationExportOption(checkedCount);
        UpdateRenderButtons();
    }

    /// <summary>
    ///     A scan finished — in this tab or the other one. Refill from the shared
    ///     session and re-run the full UI state pass, not just the list: the
    ///     Convert/Render buttons, the worldzone sections and the selection all
    ///     depend on what is now in the list.
    /// </summary>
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
        if (InputPathText != null && scan.SourcePath.Length > 0)
        {
            InputPathText.Text = scan.SourcePath;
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

    /// <summary>Publishes the current catalog slice after previous thumbnail work has retired.</summary>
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
        }
    }

    /// <summary>Registers complete callback work before browser events can reenter the pane.</summary>
    /// <param name="action">The complete browser or preview continuation.</param>
    /// <param name="isCurrent">The existing request-authority check retained through queued status publication.</param>
    private void StartBrowserTask(Func<Task> action, Func<bool> isCurrent)
    {
        var status = Status.WithStatusAuthority(isCurrent, CancellationToken.None);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _browserTasks.Add(completion.Task);
        _ = CompleteBrowserTaskAsync(action, status, completion);
    }

    /// <summary>Observes event failures and settles the marker after callback work completes.</summary>
    /// <param name="action">The already admitted callback.</param>
    /// <param name="status">The immutable source and request status scope captured at admission.</param>
    /// <param name="completion">The marker drained by the existing pane lifetime.</param>
    /// <returns>Completion after failures have been observed and the marker settled.</returns>
    private async Task CompleteBrowserTaskAsync(Func<Task> action, ScopedWindowWorkflowServices status,
        TaskCompletionSource completion)
    {
        try { await action(); }
        catch (OperationCanceledException)
        {
            // Source replacement and pane retirement cancel obsolete browser work.
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError("Model browser failed: {0}", error);
            status.SetStatusResource("MeshBrowser.Failed", error.Message);
        }
        finally
        {
            completion.TrySetResult();
            _browserTasks.Remove(completion.Task);
        }
    }

    /// <summary>Drains browser and preview callbacks before their borrowed controls and inputs retire.</summary>
    private async Task DrainBrowserTasksAsync()
    {
        while (_browserTasks.Count > 0)
        {
            await Task.WhenAll(_browserTasks.ToArray());
        }
    }

    private void ExportFormatCheckbox_Changed(object sender, RoutedEventArgs e)
    {
        // Fires during InitializeComponent before later-declared elements exist.
        if (ConvertButton == null)
        {
            return;
        }

        UpdateUiState();
    }

    /// <summary>Initializes a recycled list checkbox without changing its original entry.</summary>
    private void FileCheckbox_Loaded(object sender, RoutedEventArgs args)
    {
        if (!_disposed && sender is CheckBox check)
        {
            FilesGallery.InitializeExportCheck(check);
        }
    }

    /// <summary>Applies one explicit export check independently of preview focus.</summary>
    private void FileCheckbox_Click(object sender, RoutedEventArgs args)
    {
        if (!_disposed && sender is CheckBox check)
        {
            FilesGallery.ApplyExportCheck(check);
        }
    }


    private void FilesSelectNone_Click(object sender, RoutedEventArgs args) => _browser.CheckVisible(false);

    // ─── Right panel pane switching ───────────────────────────────────────

    private void PanelSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (AnimationsPane == null || SettingsPane == null || ExportPane == null || RenderPane == null)
        {
            return;
        }

        var selected = PanelSelector.SelectedItem;
        AnimationsPane.Visibility = ReferenceEquals(selected, AnimationsPanelItem)
            ? Visibility.Visible
            : Visibility.Collapsed;
        SettingsPane.Visibility = ReferenceEquals(selected, SettingsPanelItem)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ExportPane.Visibility = ReferenceEquals(selected, ExportPanelItem)
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (ReferenceEquals(selected, ExportPanelItem))
        {
            UpdateAnimationExportOption();
        }
        RenderPane.Visibility = ReferenceEquals(selected, RenderPanelItem)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>Admits independent extracted skeleton selection for the current model.</summary>
    private void ChooseXbxSkeleton_Click(object sender, RoutedEventArgs e)
    {
        if (_browser.SelectedEntry is not MeshFileEntry
            {
                SupportsExplicitXbxSkeleton: true
            } entry || !IsCurrentSelectedEntry(entry))
        {
            return;
        }

        StartXbxSkeletonInput(entry, fromArchive: false);
    }

    /// <summary>Retains the selected model through independent input selection and preview reconciliation.</summary>
    /// <param name="entry">The exact model row captured at event admission.</param>
    /// <param name="fromArchive">Whether the independent skeleton is selected from an archive.</param>
    private void StartXbxSkeletonInput(MeshFileEntry entry, bool fromArchive)
    {
        var window = _paneStatus
            ?? throw new InvalidOperationException("Workflow status has not been configured.");
        long generation = -1;
        bool IsCurrent() => IsCurrentSelectedEntry(entry) && _xbxSkeletonGeneration == generation;
        StartBrowserTask(
            () => _animPanel.RunRetainedInputAsync(entry, () =>
            {
                if (!IsCurrentSelectedEntry(entry))
                {
                    return Task.CompletedTask;
                }
                var (cts, admittedGeneration) = BeginXbxSkeletonOperation(entry);
                generation = admittedGeneration;
                return fromArchive
                    ? ChooseXbxArchiveSkeletonAsync(entry, window, cts, generation)
                    : ChooseXbxSkeletonAsync(entry, window, cts, generation);
            }, IsCurrent, error => BindModelCaption(XbxSkeletonStatusText,
                DocumentText.Resource("Models.Skeleton.Rejected", error.Message))),
            IsCurrent);
    }

    /// <summary>Chooses and validates an independent extracted rig while its model source remains retained.</summary>
    /// <param name="entry">The admitted model row.</param>
    /// <param name="window">The stable native workflow services borrowed from this pane's window.</param>
    /// <param name="cts">The existing skeleton operation linked to the model's exact source generation.</param>
    /// <param name="generation">The skeleton request generation used to reject superseded publication.</param>
    private async Task ChooseXbxSkeletonAsync(MeshFileEntry entry, ScopedWindowWorkflowServices window,
        CancellationTokenSource cts, long generation)
    {
        XbxSkeletonSelection? installed = null;
        DocumentText? failure = null;
        bool completedAsOwner;
        try
        {
            var isNativeXenSkin = entry.IsThawXenSkin || entry.IsLaterXenSkin;
            var isPspSkin = entry.Format.StartsWith("PSP (", StringComparison.Ordinal);
            string[] pickerExtensions;
            if (entry.IsLaterPs3Skin)
            {
                pickerExtensions = [".ps3"];
            }
            else if (isNativeXenSkin)
            {
                pickerExtensions = [".xen"];
            }
            else if (isPspSkin)
            {
                pickerExtensions = [".ske"];
            }
            else
            {
                pickerExtensions = [".ske", ".ps2", ".ngc", ".xbx"];
            }
            var path = await window.PickFileAsync(pickerExtensions);
            if (path == null || !IsCurrentXbxSkeletonOperation(entry, cts, generation))
            {
                return;
            }

            var fileName = Path.GetFileName(path);
            bool validFileName;
            if (entry.IsLaterPs3Skin)
            {
                validFileName = SkeletonAssetLoader.IsExplicitLaterPs3MeshSkeletonFileName(fileName);
            }
            else if (isPspSkin)
            {
                validFileName = SkeletonAssetLoader.IsExplicitPspMeshSkeletonFileName(fileName);
            }
            else
            {
                validFileName = SkeletonAssetLoader.IsExplicitMeshSkeletonFileName(fileName, isNativeXenSkin);
            }
            if (!validFileName)
            {
                if (entry.IsLaterPs3Skin)
                {
                    failure = DocumentText.Resource("Models.Skeleton.ChooseLaterPs3");
                }
                else if (isNativeXenSkin)
                {
                    failure = DocumentText.Resource("Models.Skeleton.ChooseXen");
                }
                else if (isPspSkin)
                {
                    failure = DocumentText.Resource("Models.Skeleton.ChoosePsp");
                }
                else
                {
                    failure = DocumentText.Resource("Models.Skeleton.ChooseExtracted");
                }
                return;
            }

            var loaded = await Task.Run(
                () =>
                {
                    var bytes = File.ReadAllBytes(path);
                    var isExactThawXen = SkeletonAssetLoader.IsExactThawXenMeshSkeleton(
                        fileName, bytes);
                    var isExactLaterXen = SkeletonAssetLoader.IsExactLaterXenMeshSkeleton(
                        fileName, bytes);
                    var isExactLaterPs3 = SkeletonAssetLoader.IsExactLaterPs3MeshSkeleton(
                        fileName, bytes);
                    if (entry.IsThawXenSkin && !isExactThawXen)
                    {
                        throw new InvalidDataException(
                            "The selected .ske.xen is not the exact THAW Xbox 360 layout.");
                    }

                    if (entry.IsLaterXenSkin && !isExactLaterXen)
                    {
                        throw new InvalidDataException(
                            "The selected .ske.xen is not the exact Project 8/Proving Ground layout.");
                    }

                    if (entry.IsLaterPs3Skin && !isExactLaterPs3)
                    {
                        throw new InvalidDataException(
                            "The selected .ske.ps3 is not the exact Project 8 PS3 layout.");
                    }

                    return (
                        Skeleton: SkeletonAssetLoader.Parse(fileName, bytes),
                        isExactThawXen,
                        isExactLaterXen,
                        isExactLaterPs3);
                },
                cts.Token);
            if (!IsCurrentXbxSkeletonOperation(entry, cts, generation))
            {
                return;
            }

            installed = new XbxSkeletonSelection(
                fileName,
                loaded.Skeleton,
                fileName,
                loaded.isExactThawXen,
                loaded.isExactLaterXen,
                loaded.isExactLaterPs3);
            entry.XbxSkeletonSelection = installed;
            InvalidateAnimationStateForXbxSkeletonChange(entry);
            BeginXbxSkeletonPreview(entry, installed);
        }
        catch (OperationCanceledException)
        {
            // Expected when the row, picker, or tab is superseded.
        }
        catch (Exception ex)
        {
            if (IsCurrentXbxSkeletonOperation(entry, cts, generation))
            {
                failure = DocumentText.Resource("Models.Skeleton.Rejected", ex.Message);
            }
        }
        finally
        {
            completedAsOwner = CompleteXbxSkeletonOperation(entry, cts);
            if (completedAsOwner && failure != null && IsCurrentSelectedEntry(entry))
            {
                BindModelCaption(XbxSkeletonStatusText, failure);
            }
        }

        if (!completedAsOwner || installed == null ||
            !IsCurrentSelectedEntryState(entry, installed))
        {
            return;
        }

        try
        {
            await ReloadSelectedRowAfterXbxSkeletonChangeAsync(entry, installed);
        }
        finally
        {
            CompleteXbxSkeletonPreview(entry, installed);
        }
    }

    /// <summary>Admits independent archive skeleton selection for the current model.</summary>
    private void ChooseXbxArchiveSkeleton_Click(object sender, RoutedEventArgs e)
    {
        if (_browser.SelectedEntry is not MeshFileEntry
            {
                SupportsExplicitXbxSkeleton: true
            } entry || !IsCurrentSelectedEntry(entry))
        {
            return;
        }

        StartXbxSkeletonInput(entry, fromArchive: true);
    }

    /// <summary>Keeps an independent archive rig alive through choice, validation, and model reconciliation.</summary>
    /// <param name="entry">The admitted model row.</param>
    /// <param name="window">The stable native workflow services borrowed from this pane's window.</param>
    /// <param name="cts">The existing skeleton operation linked to the model's exact source generation.</param>
    /// <param name="generation">The skeleton request generation used to reject superseded publication.</param>
    private async Task ChooseXbxArchiveSkeletonAsync(MeshFileEntry entry, ScopedWindowWorkflowServices window,
        CancellationTokenSource cts, long generation)
    {
        XbxSkeletonSelection? installed = null;
        DocumentText? failure = null;
        bool completedAsOwner;
        try
        {
            var isNativeXenSkin = entry.IsThawXenSkin || entry.IsLaterXenSkin;
            var isPspSkin = entry.Format.StartsWith("PSP (", StringComparison.Ordinal);
            var path = await window.PickFileAsync(
                ArchiveSourceRigCatalog.PickerExtensions);
            if (path == null || !IsCurrentXbxSkeletonOperation(entry, cts, generation))
            {
                return;
            }

            BindModelCaption(XbxSkeletonStatusText, DocumentText.Resource("Models.Skeleton.ScanningArchive"));
            using var catalog = await Task.Run(
                () => ArchiveSourceRigCatalog.Open(
                    path,
                    name => (entry.IsLaterPs3Skin, isPspSkin) switch
                    {
                        (true, _) => SkeletonAssetLoader.IsExplicitLaterPs3MeshSkeletonFileName(name),
                        (_, true) => SkeletonAssetLoader.IsExplicitPspMeshSkeletonFileName(name),
                        _ => SkeletonAssetLoader.IsExplicitMeshSkeletonFileName(name, isNativeXenSkin)
                    },
                    cts.Token),
                cts.Token);
            if (!IsCurrentXbxSkeletonOperation(entry, cts, generation))
            {
                return;
            }

            if (catalog.Candidates.Count == 0)
            {
                failure = DocumentText.Resource((entry.IsLaterPs3Skin, isNativeXenSkin, isPspSkin) switch
                {
                    (true, _, _) => "Models.Skeleton.ArchiveEmptyLaterPs3",
                    (_, true, _) => "Models.Skeleton.ArchiveEmptyXen",
                    (_, _, true) => "Models.Skeleton.ArchiveEmptyPsp",
                    _ => "Models.Skeleton.ArchiveEmptyExtracted"
                });
                return;
            }

            var candidate = await ArchiveSourceRigDialog.ShowAsync(
                XamlRoot,
                catalog.Candidates,
                cts.Token,
                "Models.Skeleton.ArchiveTitle");
            if (candidate == null ||
                !IsCurrentXbxSkeletonOperation(entry, cts, generation))
            {
                return;
            }

            BindModelCaption(XbxSkeletonStatusText, DocumentText.Resource("Models.Skeleton.Validating"));
            var loaded = await Task.Run(
                () =>
                {
                    var sourceName = candidate.Source.EntryName;
                    var bytes = candidate.Source.ReadBytes();
                    var isExactThawXen = SkeletonAssetLoader.IsExactThawXenMeshSkeleton(
                        sourceName, bytes);
                    var isExactLaterXen = SkeletonAssetLoader.IsExactLaterXenMeshSkeleton(
                        sourceName, bytes);
                    var isExactLaterPs3 = SkeletonAssetLoader.IsExactLaterPs3MeshSkeleton(
                        sourceName, bytes);
                    if (entry.IsThawXenSkin && !isExactThawXen)
                    {
                        throw new InvalidDataException(
                            "The selected .ske.xen is not the exact THAW Xbox 360 layout.");
                    }

                    if (entry.IsLaterXenSkin && !isExactLaterXen)
                    {
                        throw new InvalidDataException(
                            "The selected .ske.xen is not the exact Project 8/Proving Ground layout.");
                    }

                    if (entry.IsLaterPs3Skin && !isExactLaterPs3)
                    {
                        throw new InvalidDataException(
                            "The selected .ske.ps3 is not the exact Project 8 PS3 layout.");
                    }

                    return (
                        Skeleton: SkeletonAssetLoader.Parse(sourceName, bytes),
                        SourceName: sourceName,
                        IsExactThawXen: isExactThawXen,
                        IsExactLaterXen: isExactLaterXen,
                        IsExactLaterPs3: isExactLaterPs3);
                },
                cts.Token);
            if (!IsCurrentXbxSkeletonOperation(entry, cts, generation))
            {
                return;
            }

            // Consume the selected entry while the catalog still owns every
            // root/nested backend. Only the parsed rig and full virtual label
            // survive disposal, so preview and batch work retain no handles.
            installed = new XbxSkeletonSelection(
                candidate.DisplayName,
                loaded.Skeleton,
                loaded.SourceName,
                loaded.IsExactThawXen,
                loaded.IsExactLaterXen,
                loaded.IsExactLaterPs3);
            entry.XbxSkeletonSelection = installed;
            InvalidateAnimationStateForXbxSkeletonChange(entry);
            BeginXbxSkeletonPreview(entry, installed);
        }
        catch (OperationCanceledException)
        {
            // Expected when the row, picker, dialog, or tab is superseded.
        }
        catch (Exception ex)
        {
            if (IsCurrentXbxSkeletonOperation(entry, cts, generation))
            {
                failure = DocumentText.Resource("Models.Skeleton.Rejected", ex.Message);
            }
        }
        finally
        {
            completedAsOwner = CompleteXbxSkeletonOperation(entry, cts);
            if (completedAsOwner && failure != null && IsCurrentSelectedEntry(entry))
            {
                BindModelCaption(XbxSkeletonStatusText, failure);
            }
        }

        if (!completedAsOwner || installed == null ||
            !IsCurrentSelectedEntryState(entry, installed))
        {
            return;
        }

        try
        {
            await ReloadSelectedRowAfterXbxSkeletonChangeAsync(entry, installed);
        }
        finally
        {
            CompleteXbxSkeletonPreview(entry, installed);
        }
    }

    private async void ClearXbxSkeleton_Click(object sender, RoutedEventArgs e)
    {
        if (_browser.SelectedEntry is not MeshFileEntry
            {
                SupportsExplicitXbxSkeleton: true,
                XbxSkeletonSelection: not null
            } entry)
        {
            return;
        }

        InvalidateXbxSkeletonOperation();
        entry.XbxSkeletonSelection = null;
        InvalidateAnimationStateForXbxSkeletonChange(entry);
        BeginXbxSkeletonPreview(entry, selection: null);
        try
        {
            await ReloadSelectedRowAfterXbxSkeletonChangeAsync(entry, selection: null);
        }
        finally
        {
            CompleteXbxSkeletonPreview(entry, selection: null);
        }
    }

    private void BeginXbxSkeletonPreview(
        MeshFileEntry entry,
        XbxSkeletonSelection? selection)
    {
        _xbxSkeletonPreviewEntry = entry;
        _xbxSkeletonPreviewSelection = selection;
        ApplyXbxSkeletonControlState();
        RenderPngButton.IsEnabled = false;
        RenderGifButton.IsEnabled = false;
    }

    private void InvalidateAnimationStateForXbxSkeletonChange(MeshFileEntry entry)
    {
        _animationAdmission.Clear();
        var isPsp = entry.Format.StartsWith("PSP (", StringComparison.Ordinal);
        if (entry is { IsThawXenSkin: false, IsLaterXenSkin: false, IsLaterPs3Skin: false } && !isPsp)
        {
            return;
        }

        entry.SkeletonBoneCount = null;
        entry.SkeletonProbed = false;
        _suppressAnimationSelectionChanged = true;
        try
        {
            AnimationListView.SelectedItem = null;
            _animPanel.Reset(DocumentText.Resource((isPsp, entry.HasAuthoredPspCutAnimationRig, entry.HasExactXbxAnimationRig) switch
            {
                (true, true, _) => "Models.Animation.CutRigReloading",
                (true, _, _) => "Models.Animation.CutRigRequired",
                (_, _, true) => "Models.Animation.MeshRigReloading",
                _ => "Models.Animation.MeshRigRequired"
            }));
        }
        finally
        {
            _suppressAnimationSelectionChanged = false;
        }
    }

    private async Task ReloadSelectedRowAfterXbxSkeletonChangeAsync(
        MeshFileEntry entry,
        XbxSkeletonSelection? selection)
    {
        await LoadStaticPreviewAsync(entry, preserveCamera: true);
        if (!IsCurrentSelectedEntryState(entry, selection)
            || !entry.IsAnimatableCharacter)
        {
            return;
        }

        // The static request above immediately cancels any preview built with
        // the replaced rig. Discovery then rebuilds the pane from the same
        // retained selection and upgrades that preview to the first valid clip.
        await LoadAnimationPaneAndPreviewAsync(
            entry,
            selection,
            preserveCamera: true,
            loadStaticWhenEmpty: false);
    }

    private void CompleteXbxSkeletonPreview(
        MeshFileEntry entry,
        XbxSkeletonSelection? selection)
    {
        if (!ReferenceEquals(_xbxSkeletonPreviewEntry, entry)
            || !ReferenceEquals(_xbxSkeletonPreviewSelection, selection))
        {
            return;
        }

        _xbxSkeletonPreviewEntry = null;
        _xbxSkeletonPreviewSelection = null;
        if (_disposed || _resettingBrowser
            || entry.SourceLifetime?.Snapshot.CancellationToken.IsCancellationRequested == true)
        {
            return;
        }
        ApplyXbxSkeletonControlState();
        if (IsCurrentSelectedEntryState(entry, selection))
        {
            UpdateRenderButtons();
        }
    }

    /// <summary>Supersedes the existing skeleton request and links it to its exact retained model source.</summary>
    /// <param name="entry">The model row admitted before native input selection.</param>
    /// <returns>The existing cancellation owner and skeleton publication generation.</returns>
    private (CancellationTokenSource Cts, long Generation) BeginXbxSkeletonOperation(MeshFileEntry entry)
    {
        _xbxSkeletonGeneration++;
        CancelPendingXbxSkeletonLoad();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(
            entry.SourceLifetime?.Snapshot.CancellationToken ?? CancellationToken.None);
        _xbxSkeletonLoadCts = cts;
        ApplyXbxSkeletonControlState();
        BindModelCaption(XbxSkeletonStatusText, DocumentText.Resource("Models.Skeleton.Validating"));
        return (cts, _xbxSkeletonGeneration);
    }

    private bool IsCurrentXbxSkeletonOperation(
        MeshFileEntry entry,
        CancellationTokenSource cts,
        long generation) =>
        !cts.IsCancellationRequested
        && IsCurrentSelectedEntry(entry)
        && ReferenceEquals(_xbxSkeletonLoadCts, cts)
        && _xbxSkeletonGeneration == generation;

    /// <summary>Releases the request cancellation owner and publishes controls only for a live selected model.</summary>
    /// <param name="entry">The originally admitted model row.</param>
    /// <param name="cts">The exact cancellation owner completed by this operation.</param>
    /// <returns>True while this request still owns the current, live selection.</returns>
    private bool CompleteXbxSkeletonOperation(MeshFileEntry entry, CancellationTokenSource cts)
    {
        var wasCurrent = ReferenceEquals(_xbxSkeletonLoadCts, cts);
        var wasLive = wasCurrent && !cts.IsCancellationRequested && IsCurrentSelectedEntry(entry);
        if (wasCurrent)
        {
            _xbxSkeletonLoadCts = null;
        }

        cts.Dispose();
        if (wasLive)
        {
            ApplyXbxSkeletonControlState();
        }

        return wasLive;
    }

    private void InvalidateXbxSkeletonOperation()
    {
        _xbxSkeletonGeneration++;
        CancelPendingXbxSkeletonLoad();
        ApplyXbxSkeletonControlState();
    }

    private void CancelPendingXbxSkeletonLoad()
    {
        var cts = _xbxSkeletonLoadCts;
        _xbxSkeletonLoadCts = null;
        cts?.Cancel();
    }

    private void ApplyXbxSkeletonControlState()
    {
        var entry = _browser?.SelectedEntry;
        var state = XbxSkeletonControlState.Create(
            entry?.SupportsExplicitXbxSkeleton == true,
            entry?.XbxSkeletonSelection != null,
            _xbxSkeletonLoadCts != null
            || (ReferenceEquals(_xbxSkeletonPreviewEntry, entry)
                && ReferenceEquals(_xbxSkeletonPreviewSelection, entry?.XbxSkeletonSelection)));

        XbxSkeletonSettingsSection.Visibility = state.Visible
            ? Visibility.Visible
            : Visibility.Collapsed;
        ChooseXbxSkeletonButton.IsEnabled = state.ChooseEnabled;
        ChooseXbxArchiveSkeletonButton.IsEnabled = state.ChooseEnabled;
        ClearXbxSkeletonButton.IsEnabled = state.ClearEnabled;
        if (!state.Visible)
        {
            BindModelCaption(XbxSkeletonStatusText, DocumentText.Resource("Models.Skeleton.RigidOutput"));
            ToolTipService.SetToolTip(XbxSkeletonStatusText, null);
            return;
        }

        var selection = entry!.XbxSkeletonSelection;
        BindModelCaption(XbxSkeletonStatusText, selection != null
            ? DocumentText.Resource("Models.Skeleton.Summary", DocumentText.Raw(selection.DisplayLabel),
                selection.Skeleton.Bones.Length)
            : DocumentText.Resource("Models.Skeleton.RigidOutput"));
        ToolTipService.SetToolTip(XbxSkeletonStatusText, selection?.DisplayLabel);
    }

    /// <summary>Binds one immutable native caption through the pane's existing window display owner.</summary>
    /// <param name="target">The retained skeleton or visibility status control.</param>
    /// <param name="text">The copied resource expression, retaining raw source labels and diagnostics unchanged.</param>
    /// <exception cref="InvalidOperationException">The pane has no configured or inherited window localization owner.</exception>
    /// <remarks>Current source and operation guards remain at the original call sites; no controller or source is created.</remarks>
    private void BindModelCaption(TextBlock target, DocumentText text)
    {
        var localization = _paneStatus?.Localization ?? Localization.GetContext(target)
            ?? throw new InvalidOperationException("The model pane requires its owning window localization services.");
        localization.Bind(target, TextBlock.TextProperty, text.Resolve);
    }

    /// <summary>Clears the original visibility selection and binds its retained empty or preparation caption.</summary>
    /// <param name="entry">The original selected mesh occurrence, or null for an empty selection.</param>
    /// <param name="status">An optional immutable caption overriding the existing empty or loading policy.</param>
    private void ResetVisibilityGroups(MeshFileEntry? entry, DocumentText? status = null)
    {
        _visibilityEntry = entry;
        _visibilityOverrides.Clear();
        VisibilityGroupsList.Children.Clear();
        BindModelCaption(VisibilityGroupsStatusText, status ?? DocumentText.Resource(entry == null
            ? "UI.SelectAMeshToInspectItsVisibilityGroups"
            : "Models.VisibilityGroups.Loading"));
        VisibilityGroupsStatusText.Visibility = Visibility.Visible;
    }

    private void ApplyVisibilityGroups(
        MeshFileEntry entry,
        IReadOnlyList<ModelVisibilityGroup> groups)
    {
        if (!ReferenceEquals(_browser.SelectedEntry, entry) ||
            !ReferenceEquals(_visibilityEntry, entry))
        {
            return;
        }

        _visibilityOverrides.Clear();
        VisibilityGroupsList.Children.Clear();

        foreach (var group in groups)
        {
            _visibilityOverrides[group.Id] = group.IsEnabled;
        }

        foreach (var (header, sectionGroups) in
                 MeshConverterTabVisibilitySections.Build(groups))
        {
            VisibilityGroupsList.Children.Add(new TextBlock
            {
                Text = header,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground =
                    (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                Margin = new Thickness(0, 6, 0, 0)
            });

            foreach (var group in sectionGroups)
            {
                var toggle = new CheckBox
                {
                    Content = group.Label,
                    IsChecked = group.IsEnabled,
                    MinWidth = 0,
                    Tag = group
                };
                if (!string.IsNullOrWhiteSpace(group.SourceReference))
                {
                    ToolTipService.SetToolTip(toggle, group.SourceReference);
                }

                toggle.Click += VisibilityGroupToggle_Click;
                VisibilityGroupsList.Children.Add(toggle);
            }
        }

        BindModelCaption(VisibilityGroupsStatusText, DocumentText.Resource(groups.Count == 0
            ? "Models.VisibilityGroups.Empty"
            : "Models.VisibilityGroups.Available"));
        VisibilityGroupsStatusText.Visibility = Visibility.Visible;
    }

    private Dictionary<string, bool>? GetVisibilityOverridesSnapshot(
        MeshFileEntry entry)
    {
        return ReferenceEquals(_visibilityEntry, entry) && _visibilityOverrides.Count > 0
            ? new Dictionary<string, bool>(_visibilityOverrides, StringComparer.Ordinal)
            : null;
    }

    private async void VisibilityGroupToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: ModelVisibilityGroup group } toggle ||
            _visibilityEntry is not { } entry ||
            !ReferenceEquals(_browser.SelectedEntry, entry))
        {
            return;
        }

        if (!MeshConverterTabVisibilitySections.ApplyToggle(
                VisibilityGroupsList, group, toggle.IsChecked == true, _visibilityOverrides))
        {
            return;
        }

        if (_preview?.TryApplyNativeVisibility(entry, _visibilityOverrides) != true)
        {
            await ReloadPreviewForVisibilityAsync(entry);
        }
    }

    private async Task ReloadPreviewForVisibilityAsync(MeshFileEntry entry)
    {
        if (!ReferenceEquals(_browser.SelectedEntry, entry))
        {
            return;
        }

        var activeAnimation = _animationAdmission.Accepted;
        if (entry.IsAnimatableCharacter &&
            activeAnimation != null &&
            ReferenceEquals(_animPanel.Character, entry))
        {
            await LoadAnimationPreviewAsync(
                entry,
                activeAnimation,
                entry.XbxSkeletonSelection,
                preserveCamera: true);
        }
        else
        {
            await LoadStaticPreviewAsync(entry, preserveCamera: true);
        }

        UpdateRenderButtons();
    }

    private async Task LoadStaticPreviewAsync(
        MeshFileEntry entry,
        WorldzoneTimeOfDay worldzoneTimeOfDay = WorldzoneTimeOfDay.All,
        bool preserveCamera = false)
    {
        if (_preview == null)
        {
            return;
        }

        var xbxSkeletonSelection = entry.XbxSkeletonSelection;
        var groups = await _preview.LoadPreviewAsync(
            entry,
            worldzoneTimeOfDay,
            GetVisibilityOverridesSnapshot(entry),
            preserveCamera,
            includeLevelObjects: true,
            xbxSkeletonSelection: xbxSkeletonSelection);
        if (!ReferenceEquals(_browser.SelectedEntry, entry) ||
            !ReferenceEquals(entry.XbxSkeletonSelection, xbxSkeletonSelection))
        {
            return;
        }

        if (groups != null)
        {
            ApplyVisibilityGroups(entry, groups);
        }
        else if (ReferenceEquals(_visibilityEntry, entry))
        {
            BindModelCaption(VisibilityGroupsStatusText, DocumentText.Resource("Models.VisibilityGroups.Unavailable"));
        }
    }

    // ─── Selection reconciliation ─────────────────────────────────────────

    /// <summary>Starts observed preview work only when the original focused entry changes.</summary>
    private void Browser_PreviewRequested(object? sender, MeshFileEntry? entry)
    {
        if (_disposed || _resettingBrowser)
        {
            return;
        }
        var generation = ++_previewGeneration;
        StartBrowserTask(() => PreviewSelectionAsync(entry, generation), () => IsPreviewCurrent(entry, generation));
    }

    /// <summary>Rejects a retired source or superseded selection when queued preview status is published.</summary>
    /// <param name="entry">The original selected row, including an empty selection.</param>
    /// <param name="generation">The existing selection request generation.</param>
    /// <returns>Whether this selection still owns the pane's preview.</returns>
    private bool IsPreviewCurrent(MeshFileEntry? entry, long generation) => !_disposed && !_resettingBrowser &&
        generation == _previewGeneration && ReferenceEquals(_browser.SelectedEntry, entry);

    private void ClearSkaterSelectPortrait()
    {
        _j2meRiderPreview.Clear();
        PgRiderExportClip.IsEnabled = false;
        if (SkaterSelectPortrait.Visibility == Visibility.Visible)
        {
            SkaterSelectPortrait.Clear();
            SkaterSelectPortrait.Visibility = Visibility.Collapsed;
            ModelViewer.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Updates the retained central preview for the current source-qualified browser selection.</summary>
    private async Task PreviewSelectionAsync(MeshFileEntry? selected, long generation)
    {
        if (_disposed || _resettingBrowser || generation != _previewGeneration || !ReferenceEquals(_browser.SelectedEntry, selected))
        {
            return;
        }
        // Retention is only for another clip/options on the same character and rig.
        // Source-qualified row changes withdraw old capture authority before any await.
        if (_animPanel.Character is { HasThps4PcShopClips: true } or { HasProject8PspSelectorActions: true })
        {
            ClearActiveAnimation();
        }
        else
        {
            _animationAdmission.Clear();
        }
        var previousPreviewDrain = _preview?.ClearAsync() ?? Task.CompletedTask;
        ClearSkaterSelectPortrait();
        RosterIdleButton.Visibility = Visibility.Collapsed;
        AnimDiscoveryStatusText.Visibility = Visibility.Visible;
        InvalidateXbxSkeletonOperation();
        RenderPngButton.IsEnabled = false;
        RenderGifButton.IsEnabled = false;
        await previousPreviewDrain;
        if (!IsPreviewCurrent(selected, generation))
        {
            return;
        }

        if (_browser.SelectedEntry is not MeshFileEntry entry)
        {
            ApplyXbxSkeletonControlState();
            ResetVisibilityGroups(null);
            _animPanel.Reset(DocumentText.Resource("UI.SelectASkinnedCharacterToScanForAnimations"));

            if (_disposed || _resettingBrowser || generation != _previewGeneration || _browser.SelectedEntry != null)
            {
                return;
            }

            await ModelViewer.SetLightingModeAsync("day");
            UpdateRenderButtons();
            UpdateSurfaceAnimationToggleAvailability();
            return;
        }

        var xbxSkeletonSelection = entry.XbxSkeletonSelection;
        ApplyXbxSkeletonControlState();
        ResetVisibilityGroups(entry);
        if (entry.IsJ2meRider && entry.SourceLifetime is { } riderOwner)
        {
            _animPanel.Reset(DocumentText.Resource("Models.PgRider.Inspector"));
            await using var lease = riderOwner.AcquireLease();
            if (await _j2meRiderPreview.LoadAsync(entry, () => IsPreviewCurrent(entry, generation),
                    riderOwner.Snapshot.CancellationToken) && IsPreviewCurrent(entry, generation))
            {
                ModelViewer.Visibility = Visibility.Collapsed;
                SkaterSelectPortrait.Visibility = Visibility.Visible;
                UpdateRenderButtons();
                UpdateSurfaceAnimationToggleAvailability();
            }
            return;
        }
        if (entry.IsArtworkOnlySkater && entry.SourceLifetime is { } portraitOwner)
        {
            _animPanel.Reset(DocumentText.Resource("Models.Animation.NoSkeleton"));
            var token = portraitOwner.Snapshot.CancellationToken;
            await using var lease = portraitOwner.AcquireLease();
            var image = await Task.Run(() => SkaterSelectArtwork.Read(entry, null, token), token);
            if (IsPreviewCurrent(entry, generation))
            {
                ModelViewer.Visibility = Visibility.Collapsed;
                SkaterSelectPortrait.SetSource(image);
                SkaterSelectPortrait.Visibility = Visibility.Visible;
                UpdateRenderButtons();
                UpdateSurfaceAnimationToggleAvailability();
            }
            return;
        }
        if (_preview is null)
        {
            _preview = new MeshConverterTabPreview(ModelViewer);
            _preview.ConfigureStatus(Status);
        }
        await _preview.InitializeAsync();
        if (!IsCurrentSelectedEntryState(entry, xbxSkeletonSelection))
        {
            return;
        }

        await ModelViewer.SetLightingModeAsync("day");
        if (!IsCurrentSelectedEntryState(entry, xbxSkeletonSelection))
        {
            return;
        }

        if (!entry.IsAnimatableCharacter)
        {
            var animationStatus = entry.NdsSkater is not null ? DocumentText.Raw(NdsSkaterModel.SelectionAction)
                : DocumentText.Resource(entry.NamedSkaterId is not null
                    ? "Models.Animation.GameplayIdleUnavailable" : "Models.Animation.NoSkeleton");
            _animPanel.Reset(animationStatus);
            await LoadStaticPreviewAsync(entry);
            if (!IsCurrentSelectedEntryState(entry, xbxSkeletonSelection))
            {
                return;
            }

            UpdateRenderButtons();
            return;
        }

        if (!await LoadAnimationPaneAndPreviewAsync(
                entry,
                xbxSkeletonSelection,
                preserveCamera: false,
                loadStaticWhenEmpty: true))
        {
            return;
        }

        UpdateRenderButtons();
    }

    /// <summary>Rejects independent input publication after pane reset, retirement, or source cancellation.</summary>
    /// <param name="entry">The exact model or character row captured before input selection.</param>
    private bool IsCurrentSelectedEntry(MeshFileEntry entry) =>
        !_disposed && !_resettingBrowser
        && entry.SourceLifetime?.Snapshot.CancellationToken.IsCancellationRequested != true
        && ReferenceEquals(_browser.SelectedEntry, entry);

    private bool IsCurrentSelectedEntryState(
        MeshFileEntry entry,
        XbxSkeletonSelection? expectedTargetRig) =>
        IsCurrentSelectedEntry(entry)
        && ReferenceEquals(entry.XbxSkeletonSelection, expectedTargetRig);

    private async Task<bool> LoadAnimationPaneAndPreviewAsync(
        MeshFileEntry entry,
        XbxSkeletonSelection? expectedTargetRig,
        bool preserveCamera,
        bool loadStaticWhenEmpty)
    {
        if (!IsCurrentSelectedEntryState(entry, expectedTargetRig)
            || !entry.IsAnimatableCharacter)
        {
            return false;
        }

        _animationAdmission.Clear();
        PanelSelector.SelectedItem = AnimationsPanelItem;
        // A roster bank can have dozens of gameplay clips. Its opening view is the paired menu animation.
        var triedSelectPose = loadStaticWhenEmpty && PsxSkaterPreview.IsCandidate(entry);
        if (triedSelectPose)
        {
            var generation = _previewGeneration;
            await LoadStaticPreviewAsync(entry, preserveCamera: preserveCamera);
            if (!IsPreviewCurrent(entry, generation) || !IsCurrentSelectedEntryState(entry, expectedTargetRig)) return false;
        }
        var completed = await _animPanel.LoadForCharacterAsync(entry);
        if (!completed
            || !IsCurrentSelectedEntryState(entry, expectedTargetRig)
            || !ReferenceEquals(_animPanel.Character, entry))
        {
            return false;
        }

        UpdateAnimationExportOption();
        if (triedSelectPose && _preview?.ShowsCharacterSelect(entry) == true)
            return true;

        var firstMatch = _animPanel.FirstMatch;
        if (firstMatch != null)
        {
            var expectedSourceRig = _animPanel.SourceRig;
            // ListView can transiently retain the previous character's
            // SelectedItem while its observable source is being rebuilt. The
            // old null-only guard then selected nothing and no preview was
            // requested. Reconcile selection explicitly and load the preview
            // here rather than relying on a SelectionChanged side effect.
            if (!await ReconcileAnimationSelectionAsync(
                    entry, firstMatch, expectedSourceRig, expectedTargetRig)
                || !IsCurrentSelectedEntryState(entry, expectedTargetRig)
                || !ReferenceEquals(_animPanel.Character, entry)
                || !ReferenceEquals(_animPanel.SourceRig, expectedSourceRig)
                || !_animPanel.Animations.Contains(firstMatch))
            {
                return false;
            }

            await LoadAnimationPreviewAsync(
                entry, firstMatch, expectedTargetRig, preserveCamera);
        }
        else if (loadStaticWhenEmpty && !triedSelectPose)
        {
            // Missing target rigs and unmatched clips retain the static model
            // route; an animation preflight failure is not a geometry result.
            await LoadStaticPreviewAsync(entry, preserveCamera: preserveCamera);
        }

        return IsCurrentSelectedEntryState(entry, expectedTargetRig)
               && ReferenceEquals(_animPanel.Character, entry);
    }

    private Task<bool> ReconcileAnimationSelectionAsync(
        MeshFileEntry character,
        AnimationListEntry animation,
        SkaAnimationSourceRig? expectedSourceRig,
        XbxSkeletonSelection? expectedTargetRig)
    {
        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        void ApplySelection()
        {
            if (!IsCurrentSelectedEntryState(character, expectedTargetRig) ||
                !ReferenceEquals(_animPanel.Character, character) ||
                !ReferenceEquals(_animPanel.SourceRig, expectedSourceRig) ||
                !_animPanel.Animations.Contains(animation))
            {
                completion.TrySetResult(false);
                return;
            }

            _suppressAnimationSelectionChanged = true;
            try
            {
                AnimationListView.SelectedItem = null;
                AnimationListView.SelectedItem = animation;
                completion.TrySetResult(true);
            }
            finally
            {
                _suppressAnimationSelectionChanged = false;
            }
        }

        // FileTableBehavior rebuilds a sorted projection on the dispatcher.
        // Queue behind that rebuild so the new character's first row exists
        // before assigning SelectedItem.
        if (!DispatcherQueue.TryEnqueue(ApplySelection))
        {
            ApplySelection();
        }

        return completion.Task;
    }

    // ─── Animations pane ──────────────────────────────────────────────────

    private async void SurfaceAnimationToggles_Toggled(object sender, RoutedEventArgs e)
    {
        // IsOn="True" can raise Toggled while InitializeComponent is still
        // constructing the sibling toggle and viewer.
        if (ColourPulsesToggle == null || TextureWibblesToggle == null || ModelViewer == null)
        {
            return;
        }

        await ModelViewer.SetSurfaceAnimationsEnabledAsync(
            ColourPulsesToggle.IsOn,
            TextureWibblesToggle.IsOn);
    }

    private async void WireframeToggle_Toggled(object sender, RoutedEventArgs e)
    {
        // Toggled can fire mid-InitializeComponent — null-guard like the
        // surface-animation handler above.
        if (WireframeToggle == null || ModelViewer == null)
        {
            return;
        }

        if (_preview is not null)
        {
            await _preview.SetWireframeAsync(WireframeToggle.IsOn);
        }
        else
        {
            await ModelViewer.SetWireframeEnabledAsync(WireframeToggle.IsOn);
        }
    }

    /// <summary>
    ///     Enables each surface-animation toggle only when the loaded model
    ///     actually carries that effect, with an explanatory tooltip when it
    ///     doesn't. IsOn is deliberately left alone so the on/off preference
    ///     survives across model loads. A preview-failure ClearAsync that
    ///     raises no ModelLoaded can leave the toggles stale-enabled until the
    ///     next load; toggling then is a harmless no-op (the page has no
    ///     bindings to mutate).
    /// </summary>
    private void UpdateSurfaceAnimationToggleAvailability()
    {
        if (ColourPulsesToggle == null || TextureWibblesToggle == null || ModelViewer == null)
        {
            return;
        }

        ColourPulsesToggle.IsEnabled = ModelViewer.HasColourPulses;
        TextureWibblesToggle.IsEnabled = ModelViewer.HasTextureWibbles;
        ToolTipService.SetToolTip(
            ColourPulsesToggleHost,
            ModelViewer.HasColourPulses ? null : "This model has no color pulses.");
        ToolTipService.SetToolTip(
            TextureWibblesToggleHost,
            ModelViewer.HasTextureWibbles ? null : "This model has no texture wibbles.");
    }

    private async void AnimationListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressAnimationSelectionChanged)
        {
            return;
        }

        var entry = AnimationListView.SelectedItem as AnimationListEntry;
        var character = _animPanel.Character;
        if (entry == null || character == null || _preview == null)
        {
            ClearActiveAnimation();
            UpdateRenderButtons();
            return;
        }

        await LoadAnimationPreviewAsync(
            character, entry, character.XbxSkeletonSelection,
            preserveCamera: character.HasIndexedNdsSkaterClips || character.HasProject8PspSelectorActions);
        UpdateRenderButtons();
    }

    /// <summary>Loads a source-owned animation and reports preview or cleanup failures without escaping an event handler.</summary>
    /// <param name="character">The original character row retained by the preview request.</param>
    /// <param name="entry">The selected deferred animation and its original catalog identity.</param>
    /// <param name="expectedTargetRig">The rig captured before any asynchronous work.</param>
    /// <param name="preserveCamera">Whether a compatible current preview keeps its camera pose.</param>
    /// <returns>Completion after preview work and the caller-side source lease release.</returns>
    private async Task LoadAnimationPreviewAsync(
        MeshFileEntry character,
        AnimationListEntry entry,
        XbxSkeletonSelection? expectedTargetRig,
        bool preserveCamera = false)
    {
        if (!_animPanel.Animations.Contains(entry))
        {
            return;
        }
        var attempt = _animationAdmission.Begin(entry);
        var sourceRig = _animPanel.SourceRig;
        var preview = _preview;
        bool IsCurrentChoice() => _animationAdmission.IsCurrent(attempt) &&
            ReferenceEquals(_preview, preview) && IsCurrentSelectedEntryState(character, expectedTargetRig) &&
            ReferenceEquals(_animPanel.Character, character) && ReferenceEquals(_animPanel.SourceRig, sourceRig);
        try
        {
            RestoreAcceptedAnimationChoice(attempt, IsCurrentChoice);
            if (preview is null || !IsCurrentChoice())
            {
                return;
            }
            if (!_animPanel.CanPreviewAnimation)
            {
                _animationAdmission.TryBeginHandoff(attempt);
                RestoreAcceptedAnimationChoice(attempt, IsCurrentChoice);
                await LoadStaticPreviewAsync(character, preserveCamera: preserveCamera);
                return;
            }
            if (!entry.MatchesSkeleton)
            {
                ModelViewer.SetError(entry.MismatchTooltip);
                return;
            }

            // Ownership transfers immediately, including stale admission and failed preparation.
            var visibility = GetVisibilityOverridesSnapshot(character);
            var oneShot = OneShotCheckBox.IsChecked == true;
            var sourceLeases = await _animPanel.AcquireSourceLeasesAsync([entry.Probe]);
            var prepared = await _animationAdmission.PrepareAsync(attempt, sourceLeases,
                _ => preview.PrepareAnimationAsync(character, entry.Probe, visibility, preserveCamera,
                    sourceRig, oneShot, expectedTargetRig, IsCurrentChoice), IsCurrentChoice, CancellationToken.None);
            if (prepared is null || !IsCurrentChoice())
            {
                return;
            }

            var publication = await preview.PublishAnimationAsync(prepared, IsCurrentChoice, published =>
            {
                if (!IsCurrentChoice())
                {
                    return;
                }
                if (published)
                {
                    _animationAdmission.TryAccept(attempt);
                }
                else
                {
                    _animationAdmission.TryBeginHandoff(attempt);
                }
                RestoreAcceptedAnimationChoice(attempt, IsCurrentChoice);
            });
            if (!IsCurrentChoice())
            {
                return;
            }
            if (!publication.Published)
            {
                return;
            }
            if (publication.VisibilityGroups is { } groups)
            {
                ApplyVisibilityGroups(character, groups);
            }
            else if (ReferenceEquals(_visibilityEntry, character))
            {
                BindModelCaption(VisibilityGroupsStatusText, DocumentText.Resource("Models.VisibilityGroups.Unavailable"));
            }
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError("Animation preview or input retirement failed: {0}", error);
            try
            {
                if (IsCurrentChoice())
                {
                    ModelViewer.SetError($"Animation preview failed: {error.Message}");
                }
            }
            catch (Exception reportingFailure)
            {
                System.Diagnostics.Trace.TraceError("Animation preview error reporting failed: {0}", reportingFailure);
            }
        }
        finally
        {
            try
            {
                if (IsCurrentChoice() && _animationAdmission.TryReject(attempt, preview?.HasPreview == true))
                {
                    RestoreAcceptedAnimationChoice(attempt, IsCurrentChoice);
                }
            }
            catch (Exception restorationFailure)
            {
                System.Diagnostics.Trace.TraceError("Animation preview choice restoration failed: {0}", restorationFailure);
            }
        }
    }

    /// <summary>Restores existing row identities to the actually published choice without clearing the native item collection.</summary>
    /// <param name="attempt">The current choice, rechecked after observable row and selection callbacks.</param>
    /// <param name="remainsCurrent">The captured character, source and options authority.</param>
    private void RestoreAcceptedAnimationChoice(MeshPreviewAdmission<AnimationListEntry>.Attempt attempt, Func<bool> remainsCurrent)
    {
        foreach (var row in _animPanel.Animations.ToArray())
        {
            if (!_animationAdmission.IsCurrent(attempt) || !remainsCurrent())
            {
                return;
            }
            row.IsActive = ReferenceEquals(row, _animationAdmission.Accepted);
        }
        if (!_animationAdmission.IsCurrent(attempt) || !remainsCurrent())
        {
            return;
        }
        _animPanel.RefreshActiveClipExportActions();
        var previousSuppression = _suppressAnimationSelectionChanged;
        _suppressAnimationSelectionChanged = true;
        try
        {
            AnimationListView.SelectedItem = _animationAdmission.Accepted;
        }
        finally { _suppressAnimationSelectionChanged = previousSuppression; }
    }

    private void ClearActiveAnimation()
    {
        _animationAdmission.Clear();
        foreach (var anim in _animPanel.Animations)
        {
            if (anim.IsActive)
            {
                anim.IsActive = false;
            }
        }
        _animPanel.RefreshActiveClipExportActions();
    }

    private async void AddAnimFolder_Click(object sender, RoutedEventArgs e)
    {
        await _animPanel.AddFolderAsync();
    }

    private async void AddAnimArchive_Click(object sender, RoutedEventArgs e)
    {
        await _animPanel.AddArchiveAsync();
    }

    /// <summary>Admits independent extracted animation-rig selection for the current character.</summary>
    private void ChooseAnimSourceRig_Click(object sender, RoutedEventArgs e)
    {
        StartAnimationSourceRigInput(fromArchive: false);
    }

    /// <summary>Admits independent archive animation-rig selection for the current character.</summary>
    private void ChooseAnimArchiveSourceRig_Click(object sender, RoutedEventArgs e)
    {
        StartAnimationSourceRigInput(fromArchive: true);
    }

    /// <summary>Tracks independent animation-rig selection and its preview continuation with existing pane owners.</summary>
    /// <param name="fromArchive">Whether the independent animation rig is selected from an archive.</param>
    private void StartAnimationSourceRigInput(bool fromArchive)
    {
        var character = _animPanel.Character;
        if (character == null || !character.SupportsAnimationSourceRig || !IsCurrentSelectedEntry(character))
        {
            return;
        }

        var window = _paneStatus
            ?? throw new InvalidOperationException("Workflow status has not been configured.");
        var expectedTargetRig = character.XbxSkeletonSelection;
        bool CharacterRemainsSelected() =>
            IsCurrentSelectedEntryState(character, expectedTargetRig)
            && ReferenceEquals(_animPanel.Character, character);
        StartBrowserTask(
            () => _animPanel.RunRetainedInputAsync(character,
                () => ChooseAnimationSourceRigAsync(character, window, fromArchive, CharacterRemainsSelected),
                CharacterRemainsSelected),
            CharacterRemainsSelected);
    }

    /// <summary>Runs the native picker inside the existing rig acquisition, retaining inputs through reconciliation.</summary>
    /// <param name="character">The admitted character whose exact rig identity must remain selected.</param>
    /// <param name="window">The stable native workflow services borrowed from this pane's window.</param>
    /// <param name="fromArchive">Whether the independent rig requires archive choice and catalog ownership.</param>
    /// <param name="remainsSelected">The complete pane, source, character, and target-rig publication guard.</param>
    private async Task ChooseAnimationSourceRigAsync(MeshFileEntry character, ScopedWindowWorkflowServices window,
        bool fromArchive, Func<bool> remainsSelected)
    {
        if (!remainsSelected())
        {
            return;
        }

        DocumentText? declinedStatus = null;
        SkaAnimationSourceRig? acquiredRig = null;
        var installed = await _animPanel.TryAcquireSourceRigLocalizedAsync(
            async (validateSourceAsync, token) =>
            {
                // FileOpenPicker filters on the final suffix, so compound skeleton
                // names require broad platform filters followed by a strict name gate.
                var path = fromArchive
                    ? await window.PickFileAsync(ArchiveSourceRigCatalog.PickerExtensions)
                    : await window.PickFileAsync([".ske", ".ps2", ".ngc", ".xen", ".ps3"]);
                if (path == null || token.IsCancellationRequested || !remainsSelected())
                {
                    return null;
                }

                if (!fromArchive)
                {
                    if (!ArchiveSourceRigCatalog.IsCandidateEntryName(Path.GetFileName(path)))
                    {
                        declinedStatus = DocumentText.Resource("Models.Animation.ChooseSourceRigFile");
                        return null;
                    }
                    acquiredRig = await validateSourceAsync(new FileSystemAssetSource(path), token);
                    return acquiredRig;
                }

                using var catalog = await Task.Run(
                    () => ArchiveSourceRigCatalog.Open(path, token), token);
                if (token.IsCancellationRequested || !remainsSelected())
                {
                    return null;
                }

                if (catalog.Candidates.Count == 0)
                {
                    throw new InvalidDataException(
                        "The archive contains no .ske, .ske.ps2, .ske.ngc, .ske.xen, or later .ske.ps3 entries.");
                }

                var candidate = await ArchiveSourceRigDialog.ShowAsync(
                    XamlRoot, catalog.Candidates, token);
                if (candidate == null || token.IsCancellationRequested || !remainsSelected())
                {
                    return null;
                }

                // The catalog (and its root/nested handles) remains alive until
                // parsing and exact target-map validation have both completed.
                acquiredRig = await validateSourceAsync(candidate.Source, token);
                return acquiredRig;
            },
            remainsSelected,
            () => declinedStatus);
        if (!installed || !remainsSelected() || !ReferenceEquals(_animPanel.SourceRig, acquiredRig))
        {
            return;
        }

        await ReconcileAfterSourceRigChangeAsync(character);
    }

    private async void ClearAnimSourceRig_Click(object sender, RoutedEventArgs e)
    {
        var character = _animPanel.Character;
        if (character == null || !ReferenceEquals(_browser.SelectedEntry, character) ||
            !_animPanel.ClearSourceRig())
        {
            return;
        }

        await ReconcileAfterSourceRigChangeAsync(character);
    }

    private async Task ReconcileAfterSourceRigChangeAsync(MeshFileEntry character)
    {
        var expectedTargetRig = character.XbxSkeletonSelection;
        var expectedSourceRig = _animPanel.SourceRig;

        bool IsCurrent(AnimationListEntry? expectedEntry = null) =>
            IsCurrentSelectedEntryState(character, expectedTargetRig)
            && ReferenceEquals(_animPanel.Character, character)
            && ReferenceEquals(_animPanel.SourceRig, expectedSourceRig)
            && (expectedEntry == null || _animPanel.Animations.Contains(expectedEntry));

        if (!IsCurrent())
        {
            return;
        }

        ClearActiveAnimation();
        if (_preview is { } preview)
        {
            await preview.ClearAsync();
        }
        if (!IsCurrent())
        {
            return;
        }
        var firstMatch = _animPanel.FirstMatch;
        if (firstMatch != null)
        {
            if (!await ReconcileAnimationSelectionAsync(
                    character,
                    firstMatch,
                    expectedSourceRig,
                    expectedTargetRig)
                || !IsCurrent(firstMatch))
            {
                return;
            }

            await LoadAnimationPreviewAsync(
                character, firstMatch, expectedTargetRig);
            if (!IsCurrent(firstMatch))
            {
                return;
            }
        }
        else
        {
            _suppressAnimationSelectionChanged = true;
            try
            {
                AnimationListView.SelectedItem = null;
            }
            finally
            {
                _suppressAnimationSelectionChanged = false;
            }

            if (!IsCurrent())
            {
                return;
            }

            await LoadStaticPreviewAsync(character);
            if (!IsCurrent())
            {
                return;
            }
        }

        UpdateRenderButtons();
    }

    private void AnimsSelectAll_Click(object sender, RoutedEventArgs e)
    {
        _animPanel.SetAllChecked(true);
    }

    private void AnimsSelectNone_Click(object sender, RoutedEventArgs e)
    {
        _animPanel.SetAllChecked(false);
    }

    private void ShowAllAnims_Click(object sender, RoutedEventArgs e)
    {
        _animPanel.RefreshFilter();
    }

    private async void OneShot_Click(object sender, RoutedEventArgs e)
    {
        // The end-of-clip branch is chosen at DECODE time, so the preview has
        // to be rebuilt to show it. Keep the camera: the user is comparing the
        // two endings on the same pose.
        var entry = AnimationListView.SelectedItem as AnimationListEntry;
        var character = _animPanel.Character;
        if (entry == null || character == null || _preview == null)
        {
            return;
        }

        await LoadAnimationPreviewAsync(
            character,
            entry,
            character.XbxSkeletonSelection,
            preserveCamera: true);
    }

    private void AnimFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _animPanel?.RefreshFilter();
    }

    private async void ConvertGlb_Click(object sender, RoutedEventArgs e) =>
        await _exportWorkflow.RunAsync(ExportSelectedAnimationGlbAsync);

    /// <summary>Captures the selected character and animation choices before the save picker opens.</summary>
    private async Task ExportSelectedAnimationGlbAsync()
    {
        var character = _animPanel.Character;
        if (character == null || ((character.HasThps4PcShopClips || character.HasIndexedNdsSkaterClips ||
                                  character.HasProject8PspSelectorActions) &&
                                  !IsCurrentSelectedEntry(character)))
        {
            return;
        }

        await _animExporter.ExportGlbAsync(
            character,
            CaptureAnimationExportProbes(character),
            GetVisibilityOverridesSnapshot(character),
            _animPanel.SourceRig,
            OneShotCheckBox.IsChecked == true);
    }

    private async void ConvertBlend_Click(object sender, RoutedEventArgs e) =>
        await _exportWorkflow.RunAsync(ExportSelectedAnimationBlendAsync);

    /// <summary>Captures the selected character and animation choices for an independent Blender export.</summary>
    private async Task ExportSelectedAnimationBlendAsync()
    {
        var character = _animPanel.Character;
        if (character == null || ((character.HasThps4PcShopClips || character.HasIndexedNdsSkaterClips ||
                                  character.HasProject8PspSelectorActions) &&
                                  !IsCurrentSelectedEntry(character)))
        {
            return;
        }

        await _animExporter.ExportBlendAsync(
            character,
            CaptureAnimationExportProbes(character),
            GetVisibilityOverridesSnapshot(character),
            _animPanel.SourceRig,
            OneShotCheckBox.IsChecked == true);
    }

    private IReadOnlyList<AnimationProbe> CaptureAnimationExportProbes(MeshFileEntry character)
    {
        if (character.HasProject8PspSelectorActions)
        {
            return _animationAdmission.Accepted is { Probe.Source: Project8PspSelectorAnimationSource action } acceptedPsp &&
                   ReferenceEquals(action.Character, character)
                ? [acceptedPsp.Probe]
                : [];
        }
        if (!character.HasIndexedNdsSkaterClips)
        {
            return _animPanel.CheckedMatchingProbes();
        }

        return _animationAdmission.Accepted is { Probe.Source: NdsAnimationSource clip } accepted &&
               ReferenceEquals(clip.ModelSource, character.Source)
            ? [accepted.Probe]
            : [];
    }

    // ─── Convert (batch over checked files) ───────────────────────────────

    private async void ConvertButton_Click(object sender, RoutedEventArgs e) =>
        await _exportWorkflow.RunAsync(ExportCheckedModelsAsync);

    /// <summary>Retains the checked rows and their export options throughout destination selection and conversion.</summary>
    private async Task ExportCheckedModelsAsync()
    {
        var checkedEntries = _items.Where(i => i.IsChecked && !i.IsArtworkOnlySkater).ToList();
        if (checkedEntries.Count == 0)
        {
            ExportStatus.SetStatusResource("Status.MeshConversionNoChecked");
            return;
        }


        var outputFormat = GetSelectedOutputFormat();
        if (checkedEntries is [var single] && ExportIncludeAnimationsCheckbox.IsChecked == true &&
            CanExportAnimations(single) && CaptureAnimationExportProbes(single) is { Count: > 0 } clips)
        {
            var visibility = GetVisibilityOverridesSnapshot(single);
            var oneShot = OneShotCheckBox.IsChecked == true;
            if (outputFormat is MeshOutputFormat.Blend or MeshOutputFormat.Both)
            {
                await _animExporter.ExportBlendAsync(single, clips, visibility, _animPanel.SourceRig, oneShot,
                    outputFormat == MeshOutputFormat.Both ? () => PickConvertDestinationAsync(checkedEntries, outputFormat) : null);
            }
            else
            {
                await _animExporter.ExportGlbAsync(single, clips, visibility, _animPanel.SourceRig, oneShot);
            }
            return;
        }

        var visibilityEntry = _browser.SelectedEntry;
        var visibilityOverrides = visibilityEntry == null ? null : GetVisibilityOverridesSnapshot(visibilityEntry);
        var destination = await PickConvertDestinationAsync(checkedEntries, outputFormat);
        if (_disposed || destination == null)
        {
            return;
        }

        await _batchRunner.ConvertAsync(
            checkedEntries,
            destination.Value.OutputDirectory,
            WorldzoneTimeOfDay.Day,
            1f,
            outputFormat,
            singleOutputStem: destination.Value.OutputStem,
            visibilityEntry: visibilityEntry,
            visibilityOverrides: visibilityOverrides,
            includeLevelObjects: true);
    }

    private bool CanExportAnimations(MeshFileEntry entry) =>
        _animPanel is { CanPreviewAnimation: true } panel &&
        ReferenceEquals(panel.Character, entry) && IsCurrentSelectedEntry(entry) &&
        panel.Animations.Any(static animation => animation.MatchesSkeleton);

    private void UpdateAnimationExportOption(int? checkedCount = null)
    {
        if (ExportIncludeAnimationsCheckbox is { } options)
        {
            options.Visibility = _browser?.SelectedEntry is { IsChecked: true, IsArtworkOnlySkater: false } entry &&
                (checkedCount ?? _items.Count(static item => item.IsChecked && !item.IsArtworkOnlySkater)) == 1 &&
                CanExportAnimations(entry)
                ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>Selects an export path with file-type labels from the admitted window's current display catalog.</summary>
    /// <param name="entries">The original checked rows retained by the accepted export action.</param>
    /// <param name="outputFormat">The chosen output format and unchanged native extension filters.</param>
    /// <returns>The selected directory and optional stem, or null on dismissal or pane retirement.</returns>
    private async Task<(string OutputDirectory, string? OutputStem)?> PickConvertDestinationAsync(
        List<MeshFileEntry> entries,
        MeshOutputFormat outputFormat)
    {
        var status = ExportStatus;
        if (entries.Count > 1)
        {
            var folder = await status.PickFolderAsync();
            if (_disposed || folder == null)
            {
                return null;
            }

            return (folder, null);
        }

        var stem = MeshConverterTabFileScanner.StripCompoundExtension(entries[0].FileName);
        var catalog = status.Localization.Language.Catalog;
        var path = outputFormat switch
        {
            MeshOutputFormat.Blend => await status.PickSaveFileAsync(
                Path.GetFileName(stem), catalog.GetString("Models.Export.FileType.Blender"), [".blend"], CancellationToken.None),
            MeshOutputFormat.Both => await status.PickSaveFileAsync(
                Path.GetFileName(stem), catalog.GetString("Models.Export.FileType.Both"), [".glb", ".blend"], CancellationToken.None),
            _ => await status.PickSaveFileAsync(
                Path.GetFileName(stem), catalog.GetString("Models.Export.FileType.Glb"), [".glb"], CancellationToken.None)
        };
        if (_disposed || path == null)
        {
            return null;
        }

        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory))
        {
            return null;
        }

        var outputStem = Path.GetFileNameWithoutExtension(path);
        if (outputFormat == MeshOutputFormat.Both)
        {
            var pickedExtension = Path.GetExtension(path);
            var companionExtension = pickedExtension.Equals(
                ".blend", StringComparison.OrdinalIgnoreCase)
                ? ".glb"
                : ".blend";
            var companionPath = Path.Combine(directory, outputStem + companionExtension);
            if (File.Exists(companionPath) && !await ConfirmCompanionOverwriteAsync(companionPath))
            {
                return null;
            }
        }

        return (directory, outputStem);
    }

    /// <summary>Confirms companion replacement with live bindings on the admitted window's existing dialog controller.</summary>
    /// <param name="companionPath">The original companion path whose filename is captured as a raw display argument.</param>
    /// <returns>True only when the same dialog's primary replacement action is selected.</returns>
    private async Task<bool> ConfirmCompanionOverwriteAsync(string companionPath)
    {
        var localization = ExportStatus.Localization;
        var fileName = Path.GetFileName(companionPath);
        var dialog = new ContentDialog
        {
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };
        AutomationProperties.SetAutomationId(dialog, "Models.CompanionOverwriteDialog");
        localization.Bind(dialog, ContentDialog.TitleProperty, "Models.Export.ReplaceBoth.Title");
        localization.Bind(dialog, ContentDialog.ContentProperty, "Models.Export.ReplaceBoth.Content", fileName);
        localization.Bind(dialog, ContentDialog.PrimaryButtonTextProperty, "Models.Export.ReplaceBoth.Action");
        localization.Bind(dialog, ContentDialog.CloseButtonTextProperty, "UI.Cancel");
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _operationCoordinator.CancelCurrent();
    }

    /// <summary>
    ///     Enables/disables both Blend export controls based on whether
    ///     <see cref="BlenderLocator" /> can find Blender, and hangs the
    ///     explanatory tooltip on their hosts while disabled. Re-runs whenever
    ///     the Settings drawer changes the pinned path.
    /// </summary>
    private void RefreshBlendExportAvailability()
    {
        _blendExportAvailable = BlenderLocator.Resolve(null) != null;

        ExportBlendCheckbox.IsEnabled = _blendExportAvailable;
        if (!_blendExportAvailable)
        {
            ExportBlendCheckbox.IsChecked = false;
        }

        var tooltip = _blendExportAvailable ? null : BlenderMissingTooltip;
        ToolTipService.SetToolTip(ExportBlendCheckboxHost, tooltip);
        ToolTipService.SetToolTip(ConvertBlendButtonHost, tooltip);

        // Re-applies the animated-Blend button's enabled state for the
        // currently loaded character (no-op before a character is selected).
        _animPanel.RefreshFilter();
    }

    private void OnUserSettingsChanged()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(RefreshBlendExportAvailability);
            return;
        }

        RefreshBlendExportAvailability();
    }

    private MeshOutputFormat GetSelectedOutputFormat()
    {
        var glb = ExportGlbCheckbox.IsChecked == true;
        var blend = ExportBlendCheckbox.IsChecked == true;
        if (glb && blend)
        {
            return MeshOutputFormat.Both;
        }

        return blend ? MeshOutputFormat.Blend : MeshOutputFormat.Glb;
    }

    // ─── Render (single preview or batch over checked files) ─────────────

    private void ModelViewer_ModelLoaded(object? sender, EventArgs e)
    {
        UpdateRenderButtons();
        UpdateSurfaceAnimationToggleAvailability();
        var hasRosterIdle = _browser.SelectedEntry is { NamedSkaterId: not null } entry &&
                            _preview?.GetGameplayIdleDuration(entry) is not null;
        RosterIdleButton.Visibility = hasRosterIdle ? Visibility.Visible : Visibility.Collapsed;
        AnimDiscoveryStatusText.Visibility = hasRosterIdle ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RosterIdleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_browser.SelectedEntry is { NamedSkaterId: not null } entry)
        {
            _preview?.PlayGameplayIdle(entry);
        }
    }

    private void UpdateRenderButtons()
    {
        if (_disposed || _exportWorkflow?.IsBusy == true)
        {
            PgRiderExportClip.IsEnabled = false;
            RenderPngButton.IsEnabled = false;
            RenderGifButton.IsEnabled = false;
            return;
        }
        var selectedEntry = _browser.SelectedEntry;
        PgRiderExportClip.IsEnabled = selectedEntry?.IsJ2meRider == true &&
                                      _j2meRiderPreview.CaptureClipExport(selectedEntry).HasValue;
        if (MeshGuiRenderPolicy.IsSkeletonPreviewPending(
                _xbxSkeletonPreviewEntry != null,
                ReferenceEquals(_xbxSkeletonPreviewEntry, selectedEntry),
                ReferenceEquals(
                    _xbxSkeletonPreviewSelection,
                    selectedEntry?.XbxSkeletonSelection)))
        {
            RenderPngButton.IsEnabled = false;
            RenderGifButton.IsEnabled = false;
            return;
        }

        // Only a drawn picture counts; the viewer keeps the bytes of a model it could not draw.
        var hasGlb = _preview?.HasPreview == true;
        var checkedCount = _items.Count(i => i.IsChecked);
        RenderPngButton.IsEnabled = hasGlb || checkedCount > 0 || selectedEntry?.IsArtworkOnlySkater == true;
        if (selectedEntry?.IsArtworkOnlySkater == true)
        {
            if (selectedEntry.IsJ2meRider &&
                (checkedCount == 0 || checkedCount == 1 && selectedEntry.IsChecked))
                RenderPngButton.IsEnabled = _j2meRiderPreview.CanExport(selectedEntry);
            RenderGifButton.IsEnabled = false;
            return;
        }
        checkedCount = _items.Count(i => i.IsChecked && !i.IsArtworkOnlySkater);
        RenderGifButton.IsEnabled = MeshGuiRenderPolicy.CanRenderGif(selectedEntry?.NamedSkaterId is not null,
            selectedEntry is not null && _preview?.GetGameplayIdleDuration(selectedEntry) is > 0,
            hasGlb && ModelViewer.HasAnimations, checkedCount,
            checkedCount == 1 && _items.Any(entry => entry.IsChecked && entry.NamedSkaterId is not null));
    }

    private async void ExportJ2meRiderClip_Click(object sender, RoutedEventArgs e) =>
        await _exportWorkflow.RunAsync(() =>
            J2meRiderClipSaveWorkflow.SaveAsync(_browser.SelectedEntry, _j2meRiderPreview, ExportStatus));

    private async void RenderPng_Click(object sender, RoutedEventArgs e) => await _exportWorkflow.RunAsync(RenderPngAsync);

    /// <summary>Captures PNG inputs and settings before any picker or deferred viewport encoding yields.</summary>
    private async Task RenderPngAsync()
    {
        var status = ExportStatus;
        var checkedEntries = _items.Where(i => i.IsChecked).ToList();
        var selectedEntry = _browser.SelectedEntry;
        var selectedStem = GetSelectedStem();
        if (selectedEntry is { IsArtworkOnlySkater: true, SelectArtworkId: { } artworkId } &&
            (checkedEntries.Count == 0 || checkedEntries.Count == 1 && ReferenceEquals(checkedEntries[0], selectedEntry)))
        {
            if (selectedEntry.IsJ2meRider)
            {
                await _j2meRiderPreview.SaveDisplayedAsync(selectedEntry, status);
                return;
            }
            var path = await status.PickSaveFileAsync(artworkId, "PNG image", [".png"], CancellationToken.None);
            if (!_disposed && path is not null)
            {
                await _batchRunner.RenderPngEntryAsync(selectedEntry, Path.GetDirectoryName(path)!,
                    Path.GetFileNameWithoutExtension(path), (int)RenderSizeBox.Value, null, 0, false,
                    WorldzoneTimeOfDay.Day, 1f, null, includeLevelObjects: false);
            }
            return;
        }
        var visibilityOverrides = selectedEntry == null
            ? null
            : GetVisibilityOverridesSnapshot(selectedEntry);
        var retainedMenuModels = selectedEntry is not null && _preview?.RetainsMenuModels(selectedEntry) == true;
        var selectedNeedsExportRebuild = selectedEntry != null
                                         && (retainedMenuModels || MeshGuiRenderPolicy.RequiresEntryRebuild(
                                             selectedEntry.IsPakWorldzone,
                                             selectedEntry.HasSupportedLevelObjectCompanion,
                                             selectedEntry.SupportsExplicitXbxSkeleton));


        var size = (int)RenderSizeBox.Value;
        var azimuth = GetRenderAzimuth();
        var elevation = (float)RenderElevationBox.Value;
        var objectReview = ObjectReviewCheckbox.IsChecked == true;

        var checkedBatch = checkedEntries.Count > 1;
        MeshNativePngCaptureSource? nativeSource = null;
        try
        {
            if (!selectedNeedsExportRebuild && selectedEntry is not null && _preview is not null &&
                (!checkedBatch || checkedEntries.Contains(selectedEntry)))
            {
                _preview.TryAcquireNativePngSource(selectedEntry, selectedStem, out nativeSource, skaterOnly: checkedBatch);
            }
        }
        catch (Exception error)
        {
            // Publish any failed acquisition ownership before applying the existing preparation-error policy.
            _exportWorkflow.CaptureInputFailure()(error);
            if (error is not OperationCanceledException && !_disposed &&
                ReferenceEquals(_browser.SelectedEntry, selectedEntry))
            {
                status.SetStatusResource("Status.ModelCapturePreparationFailed", error.Message);
            }
            return;
        }
        if (checkedBatch)
        {
            if (nativeSource is null) await RenderCheckedAsync(null);
            else await MeshPendingNativeCapture.RunAsync(nativeSource, RenderCheckedAsync);
            return;

            async Task RenderCheckedAsync(MeshPendingNativeCapture? actor)
            {
                var outputDir = await status.PickFolderAsync();
                if (_disposed || outputDir == null) return;
                await _batchRunner.RenderPngBatchAsync(checkedEntries, outputDir, size, azimuth, elevation, objectReview,
                    WorldzoneTimeOfDay.Day, 1f, selectedEntry, visibilityOverrides, includeLevelObjects: true,
                    selectedActor: actor);
            }
        }
        if (nativeSource is not null)
        {
            await RenderNativeImageAsync(nativeSource, size, azimuth, elevation, objectReview);
            return;
        }

        byte[]? previewGlb;
        selectedNeedsExportRebuild |= selectedEntry?.NamedSkaterId is not null;
        try { previewGlb = retainedMenuModels || selectedEntry?.NamedSkaterId is not null ? null :
            _preview is not null ? await _preview.GetCaptureGlbAsync() : ModelViewer.LastGlbBytes; }
        catch (OperationCanceledException) { return; }
        catch (Exception error)
        {
            if (!_disposed && ReferenceEquals(_browser.SelectedEntry, selectedEntry))
            {
                status.SetStatusResource("Status.ModelCapturePreparationFailed", error.Message);
            }
            return;
        }
        if (_disposed || !ReferenceEquals(_browser.SelectedEntry, selectedEntry))
        {
            return;
        }

        // The object-review preset emits five named views, so it remains a
        // folder operation even though it starts from one input mesh.
        if (objectReview)
        {
            var outputDir = await status.PickFolderAsync();
            if (_disposed || outputDir == null)
            {
                return;
            }

            if (selectedNeedsExportRebuild && selectedEntry != null)
            {
                await _batchRunner.RenderPngEntryAsync(
                    selectedEntry, outputDir, selectedStem, size, azimuth, elevation, true,
                    WorldzoneTimeOfDay.Day, 1f, visibilityOverrides,
                    includeLevelObjects: true);
            }
            else if (previewGlb != null)
            {
                await _batchRunner.RenderPngSingleAsync(
                    previewGlb, outputDir, selectedStem, size, azimuth, elevation, true);
            }
            else if (checkedEntries.Count == 1)
            {
                var entry = checkedEntries[0];
                var stem = MeshConverterTabFileScanner.StripCompoundExtension(entry.FileName);
                await _batchRunner.RenderPngEntryAsync(
                    entry, outputDir, stem, size, azimuth, elevation, true,
                    WorldzoneTimeOfDay.Day, 1f,
                    ReferenceEquals(entry, selectedEntry) ? visibilityOverrides : null,
                    includeLevelObjects: true);
            }

            return;
        }

        var suggestedStem = "render";
        if (previewGlb != null || selectedNeedsExportRebuild)
        {
            suggestedStem = selectedStem;
        }
        else if (checkedEntries.Count == 1)
        {
            suggestedStem = MeshConverterTabFileScanner.StripCompoundExtension(checkedEntries[0].FileName);
        }

        var outputPath = await status.PickSaveFileAsync(
            Path.GetFileName(suggestedStem), "PNG image", [".png"], CancellationToken.None);
        if (_disposed || outputPath == null)
        {
            return;
        }

        var singleOutputDir = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrEmpty(singleOutputDir))
        {
            return;
        }

        var outputStem = Path.GetFileNameWithoutExtension(outputPath);

        if (selectedNeedsExportRebuild && selectedEntry != null)
        {
            // Worldzones and companion-backed levels have independent display
            // and export settings, so rebuild instead of reusing the viewport GLB.
            await _batchRunner.RenderPngEntryAsync(
                selectedEntry, singleOutputDir, outputStem, size, azimuth, elevation, false,
                WorldzoneTimeOfDay.Day, 1f, visibilityOverrides,
                includeLevelObjects: true);
        }
        else if (previewGlb != null)
        {
            await _batchRunner.RenderPngSingleAsync(
                previewGlb, singleOutputDir, outputStem, size, azimuth, elevation, false);
        }
        else if (checkedEntries.Count == 1)
        {
            await _batchRunner.RenderPngEntryAsync(
                checkedEntries[0], singleOutputDir, outputStem, size, azimuth, elevation, false,
                WorldzoneTimeOfDay.Day, 1f,
                ReferenceEquals(checkedEntries[0], selectedEntry) ? visibilityOverrides : null,
                includeLevelObjects: true);
        }
    }

    private float? GetRenderAzimuth() =>
        double.IsFinite(RenderAzimuthBox.Value) ? (float)RenderAzimuthBox.Value : null;

    /// <summary>Retains the exact native scene while choosing the image destination and admitting the worker.</summary>
    /// <param name="source">The transferred static document, captured name and original source lease.</param>
    /// <param name="size">The captured render long edge.</param>
    /// <param name="azimuth">The captured single-view azimuth.</param>
    /// <param name="elevation">The captured single-view elevation.</param>
    /// <param name="objectReview">Whether to use the existing folder picker and five-view preset.</param>
    /// <param name="gifFps">The requested animation frame rate, or null for still images.</param>
    /// <returns>Completion after destination selection, rendering and exact input retirement.</returns>
    /// <remarks>Only a successful batch-runner handoff transfers ownership. Canceling a picker or shutting down
    /// before rendering retires the same source here; failed cleanup is marked before the outer workflow observes it.</remarks>
    private Task RenderNativeImageAsync(MeshNativePngCaptureSource source, int size, float? azimuth,
        float elevation, bool objectReview, int? gifFps = null) =>
        MeshPendingNativeCapture.RunAsync(source, async pending =>
    {
        if (objectReview)
        {
            var directory = await ExportStatus.PickFolderAsync();
            if (!_disposed && directory is not null)
                await _batchRunner.RenderNativeAsync(pending.Take(), directory, source.Name, size, azimuth, elevation, true);
            return;
        }
        var path = await ExportStatus.PickSaveFileAsync(Path.GetFileName(source.Name),
            gifFps.HasValue ? "GIF image" : "PNG image", [gifFps.HasValue ? ".gif" : ".png"], CancellationToken.None);
        if (!_disposed && path is not null && Path.GetDirectoryName(path) is { Length: > 0 } outputDir)
            await _batchRunner.RenderNativeAsync(pending.Take(), outputDir, Path.GetFileNameWithoutExtension(path),
                size, azimuth, elevation, false, gifFps);
    });

    private async void RenderGif_Click(object sender, RoutedEventArgs e) => await _exportWorkflow.RunAsync(RenderGifAsync);

    /// <summary>Captures animated preview bytes or checked model rows before choosing the GIF destination.</summary>
    private async Task RenderGifAsync()
    {
        var status = ExportStatus;
        var checkedEntries = _items.Where(i => i.IsChecked && !i.IsArtworkOnlySkater).ToList();
        var previewGlb = ModelViewer.LastGlbBytes;
        var hasAnimatedPreview = previewGlb != null && ModelViewer.HasAnimations;
        var selectedEntry = _browser.SelectedEntry;
        var visibilityOverrides = selectedEntry == null
            ? null
            : GetVisibilityOverridesSnapshot(selectedEntry);


        var size = (int)RenderSizeBox.Value;
        var fps = (int)RenderFpsBox.Value;
        var azimuth = GetRenderAzimuth();
        var elevation = (float)RenderElevationBox.Value;

        if (selectedEntry is { NamedSkaterId: not null } &&
            (checkedEntries.Count <= 1 || checkedEntries.Contains(selectedEntry)))
        {
            if (_preview?.GetGameplayIdleDuration(selectedEntry) is > 0 &&
                _preview.TryAcquireNativePngSource(selectedEntry, GetSelectedStem(), out var actor))
            {
                if (checkedEntries.Count <= 1)
                    await RenderNativeImageAsync(actor, size, azimuth, elevation, false, fps);
                else
                    await MeshPendingNativeCapture.RunAsync(actor, RenderCheckedAsync);
                return;
            }
            if (checkedEntries.Count <= 1 && !checkedEntries.Any(entry => entry.NamedSkaterId is not null))
            {
                status.SetStatusResource("Models.Animation.GameplayIdleUnavailable");
                return;
            }
        }
        if (selectedEntry?.NamedSkaterId is null && hasAnimatedPreview && checkedEntries.Count <= 1)
        {
            var outputPath = await status.PickSaveFileAsync(
                Path.GetFileName(GetSelectedStem()), "GIF image", [".gif"], CancellationToken.None);
            if (_disposed || outputPath == null)
            {
                return;
            }

            await _batchRunner.RenderGifSingleAsync(
                previewGlb!, outputPath, size, fps, azimuth ?? -90f, elevation);
        }
        else
            await RenderCheckedAsync(null);

        async Task RenderCheckedAsync(MeshPendingNativeCapture? selectedActor)
        {
            var outputDir = await status.PickFolderAsync();
            if (_disposed || outputDir == null)
            {
                return;
            }

            await _batchRunner.RenderGifBatchAsync(
                checkedEntries, outputDir, size, fps, azimuth, elevation,
                WorldzoneTimeOfDay.Day, 1f,
                selectedEntry, visibilityOverrides,
                includeLevelObjects: true, selectedActor: selectedActor);
        }
    }

    /// <summary>
    ///     Output stem for single renders: the selected file, with the active
    ///     animation appended when the loaded preview is an animated character
    ///     (matches the old Character Preview GIF naming).
    /// </summary>
    private string GetSelectedStem()
    {
        if (_browser.SelectedEntry is not MeshFileEntry entry)
        {
            return "render";
        }

        var stem = MeshConverterTabFileScanner.StripCompoundExtension(entry.FileName);
        var activeAnim = _animationAdmission.Accepted;
        if (activeAnim != null && ReferenceEquals(_animPanel.Character, entry))
        {
            stem += "_" + StripAnimExtension(activeAnim.DisplayName);
        }

        return stem;
    }

    private static string StripAnimExtension(string fileName)
    {
        return SkaCommand.GetOutputStem(fileName);
    }

}
