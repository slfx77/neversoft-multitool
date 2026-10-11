using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Settings;
using Slfx77.Multitool.WinUI.Workflows;
using Windows.Graphics;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Settings;

namespace NeversoftMultitool;

public sealed partial class MainWindow : Window, IAsyncDisposable
{
    private Slfx77.Multitool.WinUI.Shell.WindowChrome? _windowChrome;
    private Slfx77.Multitool.WinUI.Shell.WindowLifetime? _windowLifetime;

    /// <summary>The shared navigation owning implemented application destinations.</summary>
    private NavigationView NavView => ApplicationFrame.Navigation;
    /// <summary>The shared Explore parent of this application's supported views.</summary>
    private NavigationViewItem ExploreNavigationItem => ApplicationFrame.ExploreNavigationItem;
    /// <summary>The shared status display for the application's current operation.</summary>
    private TextBlock GlobalStatusTextBlock => ApplicationFrame.StatusElement;

    /// <summary>The common progress controls displaying the active application job.</summary>
    private StackPanel GlobalProgressPanel => ApplicationFrame.ProgressElement;
    /// <summary>The common operation progress indicator.</summary>
    private ProgressBar GlobalProgressBar => ApplicationFrame.ProgressBarElement;
    /// <summary>The common operation progress caption.</summary>
    private TextBlock GlobalProgressLabel => ApplicationFrame.ProgressLabelElement;


    private ExploreWorkspace? _exploreWorkspace;
    private MeshTabScanSession? _meshScan;
    private Slfx77.Multitool.WinUI.Direct3D12.Direct3D12Graphics? _nativeGraphics;
    private readonly Slfx77.Multitool.Core.Caching.ApplicationThumbnailCache _thumbnailCache = new("NeversoftMultitool");
    private readonly DecodedMediaProviderChain _mediaDecoders;
    private readonly ExclusiveWorkflowOperation _shellActions;
    private readonly WorkflowStatusController _workflowStatus;
    private readonly IWindowWorkflowServices _windowServices;
    private NavigationViewItem? _presentedNavigation;
    private bool _synchronizingNavigation;

    /// <summary>The display language owned by this window.</summary>
    public DisplayLanguage DisplayLanguage { get; } = new(ExploreStrings.Create);
    /// <summary>The common binding owner for this window's retained controls.</summary>
    public LocalizationController Localization { get; }
    /// <summary>Gets the borrowed native services for explicit window-owned source and dependency commands.</summary>
    internal IWindowWorkflowServices WindowServices => _windowServices;

    /// <summary>Creates the application with Windows-first playback and an optional installed FFmpeg fallback.</summary>
    public MainWindow() : this([new Core.Formats.Video.StrMediaDecoderProvider(),
        new Core.Formats.Vid1.Vid1MediaDecoderProvider()])
    {
    }

