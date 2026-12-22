using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.WinUI.Dialogs;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Settings;
using Slfx77.Multitool.WinUI.Styles;
using Slfx77.Multitool.WinUI.Workflows;
using Windows.Graphics;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Settings;

namespace NeversoftMultitool;

public sealed partial class MainWindow : Window, IAsyncDisposable
{
    private Slfx77.Multitool.WinUI.Shell.WindowChrome? _windowChrome;
    private DialogFrame? _keyboardShortcutsDialog;
    private Slfx77.Multitool.WinUI.Shell.WindowLifetime? _windowLifetime;

    /// <summary>The shared navigation owning implemented application destinations.</summary>
    private NavigationView NavView => ApplicationFrame.Navigation;
    /// <summary>The shared Explore parent of this application's supported views.</summary>
    private NavigationViewItem ExploreNavigationItem => ApplicationFrame.ExploreNavigationItem;
    /// <summary>The shared status display for the application's current operation.</summary>
    private TextBlock GlobalStatusTextBlock => ApplicationFrame.StatusElement;

    private ExploreWorkspace? _exploreWorkspace;
    private readonly GameDataTab _gameDataTab;
    private MeshTabScanSession? _meshScan;
    private Slfx77.Multitool.WinUI.Direct3D12.Direct3D12Graphics? _nativeGraphics;
    private readonly Slfx77.Multitool.Core.Caching.ApplicationThumbnailCache _thumbnailCache = new("NeversoftMultitool");
    private readonly DecodedMediaProviderChain _mediaDecoders;
    private readonly ExclusiveWorkflowOperation _shellActions;
    private readonly WorkflowStatusController _workflowStatus;
    private readonly WindowWorkflowServices _windowServices;
    private readonly WindowProgressController _windowProgress;
    private NavigationViewItem? _presentedNavigation;
    private bool _synchronizingNavigation;
    private readonly List<WorkflowPathSelector> _blenderPathSelectors = [];
    private readonly List<(WorkflowPathSelector SoundFont, WorkflowPathSelector FluidSynth)> _midiPathSelectors = [];


    /// <summary>The display language owned by this window.</summary>
    public DisplayLanguage DisplayLanguage { get; } = new(ExploreStrings.Create);
    /// <summary>The common binding owner for this window's retained controls.</summary>
    public LocalizationController Localization { get; }
    /// <summary>Gets the borrowed native services for explicit window-owned source and dependency commands.</summary>
    internal IWindowWorkflowServices WindowServices => _windowServices;

