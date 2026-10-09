using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Settings;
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

    /// <summary>The display language owned by this window.</summary>
    public DisplayLanguage DisplayLanguage { get; } = new(ExploreStrings.Create);
    /// <summary>The common binding owner for this window's retained controls.</summary>
    public LocalizationController Localization { get; }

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
        _shellActions = new ExclusiveWorkflowOperation(static () => { }, static () => { }, ReportShellActionFailure);
        ApplicationFrame.BindLocalization(Localization);
        NavView.SelectionChanged += NavView_SelectionChanged;
        ApplicationFrame.SettingsNavigationItem.Tag = "Settings";
        ExploreNavigationItem.Tag = "Explore";
        Slfx77.Multitool.WinUI.Localization.Localization.SetContext((FrameworkElement)Content, Localization);
        InitializeExploreWorkspace();
        _nativeGraphics = new Slfx77.Multitool.WinUI.Direct3D12.Direct3D12Graphics();
        var windowServices = new Slfx77.Multitool.WinUI.Workflows.WindowWorkflowServices(this, Localization,
            SetStatus, SetLocalizedStatus,
            static (workflow, error) => System.Diagnostics.Trace.TraceError("{0}: {1}", workflow, error));
        ArchiveExtractorTabContent.ConfigureWindow(windowServices);
        UnpackTabContent.ConfigureWindow(windowServices);
        HashReviewerTabContent.ConfigureWindow(windowServices);
        MeshConverterTabContent.ConfigureNativePreview(_nativeGraphics, windowServices);
        LevelsTabContent.ConfigureNativePreview(_nativeGraphics, windowServices);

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
        _meshScan = new MeshTabScanSession(SetStatus, (summary, token) => ScanSummaryDialog.ShowIfNeeded(
            ((FrameworkElement)Content).XamlRoot, summary.SupportedCount, [.. summary.UnsupportedFiles], token));
        MeshConverterTabContent.ConfigureThumbnailCache(_thumbnailCache, ReportMeshBrowserFailure);
        LevelsTabContent.ConfigureThumbnailCache(_thumbnailCache, ReportMeshBrowserFailure);
        MeshConverterTabContent.BindScanSession(_meshScan);
        LevelsTabContent.BindScanSession(_meshScan);

        AudioConverterTabContent.ConfigureMediaDecoders(_mediaDecoders);
        AudioConverterTabContent.ConfigureThumbnailCache(_thumbnailCache, ReportAudioBrowserFailure);
        VideoConverterTabContent.ConfigureMediaDecoders(_mediaDecoders);
        TextureTabContent.ConfigureThumbnailCache(_thumbnailCache);
        RleBitmapTabContent.ConfigureThumbnailCache(_thumbnailCache);
        VideoConverterTabContent.ConfigureThumbnailCache(_thumbnailCache);
        _exploreWorkspace = new ExploreWorkspace(this, NativeContentGrid, new Dictionary<string, ExploreView>
        {
            ["Textures"] = new(TextureTabContent, TextureTabContent.LoadExploreFolderAsync,
                TextureTabContent.LoadExploreArchiveAsync, TextureTabContent.ResetExploreAsync,
                TextureTabContent.LoadExploreFolderAsync, TextureTabContent.LoadExploreArchiveAsync),
            ["RleBitmaps"] = new(RleBitmapTabContent, RleBitmapTabContent.LoadExploreFolderAsync,
                RleBitmapTabContent.LoadExploreArchiveAsync, RleBitmapTabContent.ResetExploreAsync,
                RleBitmapTabContent.LoadExploreFolderAsync, RleBitmapTabContent.LoadExploreArchiveAsync),
            ["AudioConverter"] = new(AudioConverterTabContent, AudioConverterTabContent.LoadExploreFolderAsync,
                AudioConverterTabContent.LoadExploreArchiveAsync, AudioConverterTabContent.ResetExploreAsync,
                AudioConverterTabContent.LoadExploreFolderAsync, AudioConverterTabContent.LoadExploreArchiveAsync),
            ["VideoConverter"] = new(VideoConverterTabContent, VideoConverterTabContent.LoadExploreFolderAsync,
                VideoConverterTabContent.LoadExploreArchiveAsync, VideoConverterTabContent.ResetExploreAsync,
                VideoConverterTabContent.LoadExploreFolderAsync, VideoConverterTabContent.LoadExploreArchiveAsync),
            ["MeshConverter"] = new(MeshConverterTabContent, MeshConverterTabContent.LoadExploreFolderAsync,
                MeshConverterTabContent.LoadExploreArchiveAsync, MeshConverterTabContent.ResetExploreAsync,
                MeshConverterTabContent.LoadExploreFolderAsync, MeshConverterTabContent.LoadExploreArchiveAsync, BindSource: MeshConverterTabContent.BindPreviewSource),
            ["Levels"] = new(LevelsTabContent, LevelsTabContent.LoadExploreFolderAsync, LevelsTabContent.LoadExploreArchiveAsync, LevelsTabContent.ResetExploreAsync,
                LevelsTabContent.LoadExploreFolderAsync, LevelsTabContent.LoadExploreArchiveAsync, BindSource: LevelsTabContent.BindPreviewSource),
            ["ScriptDecompiler"] = new(ScriptDecompilerTabContent, ScriptDecompilerTabContent.LoadExploreFolderAsync,
                ScriptDecompilerTabContent.LoadExploreArchiveAsync, ScriptDecompilerTabContent.ResetExploreAsync,
                ScriptDecompilerTabContent.LoadExploreFolderAsync, ScriptDecompilerTabContent.LoadExploreArchiveAsync)
        }, ShowExploreDependencyTools);
        ExploreWorkspaceHost.Content = _exploreWorkspace.Shell;
        foreach (var item in _exploreWorkspace.Shell.NavigationItems)
        {
            ExploreNavigationItem.MenuItems.Add(item);
        }
        NavView.SelectedItem = _exploreWorkspace.SelectedNavigationItem;
        GlobalPreferencesHost.Content = _exploreWorkspace.PreferencesContent;
        Canvas.SetZIndex(GlobalPreferencesHost, 20);
        Canvas.SetZIndex(SettingsDrawer, 30);
        NativeContentGrid.Loaded += OnExploreLoaded;
    }

    /// <summary>Reports browser preparation failures through this window's existing localized status.</summary>
    private void ReportMeshBrowserFailure(Exception error) =>
        SetStatus(Localization.Language.Catalog.Format("MeshBrowser.Failed", error.Message));

    /// <summary>Reports Audio presentation failures through the existing window status owner.</summary>
    /// <param name="error">The original browser, preference or cache failure.</param>
    private void ReportAudioBrowserFailure(Exception error) =>
        SetStatus(Localization.Language.Catalog.Format("AudioBrowser.Failed", error.Message));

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

    /// <summary>Publishes a browsing source for every Explore pane, leaving standalone tools independent.</summary>
    internal Task OpenExploreSourceAsync(string path, bool archive) =>
        _windowLifetime?.IsClosing == true ? Task.CompletedTask : _exploreWorkspace?.OpenAsync(path, archive) ?? Task.CompletedTask;

    public static MainWindow? Instance { get; private set; }

    /// <summary>Selects Explore or an independent tool without unloading retained native previews.</summary>
    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_windowLifetime?.IsClosing == true || _exploreWorkspace is null || args.SelectedItem is not NavigationViewItem)
        {
            return;
        }

        SettingsDrawer.Visibility = Visibility.Collapsed;
        _exploreWorkspace.TrySelectNavigation(args.SelectedItem);
        GlobalPreferencesHost.Visibility = args.SelectedItem is NavigationViewItem { Tag: "Settings" }
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateWorkspaceVisibility();
        SetStatus("");
    }

    /// <summary>Shows global preferences as their own page while keeping native views alive in the visual tree.</summary>
    private void UpdateWorkspaceVisibility()
    {
        var tag = GlobalPreferencesHost.Visibility == Visibility.Visible
            ? null : (NavView.SelectedItem as NavigationViewItem)?.Tag as string;
        var explore = GlobalPreferencesHost.Visibility != Visibility.Visible &&
            (tag == "Explore" || _exploreWorkspace?.IsNavigationItem(NavView.SelectedItem) == true);
        ExploreWorkspaceHost.Visibility = explore ? Visibility.Visible : Visibility.Collapsed;
        ArchiveExtractorTabContent.Visibility = tag == "Archives" ? Visibility.Visible : Visibility.Collapsed;
        UnpackTabContent.Visibility = tag == "Unpack" ? Visibility.Visible : Visibility.Collapsed;
        HashReviewerTabContent.Visibility = tag == "HashReviewer" ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    ///     Switch to the tab carrying <paramref name="tag" />, for cross-tab
    ///     affordances ("N level(s) are in the Levels tab").
    /// </summary>
    /// <remarks>
    ///     Callers that want a status line must set it AFTER this returns:
    ///     <see cref="NavView_SelectionChanged" /> clears the status bar on every
    ///     switch.
    /// </remarks>
    public void SelectTab(string tag)
    {
        if (_windowLifetime?.IsClosing == true)
        {
            return;
        }
        if (_exploreWorkspace?.Select(tag) == true)
        {
            ExploreNavigationItem.IsExpanded = true;
            NavView.SelectedItem = _exploreWorkspace.SelectedNavigationItem;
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

    /// <summary>Publishes a display message that can be reformatted while the workspace remains open.</summary>
    /// <param name="key">The invariant resource key.</param>
    /// <param name="arguments">Values retained for the displayed message.</param>
    internal void SetLocalizedStatus(string key, params object?[] arguments) =>
        LiveText.Bind(GlobalStatusTextBlock, TextBlock.TextProperty, key, arguments);

    /// <summary>Publishes exact raw status or clears it, retiring any former live localized message.</summary>
    /// <param name="message">The unchanged source or diagnostic text; an empty string clears status.</param>
    public void SetStatus(string message)
    {
        Localization.SetRaw(GlobalStatusTextBlock, TextBlock.TextProperty, message);
    }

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