    /// <summary>Registers game codecs after the shared platform and optional FFmpeg playback paths.</summary>
    /// <param name="applicationMediaDecoders">Reusable codec providers which borrow retained prepared inputs.</param>
    internal MainWindow(IEnumerable<IMediaDecoderProvider> applicationMediaDecoders)
    {
        ArgumentNullException.ThrowIfNull(applicationMediaDecoders);
        _mediaDecoders = new DecodedMediaProviderChain(applicationMediaDecoders.Prepend(new FfmpegDecoderProvider()));
        Instance = this;
        Localization = new LocalizationController(DisplayLanguage);
        InitializeComponent();
        _workflowStatus = new WorkflowStatusController(
            ["Textures", "RleBitmaps", "MeshConverter", "AudioConverter", "VideoConverter", "Levels",
                "ScriptDecompiler", "Archives", "Unpack", "HashReviewer"],
            DispatchStatus, PresentStatus, () => _windowLifetime?.IsClosing == true);
        _windowServices = new WindowWorkflowServices(this, Localization, SetStatus, SetLocalizedStatus,
            ReportWorkflowDiagnostic);
        _shellActions = new ExclusiveWorkflowOperation(static () => { }, static () => { }, ReportShellActionFailure);
        ApplicationFrame.BindLocalization(Localization);
        ApplicationFrame.SettingsNavigationItem.Tag = "Settings";
        ExploreNavigationItem.Tag = "Explore";
        Slfx77.Multitool.WinUI.Localization.Localization.SetContext((FrameworkElement)Content, Localization);
        _nativeGraphics = new Slfx77.Multitool.WinUI.Direct3D12.Direct3D12Graphics();
        ArchiveExtractorTabContent.ConfigureWindow(CreateWorkflowServices("Archives"));
        UnpackTabContent.ConfigureWindow(CreateWorkflowServices("Unpack"));
        HashReviewerTabContent.ConfigureWindow(CreateWorkflowServices("HashReviewer"));
        ArchiveExtractorTabContent.StatusAuthorityChanged = RefreshWorkflowStatus;
        UnpackTabContent.StatusAuthorityChanged = RefreshWorkflowStatus;
        HashReviewerTabContent.StatusAuthorityChanged = RefreshWorkflowStatus;
        TextureTabContent.ConfigureStatus(CreateWorkflowServices("Textures"));
        RleBitmapTabContent.ConfigureStatus(CreateWorkflowServices("RleBitmaps"));
        AudioConverterTabContent.ConfigureStatus(CreateWorkflowServices("AudioConverter"));
        VideoConverterTabContent.ConfigureStatus(CreateWorkflowServices("VideoConverter"));
        ScriptDecompilerTabContent.ConfigureStatus(CreateWorkflowServices("ScriptDecompiler"));
        var modelServices = CreateWorkflowServices("MeshConverter");
        var levelServices = CreateWorkflowServices("Levels");
        MeshConverterTabContent.ConfigureStatus(modelServices);
        LevelsTabContent.ConfigureStatus(levelServices);
        MeshConverterTabContent.ConfigureNativePreview(_nativeGraphics, modelServices);
        LevelsTabContent.ConfigureNativePreview(_nativeGraphics, levelServices);
        InitializeExploreWorkspace();
        NavView.SelectionChanged += NavView_SelectionChanged;
        NavView.SelectedItem = _exploreWorkspace!.SelectedNavigationItem;

        // Set window size and constraints. AppWindow.Resize takes PHYSICAL
        // pixels, so scale the logical default by the monitor DPI (otherwise
        // a 150% display gets a 967-logical-px window) and keep it inside
        // the display's work area.
        var appWindow = AppWindow;
        var displayArea = DisplayArea.GetFromWindowId(
            appWindow.Id, DisplayAreaFallback.Nearest);
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var width = (int)(1450 * scale);
        var height = (int)(900 * scale);
        if (displayArea != null)
        {
            width = Math.Min(width, displayArea.WorkArea.Width);
            height = Math.Min(height, displayArea.WorkArea.Height);
        }

        appWindow.Resize(new SizeInt32(width, height));

        var presenter = appWindow.Presenter as OverlappedPresenter;
        if (presenter != null)
        {
            presenter.PreferredMinimumWidth = (int)(700 * scale);
            presenter.PreferredMinimumHeight = (int)(450 * scale);
        }

        // Center the window
        if (displayArea != null)
        {
            var centeredPosition = new PointInt32(
                (displayArea.WorkArea.Width - appWindow.Size.Width) / 2,
                (displayArea.WorkArea.Height - appWindow.Size.Height) / 2);
            appWindow.Move(centeredPosition);
        }

        _windowChrome = new Slfx77.Multitool.WinUI.Shell.WindowChrome(this, ApplicationFrame);
        _windowLifetime = new Slfx77.Multitool.WinUI.Shell.WindowLifetime(this, ApplicationFrame,
            DisposeWindowOwnersAsync, ReportShutdownFailure,
            () => MeshConverterTabContent.NativeResourcesRetired && LevelsTabContent.NativeResourcesRetired && _nativeGraphics is null);

    }

