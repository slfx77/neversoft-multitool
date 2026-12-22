using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.Web.WebView2.Core;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.WinUI.Layout;

namespace NeversoftMultitool;

/// <summary>
///     Shared 3D model viewer: WebView2 hosting model-viewer (mesh-viewer.html)
///     plus an animation transport (play/pause/seek). Animated GLBs autoplay
///     their first clip; the transport hides for static models.
/// </summary>
public sealed partial class ModelViewerControl : UserControl, IDisposable
{
    private const string GlyphPlay = "\uE768";
    private const string GlyphPause = "\uE769";

    /// <summary>The WebView2 loader's answer when it finds no runtime: HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND).</summary>
    private const int RuntimeNotFoundHResult = unchecked((int)0x80070002);

    private string _controlMode = "fly";
    private bool _disposed;
    private double _duration;
    private Task? _initializationTask;
    private bool _isPlaying;
    private string _lightingMode = "day";
    private long _loadGeneration;
    private TaskCompletionSource<bool>? _pageReady;
    private bool _showColourPulses = true;
    private bool _showTextureWibbles = true;
    private DateTime _suppressTimeUntil = DateTime.MinValue;
    private bool _updatingSlider;
    private bool _webMessageHooked;
    private bool _webViewInitialized;
    private bool _wireframeEnabled;
    private readonly IDisposable _roundedClip;

    public ModelViewerControl()
    {
        InitializeComponent();
        // WebView2 renders through its own visual tree and ignores ancestor
        // rounded corners; clip it to match the card it sits in.
        _roundedClip = RoundedClipHelper.Apply(ModelWebView, 8);
        // Selected here rather than in XAML so SelectionChanged can't fire
        // mid-InitializeComponent against not-yet-created elements.
        ProjectionCombo.SelectedIndex = (int)ViewerProjection.Perspective;
        UpdateModeUi("fly");
        LiveText.Strings.Changed += DisplayLanguage_Changed;
        RefreshTransportLabel();
    }

    /// <summary>
    ///     Moves the camera toolbar (projection, named views, Orbit, Fly and Walk, and the 90° turns) out of the row above
    ///     the picture, for a host that shows it in its own command row, as the Levels page's stage does.
    /// </summary>
    /// <returns>The toolbar, without the padding it has above the picture; repeated calls return the same element.</returns>
    /// <remarks>
    ///     The viewer keeps the toolbar's handlers and labels. The host places it once and decides when it shows. A host
    ///     that does not call this keeps the toolbar above the picture, unchanged.
    /// </remarks>
    internal FrameworkElement DetachCameraToolbar()
    {
        if (ViewerRoot.Children.Remove(CameraToolbar))
        {
            CameraToolbar.Padding = new Thickness(0);
        }
        return CameraToolbar;
    }

