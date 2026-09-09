using Windows.Graphics;
using Windows.UI;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Settings;

namespace NeversoftMultitool;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        Instance = this;
        InitializeComponent();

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

        TrySetMicaBackdrop();
        SetupTitleBar();
    }

    public static MainWindow? Instance { get; private set; }

    private void TrySetMicaBackdrop()
    {
        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
            // Mica backdrop applied
        }
        else if (DesktopAcrylicController.IsSupported())
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
            // Acrylic fallback
        }
        // No system backdrop supported
    }

    private void SetupTitleBar()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.IconShowOptions = IconShowOptions.HideIconAndSystemMenu;
        UpdateCaptionButtonColors();

        if (Content is FrameworkElement rootElement)
        {
            rootElement.ActualThemeChanged += (_, _) => UpdateCaptionButtonColors();
        }

        // Title bar configured
    }

    private void UpdateCaptionButtonColors()
    {
        var titleBar = AppWindow.TitleBar;
        if (titleBar == null)
        {
            return;
        }

        var isDark = (Content as FrameworkElement)?.ActualTheme == ElementTheme.Dark
                     || ((Content as FrameworkElement)?.ActualTheme == ElementTheme.Default
                         && Application.Current.RequestedTheme == ApplicationTheme.Dark);

        if (isDark)
        {
            titleBar.ButtonForegroundColor = Colors.White;
            titleBar.ButtonHoverForegroundColor = Colors.White;
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonPressedForegroundColor = Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF);
        }
        else
        {
            titleBar.ButtonForegroundColor = Colors.Black;
            titleBar.ButtonHoverForegroundColor = Colors.Black;
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0x20, 0x00, 0x00, 0x00);
            titleBar.ButtonPressedForegroundColor = Color.FromArgb(0xC0, 0x00, 0x00, 0x00);
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0x10, 0x00, 0x00, 0x00);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0x80, 0x00, 0x00, 0x00);
        }

        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
    }

    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is not NavigationViewItem { Tag: "Settings" })
        {
            return;
        }

        if (SettingsDrawer.Visibility == Visibility.Visible)
        {
            SettingsDrawer.Visibility = Visibility.Collapsed;
        }
        else
        {
            UpdateBlenderPathStatus();
            UpdateMidiPathStatus();
            SettingsDrawer.Visibility = Visibility.Visible;
        }
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem selectedItem)
        {
            var tag = selectedItem.Tag?.ToString();

            // Close the settings drawer before switching tabs
            SettingsDrawer.Visibility = Visibility.Collapsed;

            // Hide all content
            TextureTabContent.Visibility = Visibility.Collapsed;
            RleBitmapTabContent.Visibility = Visibility.Collapsed;
            ArchiveExtractorTabContent.Visibility = Visibility.Collapsed;
            UnpackTabContent.Visibility = Visibility.Collapsed;
            AudioConverterTabContent.Visibility = Visibility.Collapsed;
            VideoConverterTabContent.Visibility = Visibility.Collapsed;
            HashReviewerTabContent.Visibility = Visibility.Collapsed;
            ScriptDecompilerTabContent.Visibility = Visibility.Collapsed;
            MeshConverterTabContent.Visibility = Visibility.Collapsed;
            LevelsTabContent.Visibility = Visibility.Collapsed;

            // Clear status bar when switching tabs
            SetStatus("");

            // Show selected content
            switch (tag)
            {
                case "Textures":
                    TextureTabContent.Visibility = Visibility.Visible;
                    break;
                case "RleBitmaps":
                    RleBitmapTabContent.Visibility = Visibility.Visible;
                    break;
                case "Archives":
                    ArchiveExtractorTabContent.Visibility = Visibility.Visible;
                    break;
                case "Unpack":
                    UnpackTabContent.Visibility = Visibility.Visible;
                    break;
                case "AudioConverter":
                    AudioConverterTabContent.Visibility = Visibility.Visible;
                    break;
                case "VideoConverter":
                    VideoConverterTabContent.Visibility = Visibility.Visible;
                    break;
                case "HashReviewer":
                    HashReviewerTabContent.Visibility = Visibility.Visible;
                    break;
                case "ScriptDecompiler":
                    ScriptDecompilerTabContent.Visibility = Visibility.Visible;
                    break;
                case "MeshConverter":
                    MeshConverterTabContent.Visibility = Visibility.Visible;
                    break;
                case "Levels":
                    LevelsTabContent.Visibility = Visibility.Visible;
                    break;
            }

            // Navigated to tab
        }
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

    public void SetStatus(string message)
    {
        GlobalStatusTextBlock.Text = message;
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

    private async void LocateBlender_Click(object sender, RoutedEventArgs e)
    {
        var path = await FilePickerHelper.PickFileAsync([".exe"]);
        if (path == null)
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
        => await SelectMidiDependencyAsync(soundFont: true);

    private async void LocateFluidSynthLibrary_Click(object sender, RoutedEventArgs e)
        => await SelectMidiDependencyAsync(soundFont: false);

    private async Task SelectMidiDependencyAsync(bool soundFont)
    {
        var label = soundFont ? "SoundFont" : "FluidSynth library";
        try
        {
            var path = await FilePickerHelper.PickFileAsync([soundFont ? ".sf2" : ".dll"]);
            if (path == null)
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
            SetStatus($"Could not select {label}: {ex.Message}");
        }

        UpdateMidiPathStatus();
    }

    private void ClearMidiSoundFont_Click(object sender, RoutedEventArgs e) => ClearMidiDependency(soundFont: true);

    private void ClearFluidSynthLibrary_Click(object sender, RoutedEventArgs e) =>
        ClearMidiDependency(soundFont: false);

    private void ClearMidiDependency(bool soundFont)
    {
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