    /// <summary>Creates the shared shell around the existing app-local browse and export controls.</summary>
    private void InitializeExploreWorkspace()
    {
        _meshScan = new MeshTabScanSession((summary, token) => ScanSummaryDialog.ShowIfNeeded(
            ((FrameworkElement)Content).XamlRoot, summary.SupportedCount, [.. summary.UnsupportedFiles], token));
        MeshConverterTabContent.ConfigureThumbnailCache(_thumbnailCache);
        LevelsTabContent.ConfigureThumbnailCache(_thumbnailCache);
        MeshConverterTabContent.BindScanSession(_meshScan);
        LevelsTabContent.BindScanSession(_meshScan);

        AudioConverterTabContent.ConfigureMediaDecoders(_mediaDecoders);
        AudioConverterTabContent.ConfigureThumbnailCache(_thumbnailCache);
        VideoConverterTabContent.ConfigureMediaDecoders(_mediaDecoders);
        TextureTabContent.ConfigureThumbnailCache(_thumbnailCache);
        RleBitmapTabContent.ConfigureThumbnailCache(_thumbnailCache);
        VideoConverterTabContent.ConfigureThumbnailCache(_thumbnailCache);
        _exploreWorkspace = new ExploreWorkspace(this, NativeContentGrid, new Dictionary<string, ExploreView>
        {
            ["Textures"] = new(TextureTabContent, TextureTabContent.LoadExploreFolderAsync,
                TextureTabContent.LoadExploreArchiveAsync, TextureTabContent.ResetExploreAsync,
                TextureTabContent.LoadExploreFolderAsync, TextureTabContent.LoadExploreArchiveAsync)
                { BindStatus = TextureTabContent.ConfigureStatus, BindSourceActions = TextureTabContent.ConfigureSourceActions },
            ["RleBitmaps"] = new(RleBitmapTabContent, RleBitmapTabContent.LoadExploreFolderAsync,
                RleBitmapTabContent.LoadExploreArchiveAsync, RleBitmapTabContent.ResetExploreAsync,
                RleBitmapTabContent.LoadExploreFolderAsync, RleBitmapTabContent.LoadExploreArchiveAsync)
                { BindStatus = RleBitmapTabContent.ConfigureStatus },
            ["AudioConverter"] = new(AudioConverterTabContent, AudioConverterTabContent.LoadExploreFolderAsync,
                AudioConverterTabContent.LoadExploreArchiveAsync, AudioConverterTabContent.ResetExploreAsync,
                AudioConverterTabContent.LoadExploreFolderAsync, AudioConverterTabContent.LoadExploreArchiveAsync)
                { BindStatus = AudioConverterTabContent.ConfigureStatus, BindSourceActions = AudioConverterTabContent.ConfigureSourceActions },
            ["VideoConverter"] = new(VideoConverterTabContent, VideoConverterTabContent.LoadExploreFolderAsync,
                VideoConverterTabContent.LoadExploreArchiveAsync, VideoConverterTabContent.ResetExploreAsync,
                VideoConverterTabContent.LoadExploreFolderAsync, VideoConverterTabContent.LoadExploreArchiveAsync)
                { BindStatus = VideoConverterTabContent.ConfigureStatus, BindSourceActions = VideoConverterTabContent.ConfigureSourceActions },
            ["MeshConverter"] = new(MeshConverterTabContent, MeshConverterTabContent.LoadExploreFolderAsync,
                MeshConverterTabContent.LoadExploreArchiveAsync, MeshConverterTabContent.ResetExploreAsync,
                MeshConverterTabContent.LoadExploreFolderAsync, MeshConverterTabContent.LoadExploreArchiveAsync, BindSource: MeshConverterTabContent.BindPreviewSource)
                { BindStatus = MeshConverterTabContent.ConfigureStatus, BindSourceActions = MeshConverterTabContent.ConfigureSourceActions },
            ["Levels"] = new(LevelsTabContent, LevelsTabContent.LoadExploreFolderAsync, LevelsTabContent.LoadExploreArchiveAsync, LevelsTabContent.ResetExploreAsync,
                LevelsTabContent.LoadExploreFolderAsync, LevelsTabContent.LoadExploreArchiveAsync, BindSource: LevelsTabContent.BindPreviewSource)
                { BindStatus = LevelsTabContent.ConfigureStatus, BindSourceActions = LevelsTabContent.ConfigureSourceActions, BindNavigation = LevelsTabContent.ConfigureNavigation },
            ["ScriptDecompiler"] = new(ScriptDecompilerTabContent, ScriptDecompilerTabContent.LoadExploreFolderAsync,
                ScriptDecompilerTabContent.LoadExploreArchiveAsync, ScriptDecompilerTabContent.ResetExploreAsync,
                ScriptDecompilerTabContent.LoadExploreFolderAsync, ScriptDecompilerTabContent.LoadExploreArchiveAsync)
                { BindStatus = ScriptDecompilerTabContent.ConfigureStatus, BindSourceActions = ScriptDecompilerTabContent.ConfigureSourceActions }
        }, ShowExploreDependencyTools);
        ExploreWorkspaceHost.Content = _exploreWorkspace.Shell;
        foreach (var item in _exploreWorkspace.Shell.NavigationItems)
        {
            ExploreNavigationItem.MenuItems.Add(item);
        }
        _exploreWorkspace.Shell.EffectivePresentationChanged += OnExplorePresentationChanged;
        _exploreWorkspace.Shell.NavigationSelectionChanged += OnExploreNavigationChanged;
        GlobalPreferencesHost.Content = _exploreWorkspace.PreferencesContent;
        Canvas.SetZIndex(GlobalPreferencesHost, 20);
        Canvas.SetZIndex(SettingsDrawer, 30);
        NativeContentGrid.Loaded += OnExploreLoaded;
    }