    /// <summary>
    ///     Leaves the model's description and the loading text out of the line under the picture, for a host that
    ///     shows the model's facts in its own status line, as the Levels page does; errors still show there.
    /// </summary>
    /// <remarks>A host that does not call this keeps the line as it is.</remarks>
    internal void HideModelInfo()
    {
        if (InfoText.Visibility == Visibility.Collapsed)
        {
            return;
        }
        InfoText.Visibility = Visibility.Collapsed;
        InfoPanel.Visibility = ErrorText.Visibility;
        ErrorText.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => InfoPanel.Visibility = ErrorText.Visibility);
    }

    /// <summary>The camera mode the toolbar shows: "orbit", "fly" or "walk".</summary>
    internal string ControlMode => _controlMode;

    /// <summary>Raised after the camera mode changes, from the toolbar or from the page.</summary>
    internal event EventHandler? ControlModeChanged;

    /// <summary>The most recently loaded GLB, for render/export reuse.</summary>
    public byte[]? LastGlbBytes { get; private set; }

    /// <summary>Whether the loaded GLB contains animation clips.</summary>
    public bool HasAnimations { get; private set; }

    /// <summary>Whether the loaded model has colour-pulse bindings the viewer animates.</summary>
    public bool HasColourPulses { get; private set; }

    /// <summary>
    ///     Whether the loaded model has UV-wibble bindings with at least one
    ///     ACTIVE vertex — attribute presence alone admits meshes that render
    ///     motionless, so the page reports the strict signal.
    /// </summary>
    public bool HasTextureWibbles { get; private set; }

    /// <summary>
    ///     Whether the WebView2 page started and can draw a model. False before <see cref="InitializeAsync" /> finished,
    ///     after it failed (a machine without the WebView2 runtime) and after disposal; a model loaded then draws nothing.
    /// </summary>
    public bool IsAvailable => _webViewInitialized && !_disposed;

    /// <summary>
    ///     Whether the last initialization found no Microsoft Edge WebView2 Runtime on this computer; the preview then
    ///     says so in place of <see cref="UnavailableReason" />.
    /// </summary>
    public bool RuntimeMissing { get; private set; }

    /// <summary>
    ///     Why the last initialization failed unexpectedly, as the failure's own message; null when it succeeded, has not
    ///     failed, failed without a cause, or found no runtime (<see cref="RuntimeMissing" />).
    /// </summary>
    public string? UnavailableReason { get; private set; }

    /// <summary>
    ///     Tears the WebView2 down. Each live viewer owns a browser process that
    ///     outlives the window unless it is closed explicitly, so a second viewer
    ///     (the Levels tab) would otherwise leave a second orphan behind.
    /// </summary>
    /// <remarks>
    ///     This bounds process lifetime at teardown; it does not reduce steady-state
    ///     memory while the viewer is up.
    /// </remarks>
    public void Dispose()
    {
        _roundedClip.Dispose();
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Interlocked.Increment(ref _loadGeneration);
        _webViewInitialized = false;
        _pageReady?.TrySetCanceled();
        LastGlbBytes = null;
        LiveText.Strings.Changed -= DisplayLanguage_Changed;

        // Unhook before Close so a message arriving mid-teardown can't run
        // handlers against a control that is already gone.
        if (_webMessageHooked && ModelWebView.CoreWebView2 != null)
        {
            ModelWebView.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
        }

        _webMessageHooked = false;

        try
        {
            ModelWebView.Close();
        }
        catch
        {
            // Already torn down by the framework.
        }
    }

    /// <summary>Refreshes display labels without unloading the embedded renderer or changing playback state.</summary>
    private async void DisplayLanguage_Changed(object? sender, EventArgs args)
    {
        RefreshTransportLabel();
        await RefreshViewerLanguageAsync();
    }

    /// <summary>Updates the transport's accessible name and tooltip from its current playback state.</summary>
    private void RefreshTransportLabel()
    {
        var key = _isPlaying ? "Viewer.Pause" : "Viewer.Play";
        LiveText.Bind(PlayPauseButton, Microsoft.UI.Xaml.Automation.AutomationProperties.NameProperty, key);
        LiveText.Bind(PlayPauseButton, ToolTipService.ToolTipProperty, key);
    }

    /// <summary>Sends only display resources to the current page; no model reload, seek, or camera update occurs.</summary>
    /// <returns>Completion of the existing WebView's text update, or an immediate no-op before initialization.</returns>
    private Task RefreshViewerLanguageAsync()
    {
        var catalog = LiveText.Strings.Catalog;
        var values = new Dictionary<string, string>
        {
            ["placeholder"] = catalog.GetString("UI.ClickOnAnEntryToPreview"),
            ["loading"] = catalog.GetString("Viewer.Loading"),
            ["loadFailed"] = catalog.GetString("Viewer.LoadFailed"),
            ["loadFailedDetail"] = catalog.GetString("Viewer.LoadFailedDetail"),
            ["error"] = catalog.GetString("Viewer.Error")
        };
        return ExecuteScriptSafeAsync("setDisplayStrings(" + JsonSerializer.Serialize(values) + ")");
    }

    /// <summary>Raised (on the UI thread) once a loaded model reports its animations.</summary>
    public event EventHandler? ModelLoaded;

    /// <summary>Raised when P is pressed in the viewer, carrying the current viewpoint.</summary>
    public event EventHandler<CapturedView>? ViewPoseCopied;

    public async Task InitializeAsync()
    {
        // _disposed must be tested too: _initializationTask is cleared only on
        // failure, so after a dispose a re-init would return instantly with
        // _webViewInitialized still false and every later script silently no-op.
        if (_disposed || _webViewInitialized)
        {
            return;
        }

        var initialization = _initializationTask ??= InitializeCoreAsync();
        await initialization;
        if (!_webViewInitialized && ReferenceEquals(_initializationTask, initialization))
        {
            _initializationTask = null;
        }
    }

    private async Task InitializeCoreAsync()
    {
        try
        {
            // Without the runtime the start fails without naming the cause, so the WebView2 loader is asked first.
            if (!IsRuntimeInstalled())
            {
                ShowRuntimeMissing();
                return;
            }

            await ModelWebView.EnsureCoreWebView2Async();
            if (_disposed)
            {
                return;
            }

            // The control can report a failed start through CoreWebView2Initialized and return without a CoreWebView2;
            // reading it then would show a null reference in place of the cause.
            if (ModelWebView.CoreWebView2 is null)
            {
                ShowStartFailed();
                return;
            }

            var settings = ModelWebView.CoreWebView2.Settings;

            // The WebView is an application-owned renderer, not a browser surface.
            // Keep right-click available to the page's camera controls without
            // exposing browser actions such as Save as or Inspect.
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDevToolsEnabled = false;

            // Fly/walk use Ctrl as a slow-move modifier; without this,
            // Ctrl+W(=close)/Ctrl+F(=find) reach the browser instead of the page.
            settings.AreBrowserAcceleratorKeysEnabled = false;

            var assetsDir = Path.Combine(AppContext.BaseDirectory, "Assets");
            ModelWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "model-viewer-assets",
                assetsDir,
                CoreWebView2HostResourceAccessKind.Allow);

            if (!_webMessageHooked)
            {
                ModelWebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
                _webMessageHooked = true;
            }

            _pageReady = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            ModelWebView.CoreWebView2.Navigate(
                new UriBuilder(Uri.UriSchemeHttps, "model-viewer-assets")
                { Path = "mesh-viewer.html" }.Uri.ToString());
            await _pageReady.Task.WaitAsync(TimeSpan.FromSeconds(15));
            if (_disposed)
            {
                return;
            }
            _webViewInitialized = true;
            RuntimeMissing = false;
            UnavailableReason = null;
            await RefreshViewerLanguageAsync();
            await ApplySurfaceAnimationSettingsAsync();
            await ApplyWireframeSettingAsync();

            // The page's own status overlay takes over from here.
            PlaceholderText.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                // A failure with a runtime installed is unexpected, so its own message is kept.
                RuntimeMissing = false;
                UnavailableReason = ex.Message;
                SetError($"WebView2 init failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    ///     Asks the WebView2 loader for the runtime the viewer would start: no version, or the loader's not-found answer,
    ///     means none is installed. Any other probe failure lets the start try, so the probe never blocks a runtime that
    ///     is there.
    /// </summary>
    /// <returns>Whether a runtime is installed, or may be.</returns>
    private static bool IsRuntimeInstalled()
    {
        try
        {
            return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
        }
        catch (Exception error)
        {
            return error.HResult != RuntimeNotFoundHResult;
        }
    }

    /// <summary>Records that no runtime is installed and says so on the viewer, in the display language.</summary>
    private void ShowRuntimeMissing()
    {
        RuntimeMissing = true;
        UnavailableReason = null;
        SetError(LiveText.Strings.Catalog.GetString(MeshPreviewRefusal.RuntimeMissingKey));
    }

    /// <summary>Records a start that failed without a cause and says so on the viewer, in the display language.</summary>
    private void ShowStartFailed()
    {
        RuntimeMissing = false;
        UnavailableReason = null;
        SetError(LiveText.Strings.Catalog.GetString(MeshPreviewRefusal.UnknownStartFailureKey));
    }

    /// <summary>
    ///     Load a GLB into the viewer. Animated models start playing.
    ///     <paramref name="isLevel" /> selects the default camera mode (levels
    ///     start in first-person Fly, characters/props in Orbit) and drives
    ///     page-side level behavior such as walk tuning.
    ///     <paramref name="preserveCamera" /> keeps the current page-side pose
    ///     when rebuilding the same mesh with different visibility settings.
    /// </summary>
    public async Task LoadGlbAsync(
        byte[] glbBytes,
        bool isLevel = false,
        double? walkEyeHeight = null,
        bool preserveCamera = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed)
        {
            return;
        }
        var generation = Interlocked.Increment(ref _loadGeneration);
        LastGlbBytes = glbBytes;
        HasAnimations = false;
        HasColourPulses = false;
        HasTextureWibbles = false;
        HideTransport();

        if (!_webViewInitialized)
        {
            return;
        }

        // Base64 of a multi-MB GLB is CPU-bound — keep it off the UI thread.
        var base64 = await Task.Run(() => Convert.ToBase64String(glbBytes), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed || generation != Volatile.Read(ref _loadGeneration))
        {
            return;
        }

        var eyeHeightScript = walkEyeHeight is > 0 && double.IsFinite(walkEyeHeight.Value)
            ? JsonSerializer.Serialize(walkEyeHeight.Value)
            : "null";
        await ExecuteScriptSafeAsync($"setLightingMode('{_lightingMode}')");
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed || generation != Volatile.Read(ref _loadGeneration))
        {
            return;
        }

        await ExecuteScriptSafeAsync(
            $"loadModel('{base64}', {(isLevel ? "true" : "false")}, {eyeHeightScript}, "
            + $"{(preserveCamera ? "true" : "false")})");
    }

    /// <summary>Invalidate conversion/GLTF work started for an older selection.</summary>
    public async Task CancelPendingLoadAsync()
    {
        Interlocked.Increment(ref _loadGeneration);
        await ExecuteScriptSafeAsync("cancelModelLoad()");
    }

    public async Task ClearAsync()
    {
        if (_disposed)
        {
            return;
        }
        Interlocked.Increment(ref _loadGeneration);
        LastGlbBytes = null;
        HasAnimations = false;
        HasColourPulses = false;
        HasTextureWibbles = false;
        HideTransport();
        InfoText.Text = "";
        ErrorText.Visibility = Visibility.Collapsed;
        SetLoading(false);
        await ExecuteScriptSafeAsync("clearModel()");
    }

    /// <summary>Show a status message inside the 3D viewport overlay.</summary>
    public Task SetViewerStatusAsync(string text)
    {
        return ExecuteScriptSafeAsync($"setStatus('{EscapeJsString(text)}')");
    }

    public void SetInfo(string text)
    {
        if (_disposed)
        {
            return;
        }
        InfoText.Text = text;
    }

    public void SetError(string? message)
    {
        if (_disposed)
        {
            return;
        }
        if (string.IsNullOrEmpty(message))
        {
            ErrorText.Visibility = Visibility.Collapsed;
            return;
        }

        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    public void SetLoading(bool loading)
    {
        if (_disposed)
        {
            return;
        }
        LoadingRing.IsActive = loading;
        LoadingRing.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
    }

    // ─── Camera presets ───────────────────────────────────────────────────

    /// <summary>Switch projection (true orthographic for Ortho/Iso/Trimetric).</summary>
    public Task SetProjectionAsync(ViewerProjection projection)
    {
        return ExecuteScriptSafeAsync($"setProjection('{ViewerCameraPresets.ScriptName(projection)}')");
    }

    /// <summary>Point the camera at the model from the given orbit angles.</summary>
    public Task SetViewAsync(float azimuthDeg, float elevationDeg)
    {
        return ExecuteScriptSafeAsync(string.Create(
            CultureInfo.InvariantCulture,
            $"setCamera({azimuthDeg}, {elevationDeg})"));
    }

    /// <summary>◄ ► 90°-snap azimuth step (direction −1 or +1).</summary>
    public Task StepAzimuthAsync(int direction)
    {
        return ExecuteScriptSafeAsync($"stepAzimuth({Math.Sign(direction)})");
    }

    /// <summary>Returns to orbit and shows the whole model again, in the view a new load opens on.</summary>
    public Task FrameAsync()
    {
        return ExecuteScriptSafeAsync("frameView()");
    }

    /// <summary>The projection orbit mode draws, as the toolbar's projection list shows it.</summary>
    internal ViewerProjection OrbitProjection =>
        ProjectionCombo.SelectedIndex < 0 ? ViewerProjection.Perspective : (ViewerProjection)ProjectionCombo.SelectedIndex;

    /// <summary>Chooses the projection orbit mode draws, as choosing it in the toolbar's list does.</summary>
    /// <param name="projection">The projection.</param>
    internal void ChooseProjection(ViewerProjection projection)
    {
        ProjectionCombo.SelectedIndex = (int)projection;
    }

    // ─── Control modes (orbit / fly / walk) ───────────────────────────────

    /// <summary>
    ///     Switch the camera control mode ("orbit", "fly", or "walk"). The page
    ///     echoes a controlMode message back, which keeps the toolbar in sync
    ///     (the same path F-key toggles inside the viewer arrive on).
    /// </summary>
    public Task SetControlModeAsync(string mode)
    {
        if (mode is not ("orbit" or "fly" or "walk"))
        {
            return Task.CompletedTask;
        }

        return ExecuteScriptSafeAsync($"setControlMode('{mode}')");
    }

    /// <summary>
    ///     Switches the camera mode as the toolbar's mode buttons do: shown at once, then confirmed or corrected by the
    ///     page's echo.
    /// </summary>
    /// <param name="mode">"orbit", "fly" or "walk".</param>
    internal Task ChooseControlModeAsync(string mode)
    {
        if (mode == _controlMode || mode is not ("orbit" or "fly" or "walk"))
        {
            return Task.CompletedTask;
        }

        UpdateModeUi(mode);
        return SetControlModeAsync(mode);
    }

    /// <summary>
    ///     Apply the live viewport's time-of-day lighting. "all" uses the day
    ///     rig while allowing a host to preview/export both worldzone variants.
    /// </summary>
    public Task SetLightingModeAsync(string mode)
    {
        if (mode is not ("all" or "day" or "night"))
        {
            return Task.CompletedTask;
        }

        _lightingMode = mode;
        return ExecuteScriptSafeAsync($"setLightingMode('{mode}')");
    }

    /// <summary>
    ///     Independently enable the PS1 colour-pulse and UV-wibble surface
    ///     effects. The page restores each disabled effect to its authored
    ///     frame-zero state rather than freezing the last animated frame.
    /// </summary>
    public Task SetSurfaceAnimationsEnabledAsync(
        bool colourPulsesEnabled,
        bool textureWibblesEnabled)
    {
        _showColourPulses = colourPulsesEnabled;
        _showTextureWibbles = textureWibblesEnabled;
        return ApplySurfaceAnimationSettingsAsync();
    }

    private Task ApplySurfaceAnimationSettingsAsync()
    {
        return ExecuteScriptSafeAsync(
            $"setSurfaceAnimationsEnabled({_showColourPulses.ToString().ToLowerInvariant()}, "
            + $"{_showTextureWibbles.ToString().ToLowerInvariant()})");
    }

    /// <summary>
    ///     Render every model-scene material as wireframe. Session-lived like
    ///     the surface-animation preference: the page re-applies it on each
    ///     load, and the sky backdrop is deliberately excluded.
    /// </summary>
    public Task SetWireframeEnabledAsync(bool enabled)
    {
        _wireframeEnabled = enabled;
        return ApplyWireframeSettingAsync();
    }

    private Task ApplyWireframeSettingAsync()
    {
        return ExecuteScriptSafeAsync(
            $"setWireframeEnabled({_wireframeEnabled.ToString().ToLowerInvariant()})");
    }

    private async void ModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: string mode })
        {
            return;
        }

        if (mode == _controlMode)
        {
            // Re-clicking the active toggle would just uncheck it — restore.
            UpdateModeUi(mode);
            return;
        }

        // Reflect the click immediately; the page's echo confirms or corrects it.
        UpdateModeUi(mode);
        await SetControlModeAsync(mode);
    }

    /// <summary>
    ///     Radio-group the three mode toggles and gate the projection combo
    ///     (fly/walk are perspective-only; the combo applies to orbit).
    /// </summary>
    private void UpdateModeUi(string mode)
    {
        var changed = mode != _controlMode;
        _controlMode = mode;
        OrbitModeButton.IsChecked = mode == "orbit";
        FlyModeButton.IsChecked = mode == "fly";
        WalkModeButton.IsChecked = mode == "walk";
        ProjectionCombo.IsEnabled = mode == "orbit";
        if (changed)
        {
            ControlModeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async void ProjectionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProjectionCombo == null || ProjectionCombo.SelectedIndex < 0)
        {
            return;
        }

        await SetProjectionAsync((ViewerProjection)ProjectionCombo.SelectedIndex);
    }

    private async void ViewPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: string name })
        {
            return;
        }

        var (azimuth, elevation) = ViewerCameraPresets.NamedView(name);
        await SetViewAsync(azimuth, elevation);
    }

    private async void StepAzimuthLeft_Click(object sender, RoutedEventArgs e)
    {
        await StepAzimuthAsync(-1);
    }

    private async void StepAzimuthRight_Click(object sender, RoutedEventArgs e)
    {
        await StepAzimuthAsync(1);
    }

    // ─── Transport ────────────────────────────────────────────────────────

    private async void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isPlaying)
        {
            _isPlaying = false;
            PlayPauseIcon.Glyph = GlyphPlay;
            RefreshTransportLabel();
            await ExecuteScriptSafeAsync("pauseAnim()");
        }
        else
        {
            _isPlaying = true;
            PlayPauseIcon.Glyph = GlyphPause;
            RefreshTransportLabel();
            await ExecuteScriptSafeAsync("playAnim()");
        }
    }

    private async void PlaybackSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_updatingSlider)
        {
            return;
        }

        // Hold off incoming time ticks briefly so the thumb doesn't snap
        // forward out from under a scrub while the animation keeps playing.
        _suppressTimeUntil = DateTime.UtcNow.AddMilliseconds(500);
        CurrentTimeText.Text = e.NewValue.ToString("0.00");
        await ExecuteScriptSafeAsync(
            $"seekAnim({e.NewValue.ToString(System.Globalization.CultureInfo.InvariantCulture)})");
    }

    private void HideTransport()
    {
        TransportPanel.Visibility = Visibility.Collapsed;
        _isPlaying = false;
        PlayPauseIcon.Glyph = GlyphPlay;
            RefreshTransportLabel();
        _updatingSlider = true;
        PlaybackSlider.Value = 0;
        _updatingSlider = false;
        CurrentTimeText.Text = "0.00";
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }
        string? json;
        try
        {
            json = e.TryGetWebMessageAsString();
        }
        catch
        {
            return;
        }

        if (string.IsNullOrEmpty(json))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var type = root.GetProperty("type").GetString();

            switch (type)
            {
                case "ready":
                    _pageReady?.TrySetResult(true);
                    break;

                case "loaded":
                    var loaded = ViewerLoadedMessage.Parse(root);
                    _duration = loaded.Duration;
                    HasAnimations = loaded.HasAnimations;
                    HasColourPulses = loaded.HasColourPulses;
                    HasTextureWibbles = loaded.HasTextureWibbles;
                    if (HasAnimations)
                    {
                        _updatingSlider = true;
                        PlaybackSlider.Maximum = _duration;
                        PlaybackSlider.Value = 0;
                        _updatingSlider = false;
                        TotalTimeText.Text = $"{_duration:0.00} s";
                        CurrentTimeText.Text = "0.00";
                        _isPlaying = true;
                        PlayPauseIcon.Glyph = GlyphPause;
            RefreshTransportLabel();
                        TransportPanel.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        HideTransport();
                    }

                    // Keyboard reach: WASD/F land in the page only while the
                    // WebView has focus.
                    ModelWebView.Focus(FocusState.Programmatic);
                    ModelLoaded?.Invoke(this, EventArgs.Empty);
                    break;

                case "controlMode":
                    // Page-side mode changes (F key, level-load defaults,
                    // preset-triggered orbit returns) sync the toolbar here.
                    if (root.TryGetProperty("mode", out var modeProp)
                        && modeProp.GetString() is { } newMode)
                    {
                        UpdateModeUi(newMode);
                    }

                    break;

                case "copyView":
                    // P in the viewer. The control knows the camera; only the
                    // owner knows which file is loaded, so it finishes the job.
                    if (root.TryGetProperty("pose", out var poseProp)
                        && CapturedView.TryParse(poseProp, out var captured))
                    {
                        ViewPoseCopied?.Invoke(this, captured);
                    }

                    break;

                case "time":
                    if (!root.TryGetProperty("value", out var time))
                    {
                        break;
                    }

                    if (DateTime.UtcNow < _suppressTimeUntil)
                    {
                        break;
                    }

                    var t = time.GetDouble();
                    _updatingSlider = true;
                    PlaybackSlider.Value = Math.Min(t, PlaybackSlider.Maximum);
                    _updatingSlider = false;
                    CurrentTimeText.Text = t.ToString("0.00");
                    break;
            }
        }
        catch
        {
            // Malformed message from the page — ignore.
        }
    }

    private async Task ExecuteScriptSafeAsync(string script)
    {
        if (_disposed || !_webViewInitialized)
        {
            return;
        }

        try
        {
            await ModelWebView.ExecuteScriptAsync(script);
        }
        catch
        {
            // WebView may not be ready yet or is shutting down.
        }
    }

    private static string EscapeJsString(string s)
    {
        return s.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\n", "\\n").Replace("\r", "");
    }
}