    /// <summary>Creates the application with Windows-first playback and an optional installed FFmpeg fallback.</summary>
    public MainWindow() : this([new Core.Formats.Video.StrMediaDecoderProvider(),
        new Core.Formats.Vid1.Vid1MediaDecoderProvider(), new Core.Formats.Audio.XaMediaDecoderProvider(),
        new Core.Formats.Audio.PssMediaDecoderProvider(), new Core.Formats.Audio.PsmfMediaDecoderProvider(),
        new Core.Formats.Audio.VagMediaDecoderProvider(), new Core.Formats.Audio.DspMediaDecoderProvider(),
        new Core.Formats.Audio.XboxPcmMediaDecoderProvider()])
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
        _gameDataTab = new GameDataTab(Localization);
        _workflowStatus = new WorkflowStatusController(
            ["Files", "MeshConverter", "Levels", "GameData",
                "ScriptDecompiler", "Archives", "Unpack", "HashReviewer"],
            DispatchStatus, PresentStatus, () => _windowLifetime?.IsClosing == true);
        _windowProgress = new WindowProgressController(action => DispatcherQueue.TryEnqueue(() => action()),
            (snapshot, isCurrent) => WindowProgressRenderer.Apply(ApplicationFrame.ProgressElement,
                ApplicationFrame.ProgressBarElement, ApplicationFrame.ProgressLabelElement, snapshot, isCurrent),
            error => ReportWorkflowDiagnostic("WindowProgress", error));
        _windowServices = new WindowWorkflowServices(this, Localization, SetStatus, SetLocalizedStatus,
            ReportWorkflowDiagnostic, _windowProgress);
        _shellActions = new ExclusiveWorkflowOperation(static () => { }, static () => { }, ReportShellActionFailure);
        ApplicationFrame.BindLocalization(Localization);
        // Records pages use Back and Forward in the title bar, as in BMT (owner, December 21).
        ApplicationFrame.ShowRecordHistory();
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
        var filesServices = CreateWorkflowServices("Files");
        FilesTabContent.ConfigureStatus(filesServices);
        ScriptDecompilerTabContent.ConfigureStatus(CreateWorkflowServices("ScriptDecompiler"));
        var modelServices = CreateWorkflowServices("MeshConverter");
        var levelServices = CreateWorkflowServices("Levels");
        MeshConverterTabContent.ConfigureStatus(modelServices);
        LevelsTabContent.ConfigureStatus(levelServices);
        MeshConverterTabContent.ConfigureNativePreview(_nativeGraphics, modelServices);
        LevelsTabContent.ConfigureNativePreview(_nativeGraphics, levelServices);
        FilesTabContent.Viewer.ConfigureNativePreview(_nativeGraphics, filesServices);
        InitializeDependencyControls();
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
        _windowChrome.SetCaptionShortcut(KeyboardShortcutsButton);
        var help = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.F1 };
        help.Invoked += KeyboardShortcuts_Invoked;
        ApplicationFrame.KeyboardAccelerators.Add(help);
        _windowLifetime = new Slfx77.Multitool.WinUI.Shell.WindowLifetime(this, ApplicationFrame,
            DisposeWindowOwnersAsync, ReportShutdownFailure,
            () => MeshConverterTabContent.NativeResourcesRetired && LevelsTabContent.NativeResourcesRetired &&
                  FilesTabContent.Viewer.NativeResourcesRetired && _nativeGraphics is null,
            RetryNativeCleanupAsync);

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

        FilesTabContent.Video.ConfigureMediaDecoders(_mediaDecoders);
        FilesTabContent.Audio.ConfigureMediaDecoders(_mediaDecoders);
        FilesTabContent.ConfigureThumbnailCache(_thumbnailCache);
        _exploreWorkspace = new ExploreWorkspace(this, NativeContentGrid, _thumbnailCache, new Dictionary<string, ExploreView>
        {
            ["Files"] = new(FilesTabContent, FilesTabContent.LoadExploreFolderAsync,
                FilesTabContent.LoadExploreArchiveAsync, FilesTabContent.ResetExploreAsync,
                FilesTabContent.LoadExploreFolderAsync, FilesTabContent.LoadExploreArchiveAsync)
                { BindStatus = FilesTabContent.ConfigureStatus },
            ["MeshConverter"] = new(MeshConverterTabContent, MeshConverterTabContent.LoadExploreFolderAsync,
                MeshConverterTabContent.LoadExploreArchiveAsync, MeshConverterTabContent.ResetExploreAsync,
                MeshConverterTabContent.LoadExploreFolderAsync, MeshConverterTabContent.LoadExploreArchiveAsync, BindSource: MeshConverterTabContent.BindPreviewSource)
                { BindStatus = MeshConverterTabContent.ConfigureStatus, BindSourceActions = MeshConverterTabContent.ConfigureSourceActions },
            ["Levels"] = new(LevelsTabContent, LevelsTabContent.LoadExploreFolderAsync, LevelsTabContent.LoadExploreArchiveAsync, LevelsTabContent.ResetExploreAsync,
                LevelsTabContent.LoadExploreFolderAsync, LevelsTabContent.LoadExploreArchiveAsync, BindSource: LevelsTabContent.BindPreviewSource)
                { BindStatus = LevelsTabContent.ConfigureStatus, BindSourceActions = LevelsTabContent.ConfigureSourceActions, BindNavigation = LevelsTabContent.ConfigureNavigation },
            ["GameData"] = new(_gameDataTab, _gameDataTab.LoadExploreAsync, _gameDataTab.LoadExploreAsync,
                _gameDataTab.ResetExploreAsync, BindSource: _gameDataTab.BindSource),
            ["ScriptDecompiler"] = new(ScriptDecompilerTabContent, ScriptDecompilerTabContent.LoadExploreFolderAsync,
                ScriptDecompilerTabContent.LoadExploreArchiveAsync, ScriptDecompilerTabContent.ResetExploreAsync,
                ScriptDecompilerTabContent.LoadExploreFolderAsync, ScriptDecompilerTabContent.LoadExploreArchiveAsync)
                { BindStatus = ScriptDecompilerTabContent.ConfigureStatus, BindSourceActions = ScriptDecompilerTabContent.ConfigureSourceActions,
                  Host = ("GameData", _gameDataTab.SelectScripts) }
        });
        _gameDataTab.ConfigureAssetNavigation(_exploreWorkspace.OpenAssetAsync);
        _gameDataTab.HostScriptDecompiler(ScriptDecompilerTabContent, () =>
            _exploreWorkspace?.LoadHostedViewAsync("ScriptDecompiler") ?? Task.CompletedTask);
        LevelsTabContent.ConfigureAssetNavigation(_exploreWorkspace.OpenAssetAsync);
        FilesTabContent.ConfigureLevelNavigation(_exploreWorkspace.OpenLevelAssetAsync);
        ExploreWorkspaceHost.Content = _exploreWorkspace.Shell;
        ApplicationFrame.MountExploreNavigation(_exploreWorkspace.Shell);
        _exploreWorkspace.Shell.EffectivePresentationChanged += OnExplorePresentationChanged;
        _exploreWorkspace.Shell.NavigationSelectionChanged += OnExploreNavigationChanged;
        GlobalPreferencesHost.Content = _exploreWorkspace.PreferencesContent;
        Canvas.SetZIndex(GlobalPreferencesHost, 20);
        NativeContentGrid.Loaded += OnExploreLoaded;
    }

    /// <summary>Loads portable global preferences and any startup source once the window's visual root is ready.</summary>
    private async void OnExploreLoaded(object sender, RoutedEventArgs args)
    {
        NativeContentGrid.Loaded -= OnExploreLoaded;
        await _shellActions.RunAsync(InitializeExploreAsync);
        // After the start-up action: closing the window waits for every running shell action.
        if (App.Picture is { } picture)
        {
            await TakePictureAsync(picture);
        }
    }

    /// <summary>Loads persistent browser preferences while retaining the window until every admitted initializer settles.</summary>
    /// <returns>Completion after initialization or an intervening shutdown prevents the next step.</returns>
    private async Task InitializeExploreAsync()
    {
        if (_windowLifetime?.IsClosing != true && _exploreWorkspace is not null)
        {
            await _exploreWorkspace.InitializeAsync();
            if (_windowLifetime?.IsClosing == true) { return; }
            await FilesTabContent.InitializeBrowserAsync(Localization);
            if (_windowLifetime?.IsClosing == true) { return; }
            await MeshConverterTabContent.InitializeBrowserAsync(Localization);
            if (_windowLifetime?.IsClosing == true) { return; }
            await LevelsTabContent.InitializeBrowserAsync(Localization);
            if (_windowLifetime?.IsClosing == true) { return; }
            await UpdateBlenderPathStatusAsync();
            await UpdateMidiPathStatusAsync();
            if (_windowLifetime?.IsClosing == true) { return; }
            // The picker distinguishes the two source kinds the same way: a directory browses loose files,
            // anything else is handed to the archive families.
            if (App.StartupSource is { } source)
            {
                await OpenExploreSourceAsync(source, !Directory.Exists(source));
            }
        }
    }

    /// <summary>Opens the requested page, lets it fill, writes its picture and closes the window.</summary>
    /// <param name="request">The page, the window size and the file.</param>
    /// <returns>Completion after the picture is written and the window starts closing.</returns>
    private async Task TakePictureAsync(PagePicture request)
    {
        Slfx77.Multitool.WinUI.Shell.WindowPicture.Resize(this, request.Width, request.Height);
        if (string.Equals(request.Page, "settings", StringComparison.OrdinalIgnoreCase))
        {
            NavView.SelectedItem = ApplicationFrame.SettingsNavigationItem;
        }
        else if (string.Equals(request.Page, "shortcuts", StringComparison.OrdinalIgnoreCase))
        {
            // A dialog is a popup, which the window's picture cannot hold, so the same frame is drawn inside the window.
            var frame = new Border
            {
                Child = CreateKeyboardShortcuts(),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8)
            }.Paint(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush")
                .Paint(Border.BorderBrushProperty, "SurfaceStrokeColorDefaultBrush");
            Canvas.SetZIndex(frame, 30);
            NativeContentGrid.Children.Add(frame);
        }
        else
        {
            // "GameData/Records" opens a Data tab once the source has filled it.
            var parts = request.Page.Split('/', 2);
            SelectTab(parts[0]);
            if (parts.Length == 2)
            {
                await Task.Delay(TimeSpan.FromSeconds(2));
                _gameDataTab.SelectTab(parts[1]);
            }
        }
        await Task.Delay(request.Wait);
        await Slfx77.Multitool.WinUI.Shell.WindowPicture.SaveAsync(ApplicationFrame, request.Path, request.Width);
        Console.WriteLine($"[NeversoftMultitool] Picture of {request.Page}: {request.Path}");
        if (_windowLifetime is { } lifetime)
        {
            await lifetime.CloseAsync();
        }
    }

    /// <summary>Awaits the shared window coordinator's retained application-cleanup operation.</summary>
    /// <returns>Completion after every window owner has been visited, including any collected cleanup failures.</returns>
    public ValueTask DisposeAsync() => _windowLifetime?.DisposeAsync() ?? ValueTask.CompletedTask;

    private async void KeyboardShortcuts_Click(object sender, RoutedEventArgs args) => await ShowKeyboardShortcutsAsync();

    private async void KeyboardShortcuts_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender,
        Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await ShowKeyboardShortcutsAsync();
    }

    private DialogFrame CreateKeyboardShortcuts() => KeyboardShortcutDialog.Create(Localization,
        ApplicationFrame.Title, KeyboardShortcutList.Create(DisplayLanguage));

    /// <summary>Shows Shared's shortcuts window with this window's list; a second request while it is open does nothing.</summary>
    private async Task ShowKeyboardShortcutsAsync()
    {
        if (_keyboardShortcutsDialog is not null || ApplicationFrame.XamlRoot is not { } root)
        {
            return;
        }

        var dialog = CreateKeyboardShortcuts();
        _keyboardShortcutsDialog = dialog;
        try
        {
            await dialog.ShowAsync(root);
        }
        finally
        {
            _keyboardShortcutsDialog = null;
        }
    }

    /// <summary>Releases mounted previews before their source owner and attempts every remaining window resource.</summary>
    /// <returns>Completion after all owners are visited; collected failures are reported by the shared window coordinator.</returns>
    private async Task DisposeWindowOwnersAsync()
    {
        _keyboardShortcutsDialog?.Close();
        NativeContentGrid.Loaded -= OnExploreLoaded;
        NavView.SelectionChanged -= NavView_SelectionChanged;
        if (_exploreWorkspace is { } workspace)
        {
            workspace.Shell.EffectivePresentationChanged -= OnExplorePresentationChanged;
            workspace.Shell.NavigationSelectionChanged -= OnExploreNavigationChanged;
        }
        List<Exception> failures = [];
        try { _windowProgress.Dispose(); }
        catch (Exception exception) { failures.Add(exception); }
        var shellDisposal = _shellActions.DisposeAsync();
        var workspaceDisposal = _exploreWorkspace?.DisposeAsync() ?? ValueTask.CompletedTask;
        var filesDisposal = FilesTabContent.DisposeAsync();
        var scriptDisposal = ScriptDecompilerTabContent.DisposeAsync();
        var gameDataDisposal = _gameDataTab.DisposeAsync();
        var hashReviewerDisposal = HashReviewerTabContent.DisposeAsync();
        var archiveDisposal = ArchiveExtractorTabContent.DisposeAsync();
        var unpackDisposal = UnpackTabContent.DisposeAsync();
        var scanDisposal = _meshScan?.DisposeAsync() ?? ValueTask.CompletedTask;
        var modelDisposal = MeshConverterTabContent.DisposeAsync();
        var levelDisposal = LevelsTabContent.DisposeAsync();
        try
        {
            await scriptDisposal;
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
        try { await filesDisposal; }
        catch (Exception exception) { failures.Add(exception); }
        try { await gameDataDisposal; }
        catch (Exception exception) { failures.Add(exception); }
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
        ReleaseNativeGraphics(failures);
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

    /// <summary>Retries retained native owners after a deferred close without replaying successful window teardown.</summary>
    /// <returns>Completion after both panes and eligible graphics release are attempted, preserving independent failures.</returns>
    /// <remarks>The pane owners retain successful tasks and retry only unfinished cleanup. Both attempts start before
    /// either is awaited; a synchronous or asynchronous failure cannot prevent the independent pane from progressing.
    /// Bookkeeping takes O(1) time and space for two panes, excluding their cleanup and native-disposal costs.</remarks>
    private async Task RetryNativeCleanupAsync()
    {
        List<Task> attempts = [];
        List<Exception> failures = [];
        foreach (var retire in new Func<ValueTask>[]
        {
            MeshConverterTabContent.DisposeAsync,
            LevelsTabContent.DisposeAsync,
            FilesTabContent.Viewer.RetireNativeAsync
        })
        {
            try
            {
                attempts.Add(retire().AsTask());
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }
        }
        foreach (var attempt in attempts)
        {
            try
            {
                await attempt;
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }
        }
        ReleaseNativeGraphics(failures);
        if (failures.Count > 0)
        {
            throw new AggregateException("Window native cleanup failed.", failures);
        }
    }

    /// <summary>Releases the graphics owner only after every borrowing pane (Models, Levels, Files) proves completed native retirement.</summary>
    /// <param name="failures">Receives a failed release while the same graphics owner remains available for retry.</param>
    /// <remarks>Runs on the owning UI thread. O(1) bookkeeping excludes the native owner's disposal costs.</remarks>
    private void ReleaseNativeGraphics(List<Exception> failures)
    {
        if (_nativeGraphics is null || !MeshConverterTabContent.NativeResourcesRetired ||
            !LevelsTabContent.NativeResourcesRetired || !FilesTabContent.Viewer.NativeResourcesRetired)
        {
            return;
        }
        try
        {
            _nativeGraphics.Dispose();
            _nativeGraphics = null;
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }

    /// <summary>Reports asynchronous window cleanup failures through the existing diagnostic streams.</summary>
    /// <param name="exception">The collected owner-cleanup failure or native close failure.</param>
    private static void ReportShutdownFailure(Exception exception)
    {
        System.Diagnostics.Trace.TraceError("Window shutdown failed: {0}", exception);
        Console.Error.WriteLine(exception);
    }

    /// <summary>Places persistent dependency controls beside their existing model/level export and audio workflows.</summary>
    /// <remarks>The window retains picker admission, localization and settings ownership. Navigation and language
    /// changes neither recreate these controls nor change source, jobs or preview state.</remarks>
    private void InitializeDependencyControls()
    {
        MeshConverterTabContent.ConfigureDependencyOptions(CreateBlenderOptions("Models.Export.Blender"));
        LevelsTabContent.ConfigureDependencyOptions(CreateBlenderOptions("Levels.Export.Blender"));
        FilesTabContent.Audio.ConfigureMidiOptions(CreateMidiOptions("Files.Preview.Audio.Midi"));
    }

    /// <summary>Creates a dependency expander backed by the window's shared MIDI settings.</summary>
    private Expander CreateMidiOptions(string automationPrefix)
    {
        var midi = new StackPanel { Spacing = 8, MinWidth = 0 };
        var soundFont = new WorkflowPathSelector();
        soundFont.Initialize(Localization, automationPrefix + ".SoundFont", "UI.SoundFontBank",
            "UI.ChooseSoundFont", "UI.Clear");
        soundFont.BrowseRequested += LocateMidiSoundFont_Click;
        soundFont.ResetRequested += ClearMidiSoundFont_Click;
        Localization.Bind(soundFont, ToolTipService.ToolTipProperty, "UI.ChooseAnSf2InstrumentBank");
        midi.Children.Add(soundFont);
        var fluidSynth = new WorkflowPathSelector();
        fluidSynth.Initialize(Localization, automationPrefix + ".FluidSynth", "UI.FluidSynthLibrary",
            "UI.ChooseFluidSynth", "UI.Clear");
        fluidSynth.BrowseRequested += LocateFluidSynthLibrary_Click;
        fluidSynth.ResetRequested += ClearFluidSynthLibrary_Click;
        Localization.Bind(fluidSynth, ToolTipService.ToolTipProperty, "UI.ChooseTheNativeFluidSynthDllLibrary");
        midi.Children.Add(fluidSynth);
        _midiPathSelectors.Add((soundFont, fluidSynth));
        var description = new TextBlock { TextWrapping = TextWrapping.Wrap };
        description.Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"];
        Localization.Bind(description, TextBlock.TextProperty,
            "UI.MIDIPreviewAndWAVExportUsePortableSoundFontAuditionChooseABankAndAFluidS");
        midi.Children.Insert(0, description);
        var midiScroll = new ScrollViewer
        {
            Content = midi, MaxHeight = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        return CreateDependencyExpander(midiScroll, automationPrefix + ".Options", "UI.MIDIAudio");
    }

    /// <summary>Creates another instance of the same shared Blender path control for a retained export pane.</summary>
    /// <param name="automationPrefix">The stable identity of this model or level export instance.</param>
    /// <returns>A native collapsed expander whose picker callbacks use the existing window admission owner.</returns>
    private Expander CreateBlenderOptions(string automationPrefix)
    {
        var selector = new WorkflowPathSelector { ShowLabel = false };
        selector.Initialize(Localization, automationPrefix, "UI.Blender", "UI.LocateBlender", "UI.UseAutoDetect",
            "UI.BlendExportRunsBlenderInTheBackgroundThePathIsAutoDetectedFromPATHAndSta");
        selector.BrowseRequested += LocateBlender_Click;
        selector.ResetRequested += BlenderAutoDetect_Click;
        _blenderPathSelectors.Add(selector);
        return CreateDependencyExpander(selector, automationPrefix + ".Options", "UI.Blender");
    }

    /// <summary>Wraps relevant workflow content in the platform expander without introducing another settings drawer.</summary>
    /// <param name="content">The retained native options which stay mounted through navigation.</param>
    /// <param name="automationId">The stable automation identity for this workflow.</param>
    /// <param name="headerKey">The application label refreshed by the current localization owner.</param>
    /// <returns>A standard themed expander with session-only expansion and a stretchable content area.</returns>
    private Expander CreateDependencyExpander(FrameworkElement content, string automationId, string headerKey)
    {
        var expander = new Expander
        {
            Content = content, IsExpanded = false, MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        Localization.Bind(expander, Expander.HeaderProperty, headerKey);
        Localization.Bind(expander, AutomationProperties.NameProperty, headerKey);
        AutomationProperties.SetAutomationId(expander, automationId);
        return expander;
    }

    /// <summary>Gets whether the existing window coordinator has closed workflow admission.</summary>
    internal bool IsWindowClosing => _windowLifetime?.IsClosing == true;

    /// <summary>Publishes a browsing source for every Explore pane, leaving standalone tools independent.</summary>
    internal Task OpenExploreSourceAsync(string path, bool archive) =>
        _windowLifetime?.IsClosing == true ? Task.CompletedTask : _exploreWorkspace?.OpenAsync(path, archive) ?? Task.CompletedTask;

    public static MainWindow? Instance { get; private set; }

    /// <summary>Selects Explore or an independent tool without unloading retained native previews.</summary>
    private async void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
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
                _workflowStatus.SetWindowMessage(null);
            ApplyWorkspacePresentation(item, explore);
            _presentedNavigation = explore ? _exploreWorkspace.SelectedNavigationItem : item;
            SynchronizeNavigation(_presentedNavigation);
            if (item.Tag is "Settings")
            {
                await _shellActions.RunAsync(_exploreWorkspace.RefreshSettingsAsync);
            }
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

    // ─── Settings drawer ──────────────────────────────────────────────────

    /// <summary>Retains the entire dependency picker action until its settings and presentation callbacks settle.</summary>
    private async void LocateBlender_Click(object sender, RoutedEventArgs e)
        => await _shellActions.RunAsync(SelectBlenderAsync);

    /// <summary>Adopts a chosen Blender path only while the window remains open.</summary>
    /// <returns>Completion after the picker and any live settings update finish.</returns>
    private async Task SelectBlenderAsync()
    {
        if (_windowLifetime?.IsClosing == true) { return; }
        var path = await _windowServices.PickFileAsync([".exe"]);
        if (path == null || _windowLifetime?.IsClosing == true)
        {
            return;
        }

        try
        {
            UserSettings.BlenderPath = path;
            SetLocalizedStatus("Dependency.BlenderSaved", path);
        }
        catch (Exception ex)
        {
            SetLocalizedStatus("Dependency.BlenderSaveFailed", ex.Message);
        }

        await UpdateBlenderPathStatusAsync();
    }

    /// <summary>Restores Blender auto-detection through the existing window action owner.</summary>
    private async void BlenderAutoDetect_Click(object sender, RoutedEventArgs e)
        => await _shellActions.RunAsync(ResetBlenderPathAsync);

    /// <summary>Clears the configured executable and refreshes presentation after admitted background discovery.</summary>
    /// <returns>Completion after settings and both retained export controls have been updated.</returns>
    private async Task ResetBlenderPathAsync()
    {
        if (_windowLifetime?.IsClosing == true) { return; }
        try { UserSettings.BlenderPath = null; }
        catch (Exception ex) { SetLocalizedStatus("Dependency.SettingsUpdateFailed", ex.Message); }
        await UpdateBlenderPathStatusAsync();
    }

    /// <summary>Refreshes only Blender path presentation and reset admission in both retained export controls.</summary>
    /// <returns>Completion after executable discovery finishes off-thread and admitted controls are refreshed.</returns>
    private async Task UpdateBlenderPathStatusAsync()
    {
        var saved = UserSettings.BlenderPath;
        var pinned = !string.IsNullOrWhiteSpace(saved);
        var resolved = await Task.Run(() => !string.IsNullOrWhiteSpace(saved)
            ? BlenderLocator.NormalizeExecutable(saved) : BlenderLocator.Resolve(null));
        if (_windowLifetime?.IsClosing == true) { return; }
        var path = pinned ? saved : resolved;
        string key;
        if (pinned)
        {
            key = resolved is not null ? "Dependency.BlenderPinned" : "Dependency.BlenderPinnedMissing";
        }
        else
        {
            key = path is not null ? "Dependency.BlenderDetected" : "Dependency.BlenderMissing";
        }
        foreach (var selector in _blenderPathSelectors)
        {
            selector.CanReset = pinned;
            Localization.Bind(selector.StatusElement, TextBlock.TextProperty, key, path);
            Localization.Bind(selector.StatusElement, AutomationProperties.HelpTextProperty, key, path);
        }
    }

    /// <summary>Retains the complete SoundFont picker through the existing window action owner.</summary>
    private async void LocateMidiSoundFont_Click(object sender, RoutedEventArgs e)
        => await _shellActions.RunAsync(() => SelectMidiDependencyAsync(soundFont: true));

    /// <summary>Retains the complete native MIDI library picker through the existing window action owner.</summary>
    private async void LocateFluidSynthLibrary_Click(object sender, RoutedEventArgs e)
        => await _shellActions.RunAsync(() => SelectMidiDependencyAsync(soundFont: false));

    /// <summary>Persists a MIDI dependency only if its picker returns before window retirement.</summary>
    /// <param name="soundFont">True selects an SF2 bank; false selects the native FluidSynth library.</param>
    /// <returns>Completion after the full live selection and status update.</returns>
    private async Task SelectMidiDependencyAsync(bool soundFont)
    {
        if (_windowLifetime?.IsClosing == true) { return; }
        try
        {
            var path = await _windowServices.PickFileAsync([soundFont ? ".sf2" : ".dll"]);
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

            SetLocalizedStatus(soundFont ? "Dependency.SoundFontSaved" : "Dependency.FluidSynthSaved", path);
        }
        catch (Exception ex)
        {
            if (_windowLifetime?.IsClosing == true) { throw; }
            SetLocalizedStatus(soundFont ? "Dependency.SoundFontSelectFailed" : "Dependency.FluidSynthSelectFailed", ex.Message);
        }

        await UpdateMidiPathStatusAsync();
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

    /// <summary>Clears the bank through the existing synchronous window admission checks.</summary>
    private async void ClearMidiSoundFont_Click(object sender, RoutedEventArgs e)
        => await _shellActions.RunAsync(() => ClearMidiDependencyAsync(soundFont: true));

    /// <summary>Clears the native library through the existing synchronous window admission checks.</summary>
    private async void ClearFluidSynthLibrary_Click(object sender, RoutedEventArgs e) =>
        await _shellActions.RunAsync(() => ClearMidiDependencyAsync(soundFont: false));

    /// <summary>Clears one admitted MIDI choice without changing any active source or playback session.</summary>
    /// <param name="soundFont">Whether to clear the bank rather than the native library.</param>
    /// <returns>Completion after the admitted settings update and path-state refresh.</returns>
    private async Task ClearMidiDependencyAsync(bool soundFont)
    {
        if (_windowLifetime?.IsClosing == true) { return; }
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

            SetLocalizedStatus(soundFont ? "Dependency.SoundFontCleared" : "Dependency.FluidSynthCleared");
        }
        catch (Exception ex)
        {
            SetLocalizedStatus("Dependency.MidiSettingsUpdateFailed", ex.Message);
        }

        await UpdateMidiPathStatusAsync();
    }

    /// <summary>Checks MIDI paths off-thread, then updates retained presentation without replacing playback.</summary>
    /// <returns>Completion after both existence checks and their admitted localized bindings finish.</returns>
    private async Task UpdateMidiPathStatusAsync()
    {
        var font = UserSettings.MidiSoundFontPath;
        var library = UserSettings.FluidSynthLibraryPath;
        var exists = await Task.Run(() => (Font: File.Exists(font), Library: File.Exists(library)));
        if (_windowLifetime?.IsClosing == true) { return; }
        foreach (var (soundFont, fluidSynth) in _midiPathSelectors)
        {
            BindMidiPathStatus(soundFont, font, "Dependency.SoundFontMissing", exists.Font);
            BindMidiPathStatus(fluidSynth, library, "Dependency.FluidSynthMissing", exists.Library);
        }
    }

    /// <summary>Binds a captured configured path and existence result through the same live localization owner.</summary>
    /// <param name="selector">The retained workflow control.</param>
    /// <param name="path">The captured persisted path; null indicates no explicit choice.</param>
    /// <param name="missingKey">The localized description of an absent choice.</param>
    /// <param name="exists">The off-thread existence result for that exact captured path.</param>
    private void BindMidiPathStatus(WorkflowPathSelector selector, string? path, string missingKey, bool exists)
    {
        selector.CanReset = path is not null;
        var key = missingKey;
        if (path is not null)
        {
            key = exists ? "Dependency.PathSelected" : "Dependency.PathMissing";
        }
        Localization.Bind(selector.StatusElement, TextBlock.TextProperty, key, path);
        Localization.Bind(selector.StatusElement, AutomationProperties.HelpTextProperty, key, path);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