    /// <summary>Loads portable global preferences and any startup source once the window's visual root is ready.</summary>
    private async void OnExploreLoaded(object sender, RoutedEventArgs args)
    {
        NativeContentGrid.Loaded -= OnExploreLoaded;
        await _shellActions.RunAsync(InitializeExploreAsync);
    }

    /// <summary>Loads persistent browser preferences while retaining the window until every admitted initializer settles.</summary>
    /// <returns>Completion after initialization or an intervening shutdown prevents the next step.</returns>
    private async Task InitializeExploreAsync()
    {
        if (_windowLifetime?.IsClosing != true && _exploreWorkspace is not null)
        {
            await _exploreWorkspace.InitializeAsync();
            if (_windowLifetime?.IsClosing == true) { return; }
            await MeshConverterTabContent.InitializeBrowserAsync(Localization);
            if (_windowLifetime?.IsClosing == true) { return; }
            await LevelsTabContent.InitializeBrowserAsync(Localization);
            if (_windowLifetime?.IsClosing == true) { return; }
            await AudioConverterTabContent.InitializeBrowserAsync(Localization);
            if (_windowLifetime?.IsClosing == true) { return; }
            // The picker distinguishes the two source kinds the same way: a directory browses loose files,
            // anything else is handed to the archive families.
            if (App.StartupSource is { } source)
            {
                await OpenExploreSourceAsync(source, !Directory.Exists(source));
            }
        }
    }

    /// <summary>Awaits the shared window coordinator's retained application-cleanup operation.</summary>
    /// <returns>Completion after every window owner has been visited, including any collected cleanup failures.</returns>
    public ValueTask DisposeAsync() => _windowLifetime?.DisposeAsync() ?? ValueTask.CompletedTask;

    /// <summary>Releases mounted previews before their source owner and attempts every remaining window resource.</summary>
    /// <returns>Completion after all owners are visited; collected failures are reported by the shared window coordinator.</returns>
    private async Task DisposeWindowOwnersAsync()
    {
        NativeContentGrid.Loaded -= OnExploreLoaded;
        NavView.SelectionChanged -= NavView_SelectionChanged;
        if (_exploreWorkspace is { } workspace)
        {
            workspace.Shell.EffectivePresentationChanged -= OnExplorePresentationChanged;
            workspace.Shell.NavigationSelectionChanged -= OnExploreNavigationChanged;
        }
        List<Exception> failures = [];
        var shellDisposal = _shellActions.DisposeAsync();
        var workspaceDisposal = _exploreWorkspace?.DisposeAsync() ?? ValueTask.CompletedTask;
        var videoDisposal = VideoConverterTabContent.DisposeAsync();
        var textureDisposal = TextureTabContent.DisposeAsync();
        var audioDisposal = AudioConverterTabContent.DisposeAsync();
        var bitmapDisposal = RleBitmapTabContent.DisposeAsync();
        var scriptDisposal = ScriptDecompilerTabContent.DisposeAsync();
        var hashReviewerDisposal = HashReviewerTabContent.DisposeAsync();
        var archiveDisposal = ArchiveExtractorTabContent.DisposeAsync();
        var unpackDisposal = UnpackTabContent.DisposeAsync();
        var scanDisposal = _meshScan?.DisposeAsync() ?? ValueTask.CompletedTask;
        var modelDisposal = MeshConverterTabContent.DisposeAsync();
        var levelDisposal = LevelsTabContent.DisposeAsync();
        try
        {
            await videoDisposal;
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
        try
        {
            await textureDisposal;
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
        try
        {
            await audioDisposal;
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
        try
        {
            await bitmapDisposal;
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
        try
        {
            await scriptDisposal;
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
        try { await scanDisposal; }
        catch (Exception exception) { failures.Add(exception); }
        try { await hashReviewerDisposal; }
        catch (Exception exception) { failures.Add(exception); }
        try { await archiveDisposal; }
        catch (Exception exception) { failures.Add(exception); }
        try { await unpackDisposal; }
        catch (Exception exception) { failures.Add(exception); }
        try { await modelDisposal; }
        catch (Exception exception) { failures.Add(exception); }
        try { await levelDisposal; }
        catch (Exception exception) { failures.Add(exception); }
        if (MeshConverterTabContent.NativeResourcesRetired && LevelsTabContent.NativeResourcesRetired)
        {
            try { _nativeGraphics?.Dispose(); _nativeGraphics = null; }
            catch (Exception exception) { failures.Add(exception); }
        }
        try { await workspaceDisposal; }
        catch (Exception exception) { failures.Add(exception); }
        try { await shellDisposal; }
        catch (Exception exception) { failures.Add(exception); }
        try
        {
            _windowChrome?.Dispose();
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
        try
        {
            Localization.Dispose();
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Window owner cleanup failed.", failures);
        }
    }

    /// <summary>Reports asynchronous window cleanup failures through the existing diagnostic streams.</summary>
    /// <param name="exception">The collected owner-cleanup failure or native close failure.</param>
    private static void ReportShutdownFailure(Exception exception)
    {
        System.Diagnostics.Trace.TraceError("Window shutdown failed: {0}", exception);
        Console.Error.WriteLine(exception);
    }

    /// <summary>Opens Blender and audio dependency options from the Explore workflow.</summary>
    private void ShowExploreDependencyTools()
    {
        if (_windowLifetime?.IsClosing == true)
        {
            return;
        }
        GlobalPreferencesHost.Visibility = Visibility.Collapsed;
        UpdateBlenderPathStatus();
        UpdateMidiPathStatus();
        SettingsDrawer.Visibility = SettingsDrawer.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Gets whether the existing window coordinator has closed workflow admission.</summary>
    internal bool IsWindowClosing => _windowLifetime?.IsClosing == true;

    /// <summary>Publishes a browsing source for every Explore pane, leaving standalone tools independent.</summary>
    internal Task OpenExploreSourceAsync(string path, bool archive) =>
        _windowLifetime?.IsClosing == true ? Task.CompletedTask : _exploreWorkspace?.OpenAsync(path, archive) ?? Task.CompletedTask;

    public static MainWindow? Instance { get; private set; }

    /// <summary>Selects Explore or an independent tool without unloading retained native previews.</summary>
    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_synchronizingNavigation || _windowLifetime?.IsClosing == true || _exploreWorkspace is null ||
            args.SelectedItem is not NavigationViewItem item)
        {
            return;
        }

        var explore = ReferenceEquals(item, ExploreNavigationItem) || _exploreWorkspace.IsNavigationItem(item);
        if (!explore && item.Tag is not ("Settings" or "Archives" or "Unpack" or "HashReviewer")) { return; }

        try
        {
            if (explore && !ReferenceEquals(item, ExploreNavigationItem) && !_exploreWorkspace.TrySelectNavigation(item))
            {
                SynchronizeNavigation(_presentedNavigation);
                return;
            }
            SettingsDrawer.Visibility = Visibility.Collapsed;
            _workflowStatus.SetWindowMessage(null);
            ApplyWorkspacePresentation(item, explore);
            _presentedNavigation = explore ? _exploreWorkspace.SelectedNavigationItem : item;
            SynchronizeNavigation(_presentedNavigation);
        }
        catch (Exception error)
        {
            // Do not assign a requested pane after a failed native presentation transition.
            _workflowStatus.SetActivePane(null);
            ReportShellActionFailure(error);
        }
    }

    /// <summary>Applies a host transition before projecting the successfully presented workflow.</summary>
    /// <param name="item">The admitted navigation destination, never used as a background callback's status authority.</param>
    /// <param name="explore">Whether the existing Explore shell owns the requested destination.</param>
    private void ApplyWorkspacePresentation(NavigationViewItem item, bool explore)
    {
        var workspace = _exploreWorkspace!;
        if (!explore) { workspace.Shell.SetHostActive(false); }
        var tag = item.Tag as string;
        GlobalPreferencesHost.Visibility = tag == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        ArchiveExtractorTabContent.Visibility = tag == "Archives" ? Visibility.Visible : Visibility.Collapsed;
        UnpackTabContent.Visibility = tag == "Unpack" ? Visibility.Visible : Visibility.Collapsed;
        HashReviewerTabContent.Visibility = tag == "HashReviewer" ? Visibility.Visible : Visibility.Collapsed;
        ExploreWorkspaceHost.Visibility = explore ? Visibility.Visible : Visibility.Collapsed;
        if (explore)
        {
            workspace.Shell.SetHostActive(true);
            _workflowStatus.SetActivePane(workspace.Shell.EffectivePresentation?.PaneId);
        }
        else
        {
            _workflowStatus.SetActivePane(tag == "Settings" ? null : tag);
        }
    }

    /// <summary>Projects Shared's settled Explore presentation without interpreting requested navigation or native visibility.</summary>
    /// <param name="sender">The persistent Explore shell.</param>
    /// <param name="args">A settled-presentation change, including host deactivation.</param>
    private void OnExplorePresentationChanged(object? sender, EventArgs args) =>
        _workflowStatus.SetActivePane(_exploreWorkspace?.Shell.EffectivePresentation?.PaneId);

    /// <summary>Synchronizes route navigation only while the existing Explore host is actually active.</summary>
    /// <param name="sender">The shared route owner.</param>
    /// <param name="args">The registered route-selection change.</param>
    private void OnExploreNavigationChanged(object? sender, EventArgs args)
    {
        if (_exploreWorkspace is { Shell.IsHostActive: true } workspace)
        {
            _presentedNavigation = workspace.SelectedNavigationItem;
            SynchronizeNavigation(_presentedNavigation);
        }
    }

    /// <summary>Updates the native sidebar without recursively admitting a second host transition.</summary>
    /// <param name="item">The last successful destination or its shared remembered route.</param>
    private void SynchronizeNavigation(NavigationViewItem? item)
    {
        if (item is null || ReferenceEquals(NavView.SelectedItem, item)) { return; }
        _synchronizingNavigation = true;
        try { NavView.SelectedItem = item; }
        finally { _synchronizingNavigation = false; }
    }

    /// <summary>
    ///     Switch to the tab carrying <paramref name="tag" />, for cross-tab
    ///     affordances ("N level(s) are in the Levels tab").
    /// </summary>
    /// <remarks>Each destination restores its own retained status through the shared presentation owner.</remarks>
    public void SelectTab(string tag)
    {
        if (_windowLifetime?.IsClosing == true)
        {
            return;
        }
        if (_exploreWorkspace?.Select(tag) == true)
        {
            _workflowStatus.SetWindowMessage(null);
            ExploreNavigationItem.IsExpanded = true;
            NavView.SelectedItem = _exploreWorkspace.SelectedNavigationItem;
            ApplyWorkspacePresentation(_exploreWorkspace.SelectedNavigationItem, true);
            _presentedNavigation = _exploreWorkspace.SelectedNavigationItem;
            return;
        }

        foreach (var item in NavView.MenuItems.OfType<NavigationViewItem>())
        {
            if (!string.Equals(item.Tag?.ToString(), tag, StringComparison.Ordinal))
            {
                continue;
            }

            NavView.SelectedItem = item;
            return;
        }
    }

    /// <summary>Publishes an explicit window-owned message independently of any active workflow.</summary>
    /// <param name="key">The invariant resource key.</param>
    /// <param name="arguments">Values retained for the displayed message.</param>
    internal void SetLocalizedStatus(string key, params object?[] arguments) =>
        _workflowStatus.SetWindowMessage(WorkflowStatusMessage.Resource(key, arguments));

    /// <summary>Publishes exact raw status or clears it, retiring any former live localized message.</summary>
    /// <param name="message">The unchanged source or diagnostic text; an empty string clears status.</param>
    public void SetStatus(string message)
    {
        _workflowStatus.SetWindowMessage(WorkflowStatusMessage.Raw(message));
    }

    /// <summary>Captures an immutable workflow authority while borrowing this window's existing native services.</summary>
    /// <param name="paneId">The invariant registered workflow, independent of active navigation.</param>
    /// <param name="isCurrent">Optional captured input/source/request validity; null means the existing window lifetime.</param>
    /// <returns>Shared services retaining the captured reporter without acquiring another window or source.</returns>
    /// <exception cref="ArgumentException">The pane identity is blank or has not been registered.</exception>
    internal ScopedWindowWorkflowServices CreateWorkflowServices(string paneId, Func<bool>? isCurrent = null) =>
        new(_windowServices, _workflowStatus.CreateReporter(paneId, isCurrent ?? (() => true)),
            ReportWorkflowDiagnostic, error => WorkflowStatusMessage.Resource("Status.WindowOperationFailed", error.Message));

    /// <summary>Prunes only expired captured messages after existing source or independent input authority changes.</summary>
    internal void RefreshWorkflowStatus() => _workflowStatus.RefreshValidity();

    /// <summary>Clears the deliberate window override when a new source command is admitted, retaining pane results.</summary>
    internal void ClearWindowStatus() => _workflowStatus.SetWindowMessage(null);

    /// <summary>Serializes status publication through the existing UI dispatcher without starting another task or thread.</summary>
    /// <param name="action">The captured controller action.</param>
    private void DispatchStatus(Action action)
    {
        if (DispatcherQueue.HasThreadAccess) { action(); }
        else { DispatcherQueue.TryEnqueue(() => action()); }
    }

    /// <summary>Formats the selected retained raw or keyed message without changing navigation, source or progress.</summary>
    /// <param name="message">The controller's settled message, or null when no valid pane/window message applies.</param>
    private void PresentStatus(WorkflowStatusMessage? message)
    {
        if (message?.ResourceKey is { } key)
        {
            Localization.Bind(GlobalStatusTextBlock, TextBlock.TextProperty, key, message.Arguments.ToArray());
        }
        else
        {
            Localization.SetRaw(GlobalStatusTextBlock, TextBlock.TextProperty, message?.Text ?? string.Empty);
        }
    }

    /// <summary>Records original failures even when their captured workflow is inactive or no longer authoritative.</summary>
    /// <param name="workflow">The invariant diagnostic workflow identifier.</param>
    /// <param name="error">The unchanged original exception.</param>
    private static void ReportWorkflowDiagnostic(string workflow, Exception error) =>
        System.Diagnostics.Trace.TraceError("{0}: {1}", workflow, error);

    /// <summary>
    ///     Reflects the displayed <see cref="GlobalProgress" /> operation in the
    ///     status bar; null hides the progress panel (no active operation).
    /// </summary>
    internal void ApplyGlobalProgress(GlobalProgressSnapshot? snapshot)
    {
        if (snapshot == null)
        {
            GlobalProgressPanel.Visibility = Visibility.Collapsed;
            GlobalProgressBar.IsIndeterminate = false;
            return;
        }

        GlobalProgressPanel.Visibility = Visibility.Visible;
        GlobalProgressBar.IsIndeterminate = snapshot.Indeterminate;
        if (!snapshot.Indeterminate)
        {
            GlobalProgressBar.Value = snapshot.Fraction * 100;
        }

        GlobalProgressLabel.Text = snapshot.Indeterminate
            ? snapshot.Label
            : $"{snapshot.Label} — {(int)(snapshot.Fraction * 100)}%";
    }

    // ─── Settings drawer ──────────────────────────────────────────────────

    /// <summary>Retains the entire dependency picker action until its settings and presentation callbacks settle.</summary>
    private async void LocateBlender_Click(object sender, RoutedEventArgs e)
        => await _shellActions.RunAsync(SelectBlenderAsync);

    /// <summary>Adopts a chosen Blender path only while the window remains open.</summary>
    /// <returns>Completion after the picker and any live settings update finish.</returns>
    private async Task SelectBlenderAsync()
    {
        if (_windowLifetime?.IsClosing == true) { return; }
        var path = await FilePickerHelper.PickFileAsync([".exe"]);
        if (path == null || _windowLifetime?.IsClosing == true)
        {
            return;
        }

        try
        {
            UserSettings.BlenderPath = path;
            SetStatus($"Blender path saved: {path}");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not save Blender path: {ex.Message}");
        }

        UpdateBlenderPathStatus();
    }

    private void BlenderAutoDetect_Click(object sender, RoutedEventArgs e)
    {
        if (_windowLifetime?.IsClosing == true || _shellActions.IsBusy) { return; }
        try
        {
            UserSettings.BlenderPath = null;
        }
        catch (Exception ex)
        {
            SetStatus($"Could not update settings: {ex.Message}");
        }

        UpdateBlenderPathStatus();
    }

    private void UpdateBlenderPathStatus()
    {
        var saved = UserSettings.BlenderPath;
        BlenderAutoDetectButton.IsEnabled = !string.IsNullOrWhiteSpace(saved);

        if (!string.IsNullOrWhiteSpace(saved))
        {
            BlenderPathStatusText.Text = BlenderLocator.NormalizeExecutable(saved) != null
                ? $"Pinned: {saved}"
                : $"Pinned path no longer exists: {saved}";
            return;
        }

        var detected = BlenderLocator.Resolve(null);
        BlenderPathStatusText.Text = detected != null
            ? $"Auto-detected: {detected}"
            : "Blender not found — install Blender 3.2+ or click Locate Blender.";
    }

    private async void LocateMidiSoundFont_Click(object sender, RoutedEventArgs e)
        => await _shellActions.RunAsync(() => SelectMidiDependencyAsync(soundFont: true));

    private async void LocateFluidSynthLibrary_Click(object sender, RoutedEventArgs e)
        => await _shellActions.RunAsync(() => SelectMidiDependencyAsync(soundFont: false));

    /// <summary>Persists a MIDI dependency only if its picker returns before window retirement.</summary>
    /// <param name="soundFont">True selects an SF2 bank; false selects the native FluidSynth library.</param>
    /// <returns>Completion after the full live selection and status update.</returns>
    private async Task SelectMidiDependencyAsync(bool soundFont)
    {
        if (_windowLifetime?.IsClosing == true) { return; }
        var label = soundFont ? "SoundFont" : "FluidSynth library";
        try
        {
            var path = await FilePickerHelper.PickFileAsync([soundFont ? ".sf2" : ".dll"]);
            if (path == null || _windowLifetime?.IsClosing == true)
            {
                return;
            }

            if (soundFont)
            {
                UserSettings.MidiSoundFontPath = path;
            }
            else
            {
                UserSettings.FluidSynthLibraryPath = path;
            }

            SetStatus($"{label} path saved: {path}");
        }
        catch (Exception ex)
        {
            if (_windowLifetime?.IsClosing == true) { throw; }
            SetStatus($"Could not select {label}: {ex.Message}");
        }

        UpdateMidiPathStatus();
    }

    /// <summary>Reports an unexpected initialization or dependency-picker failure only before the window starts closing.</summary>
    /// <param name="exception">The original initialization, picker or presentation failure.</param>
    private void ReportShellActionFailure(Exception exception)
    {
        if (_windowLifetime?.IsClosing != true)
        {
            SetLocalizedStatus("Status.WindowOperationFailed", exception.Message);
        }
    }

    private void ClearMidiSoundFont_Click(object sender, RoutedEventArgs e) => ClearMidiDependency(soundFont: true);

    private void ClearFluidSynthLibrary_Click(object sender, RoutedEventArgs e) =>
        ClearMidiDependency(soundFont: false);

    private void ClearMidiDependency(bool soundFont)
    {
        if (_windowLifetime?.IsClosing == true || _shellActions.IsBusy) { return; }
        try
        {
            if (soundFont)
            {
                UserSettings.MidiSoundFontPath = null;
            }
            else
            {
                UserSettings.FluidSynthLibraryPath = null;
            }

            SetStatus(soundFont ? "SoundFont selection cleared." : "FluidSynth library selection cleared.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not update MIDI settings: {ex.Message}");
        }

        UpdateMidiPathStatus();
    }

    private void UpdateMidiPathStatus()
    {
        var font = UserSettings.MidiSoundFontPath;
        var library = UserSettings.FluidSynthLibraryPath;
        ClearMidiSoundFontButton.IsEnabled = font != null;
        ClearFluidSynthLibraryButton.IsEnabled = library != null;
        MidiSoundFontPathStatusText.Text = DescribePath(font, "No SoundFont selected.");
        FluidSynthLibraryPathStatusText.Text = DescribePath(library, "No FluidSynth library selected.");

        static string DescribePath(string? path, string missing)
        {
            if (path == null)
            {
                return missing;
            }

            return File.Exists(path) ? $"Selected: {path}" : $"Selected file is missing: {path}";
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
