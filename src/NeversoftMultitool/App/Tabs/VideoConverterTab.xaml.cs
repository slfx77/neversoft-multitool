using System.Collections.ObjectModel;
using Windows.Foundation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.WinUI.Layout;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Caching;

namespace NeversoftMultitool;

public sealed partial class VideoConverterTab : UserControl, IDisposable, IAsyncDisposable
{
    // .nds is included so the Proving Ground DS cart's bink/*.bik interview
    // videos can be browsed and played straight from the ROM.
    private static readonly string[] ArchiveExtensions = [".ps2", ".pak", ".wad", ".pre", ".prx", ".pkr", ".nds"];

    private readonly VideoConverterTabConversionController _conversionController = new();
    private readonly ObservableCollection<SfdFileEntry> _items = [];
    private readonly DebouncedAction? _persistVolume;
    private readonly VideoConverterTabPreviewController _previewController;
    private readonly VideoBrowserPresentation _browser;
    private BrowserSnapshot? _conversionSnapshot;
    private Task? _disposeTask;
    private bool _disposed;
    private bool _ffmpegAvailable;
    private string _inputDir = string.Empty;
    private string _outputDir = string.Empty;
    private bool _outputManuallySet;
    private CancellationTokenSource? _probeCts;
    private bool _videoDragging;
    private Point _videoDragStart;
    private double _videoDragStartH;
    private double _videoDragStartV;
    private readonly IDisposable _roundedClip;

    /// <summary>Creates the retained shared browser beside the existing native preview and conversion workflow.</summary>
    public VideoConverterTab()
    {
        InitializeComponent();
        _browser = new VideoBrowserPresentation(VideoGallery, VideoSearchToolbar, VideoTableHost);
        _browser.PreviewRequested += OnBrowserPreviewRequested;
        VideoSearchToolbar.SettingsFailed += OnBrowserSettingsFailed;
        AutomationProperties.SetAutomationId(VideoGallery.ItemsView, "FilesListView");
        Loaded += OnBrowserLoaded;
        Unloaded += VideoConverterTab_Unloaded;

        VideoPlayer.Volume = UserSettings.PlayerVolume;
        _persistVolume = new DebouncedAction(DispatcherQueue, TimeSpan.FromMilliseconds(400),
            () => UserSettings.PlayerVolume = VideoPlayer.Volume);
        VideoPlayer.VolumeChanged += OnPlaybackVolumeChanged;

        _previewController = new VideoConverterTabPreviewController(new VideoPreviewView
        {
            PreviewLoading = PreviewLoading,
            VideoPlaceholderPanel = VideoPlaceholderPanel,
            PreviewFileNameText = PreviewFileNameText,
            PreviewInfoText = PreviewInfoText,
            PreviewErrorText = PreviewErrorText,
            VideoPlayer = VideoPlayer,
            TempDir = Path.Combine(Path.GetTempPath(), "NeversoftMultitool", "VideoPreview")
        });
        // 100% zoom needs the opened stream's natural size, so re-apply
        // whenever a new source finishes opening.
        _previewController.MediaOpened = ApplyVideoZoom;
        _roundedClip = RoundedClipHelper.Apply(VideoPlayer, 8);
        CheckFfmpeg();
    }

    // ─── Zoom (fit / 100%) ────────────────────────────────────────────────

    /// <summary>Whether the current workflow selection presents one decoded pixel per screen pixel.</summary>
    private bool IsVideoActualSize => VideoZoomCombo.SelectedIndex == 1;

    /// <summary>Stops the old preview and drains its thumbnail worker before resetting the displayed source entries.</summary>
    /// <returns>Completion after old poster source leases have been released and the empty state is displayed.</returns>
    internal async Task ResetExploreAsync()
    {
        if (_disposed)
        {
            return;
        }

        _probeCts?.Cancel();
        _conversionSnapshot = null;
        _previewController.ClearPreview();
        await _browser.ClearAsync();
        if (_disposed) return;
        _items.Clear();
        UpdateUiState();
    }

    /// <summary>Initiates retained shutdown for legacy synchronous owners and reports asynchronous failures.</summary>
    public void Dispose() => _ = DisposeAndReportAsync();

    /// <summary>Stops media immediately and drains conversion work and accepted browser preference writes once.</summary>
    /// <returns>The retained cleanup task awaited by the window owner.</returns>
    public ValueTask DisposeAsync() => new(_disposeTask ??= DisposeCoreAsync());

    /// <summary>Observes asynchronous cleanup from the legacy unload notification.</summary>
    /// <returns>Completion after any failure has been recorded in the existing diagnostic stream.</returns>
    private async Task DisposeAndReportAsync()
    {
        try { await DisposeAsync(); }
        catch (Exception exception) { System.Diagnostics.Trace.TraceError("Video browser shutdown failed: {0}", exception); }
    }

    /// <summary>Detaches native observers, stops playback and cancels conversion before draining jobs and browser settings.</summary>
    /// <returns>Completion after accepted conversions release their source leases and queued workflow writes finish.</returns>
    private async Task DisposeCoreAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Loaded -= OnBrowserLoaded;
        _browser.PreviewRequested -= OnBrowserPreviewRequested;
        VideoSearchToolbar.SettingsFailed -= OnBrowserSettingsFailed;
        var browserDisposal = _browser.DisposeAsync();
        var conversionDisposal = _conversionController.DisposeAsync();
        try
        {
            _roundedClip.Dispose();
            Unloaded -= VideoConverterTab_Unloaded;
            _probeCts?.Cancel();
            _probeCts?.Dispose();
            _probeCts = null;
            _previewController.Dispose();
            VideoPlayer.VolumeChanged -= OnPlaybackVolumeChanged;
            VideoPlayer.Dispose();
        }
        finally
        {
            try { await conversionDisposal; }
            finally { await browserDisposal; }
        }
    }

    /// <summary>Refreshes the existing executable availability gate and conversion warning.</summary>
    private void CheckFfmpeg()
    {
        _ffmpegAvailable = SfdConverter.FindFfmpeg() != null;
        FfmpegWarning.IsOpen = !_ffmpegAvailable;
    }

    /// <summary>Opens a source through the window's shared Explore session.</summary>
    private async void InputBrowse_Click(object sender, RoutedEventArgs e)
    {
        var path = await FolderPickerHelper.PickFolderAsync();
        if (path is not null && MainWindow.Instance is { } window)
        {
            await window.OpenExploreSourceAsync(path, false);
        }
    }

    /// <summary>Preserves the legacy folder entry point without admitting posters that lack a retained Explore snapshot.</summary>
    /// <param name="path">The loose folder to scan and display.</param>
    /// <returns>Completion of source scanning and metadata publication.</returns>
    internal Task LoadExploreFolderAsync(string path) => LoadExploreFolderAsync(path, null);

    /// <summary>Passes the window's lazy cache owner to the shared video gallery without creating storage.</summary>
    /// <param name="cache">The application cache owner belonging to this window.</param>
    internal void ConfigureThumbnailCache(ApplicationThumbnailCache cache) => _browser.ConfigureThumbnailCache(cache);

    /// <summary>Scans the current folder and lets lazy posters retain their own source lease.</summary>
    /// <param name="path">The folder selected by the window's Explore session.</param>
    /// <param name="snapshot">The matching source snapshot; null retains the legacy metadata-only presentation.</param>
    /// <returns>Completion after scan and publication, without waiting for lazy posters.</returns>
    internal async Task LoadExploreFolderAsync(string path, BrowserSnapshot? snapshot)
    {
        _conversionSnapshot = null;
        _inputDir = path;
        InputPathText.Text = _inputDir;
        DefaultOutputToInput(path);
        _previewController.ClearPreview();
        await _browser.ClearAsync();
        if (_disposed) return;
        _items.Clear();

        // The recursive scan sniffs headers per file — keep it off the UI thread.
        snapshot?.CancellationToken.ThrowIfCancellationRequested();
        var inputDir = _inputDir;
        var entries = await Task.Run(() =>
            VideoConverterTabOperations.FindVideoFiles(inputDir)
                .Select(filePath => VideoConverterTabOperations.CreateEntry(filePath, inputDir))
                .ToList());

        if (_disposed) return;
        snapshot?.CancellationToken.ThrowIfCancellationRequested();

        foreach (var entry in entries)
        {
            _items.Add(entry);
        }

        await _browser.ReplaceItemsAsync(_items, snapshot);
        _conversionSnapshot = snapshot;
        UpdateUiState();
        StartBackgroundProbe();
    }

    /// <summary>Opens a source through the window's shared Explore session.</summary>
    private async void SelectArchive_Click(object sender, RoutedEventArgs e)
    {
        var path = await FilePickerHelper.PickFileAsync(ArchiveExtensions);
        if (path is not null && MainWindow.Instance is { } window)
        {
            await window.OpenExploreSourceAsync(path, true);
        }
    }

    /// <summary>Drains prior loose posters, then publishes the existing archive scan without enabling archive poster reads.</summary>
    /// <param name="path">The archive opened through Explore.</param>
    /// <returns>Completion of prior source retirement, archive discovery and metadata publication.</returns>
    internal async Task LoadExploreArchiveAsync(string path)
    {
        _conversionSnapshot = null;
        _inputDir = Path.GetDirectoryName(path) ?? "";
        InputPathText.Text = path;
        if (_inputDir.Length > 0)
        {
            DefaultOutputToInput(_inputDir);
        }

        _previewController.ClearPreview();
        await _browser.ClearAsync();
        if (_disposed) return;
        _items.Clear();

        var entries = await Task.Run(() =>
        {
            var backend = ArchiveAssetBackend.TryOpen(path);
            if (backend == null)
            {
                return null;
            }

            var found = new List<SfdFileEntry>();
            foreach (var archiveEntry in backend.Entries)
            {
                var source = new ArchiveAssetSource(backend, archiveEntry);
                if (!VideoConverterTabOperations.IsVideoFile(source))
                {
                    continue;
                }

                found.Add(VideoConverterTabOperations.CreateEntryForArchiveEntry(backend, archiveEntry));
            }

            return found;
        });

        // Publish before returning to the serialized workspace loader and releasing its source lease.
        if (_disposed) return;
        if (entries is null)
        {
            MainWindow.Instance?.SetStatus($"{Path.GetFileName(path)}: unsupported archive.");
            UpdateUiState();
            return;
        }
        foreach (var entry in entries.OrderBy(en => en.RelativePath, StringComparer.OrdinalIgnoreCase)) _items.Add(entry);
        await _browser.ReplaceItemsAsync(_items);
        var archiveName = Path.GetFileName(path);
        MainWindow.Instance?.SetStatus(entries.Count == 0
            ? $"{archiveName}: no video entries."
            : $"Found {entries.Count} video entrie(s) in {archiveName}.");
        UpdateUiState();
    }

    /// <summary>Records an explicitly selected output folder independently of later source changes.</summary>
    /// <param name="sender">The workflow's output picker button.</param>
    /// <param name="e">The native activation notification.</param>
    private async void OutputBrowse_Click(object sender, RoutedEventArgs e)
    {
        var path = await FolderPickerHelper.PickFolderAsync();
        if (path == null)
        {
            return;
        }

        _outputDir = path;
        _outputManuallySet = true;
        OutputPathText.Text = _outputDir;
        UpdateUiState();
    }

    /// <summary>Uses the current input folder until the user explicitly chooses another output folder.</summary>
    /// <param name="dir">The source folder or archive's containing directory.</param>
    private void DefaultOutputToInput(string dir)
    {
        if (_outputManuallySet)
        {
            return;
        }

        _outputDir = dir;
        OutputPathText.Text = dir;
    }

    /// <summary>
    ///     Fills Duration/Resolution after the list is shown: ffprobe spawns a
    ///     process per file, far too slow to run inline on a recursive scan.
    /// </summary>
    private void StartBackgroundProbe()
    {
        _probeCts?.Cancel();
        _probeCts?.Dispose();
        var cts = new CancellationTokenSource();
        _probeCts = cts;
        var token = cts.Token;
        var entries = _items.ToList();

        _ = Task.Run(() =>
        {
            foreach (var entry in entries)
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }

                if (entry.Source.FileSystemPath is not { } filePath)
                {
                    continue;
                }

                var (duration, resolution) = VideoConverterTabOperations.ProbeFile(filePath);
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_disposed || token.IsCancellationRequested) return;
                    entry.DurationDisplay = duration;
                    entry.ResolutionDisplay = resolution;
                });
            }
        }, token);
    }

    /// <summary>Shows loaded or empty browser content and retains the existing output and ffmpeg conversion gates.</summary>
    private void UpdateUiState()
    {
        var hasFiles = _items.Count > 0;
        var hasOutput = !string.IsNullOrEmpty(_outputDir);

        EmptyStatePanel.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;
        FileListCard.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        ConvertButton.IsEnabled = hasFiles && hasOutput && _ffmpegAvailable;
    }

    /// <summary>Applies the existing batch check to every source entry, including entries hidden by search.</summary>
    /// <param name="sender">The list header's check-all control.</param>
    /// <param name="e">The native activation notification.</param>
    private void CheckAll_Click(object sender, RoutedEventArgs e)
    {
        var isChecked = CheckAllBox.IsChecked == true;
        foreach (var entry in _items)
        {
            entry.IsChecked = isChecked;
        }
    }

    /// <summary>Runs the shared batch operation over captured checked entries while retaining the matching loose source.</summary>
    /// <param name="sender">The workflow's conversion button.</param>
    /// <param name="e">The native activation notification.</param>
    private async void ConvertButton_Click(object sender, RoutedEventArgs e)
    {
        await _conversionController.ConvertAsync(
            _items,
            _outputDir,
            DispatcherQueue,
            ConvertButton,
            CancelButton,
            ConversionProgress,
            _conversionSnapshot);
    }

    /// <summary>Requests cancellation through the existing conversion controller.</summary>
    /// <param name="sender">The active operation's cancellation button.</param>
    /// <param name="e">The native activation notification.</param>
    private async void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        await _conversionController.CancelAsync();
    }

    /// <summary>Passes explicit browser focus to the existing video preparation and native playback pipeline.</summary>
    /// <param name="sender">The application adapter over the shared browser.</param>
    /// <param name="entry">The original loose-file or archive occurrence.</param>
    private async void OnBrowserPreviewRequested(object? sender, SfdFileEntry entry)
    {
        if (_disposed) return;
        await _previewController.ShowPreviewAsync(entry, _ffmpegAvailable);
    }

    /// <summary>Attaches the mounted window's existing language owner and restores this browser's layout.</summary>
    /// <param name="sender">The retained native video pane.</param>
    /// <param name="args">Its first loaded notification.</param>
    private async void OnBrowserLoaded(object sender, RoutedEventArgs args)
    {
        Loaded -= OnBrowserLoaded;
        try
        {
            var localization = Slfx77.Multitool.WinUI.Localization.Localization.GetContext(this)
                ?? throw new InvalidOperationException("The video browser has no mounted localization owner.");
            await _browser.InitializeAsync(localization);
        }
        catch (Exception exception) { OnBrowserSettingsFailed(this, exception); }
    }

    /// <summary>Reports preference failures without undoing the user's browser layout.</summary>
    /// <param name="sender">The shared toolbar or initial browser binding.</param>
    /// <param name="exception">The recoverable preference or initialization failure.</param>
    private void OnBrowserSettingsFailed(object? sender, Exception exception)
    {
        System.Diagnostics.Trace.TraceError("Video browser preferences failed: {0}", exception);
        if (!_disposed) MainWindow.Instance?.SetLocalizedStatus("VideoBrowser.SettingsError", exception.Message);
    }

    /// <summary>Preserves the existing debounced workflow preference for explicit shared transport volume gestures.</summary>
    private void OnPlaybackVolumeChanged(object? sender, double volume) => _persistVolume?.Invoke();

    /// <summary>Applies the selected fit or actual-size presentation without recreating playback.</summary>
    /// <param name="sender">The workflow's zoom selector.</param>
    /// <param name="e">The native selection notification.</param>
    private void VideoZoomCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ApplyVideoZoom();
    }

    /// <summary>Sets decoded-pixel sizing and scroll modes after opening media or changing zoom.</summary>
    private void ApplyVideoZoom()
    {
        // SelectedIndex="0" raises SelectionChanged during InitializeComponent,
        // before the later-declared elements (and the controller) exist.
        if (VideoScroller is null || VideoPlayer is null || _previewController is null)
        {
            return;
        }

        if (IsVideoActualSize && _previewController.NaturalVideoSize is { } size)
        {
            // 1:1 pixels — size the player to the stream, scrollbars when larger.
            VideoPlayer.Stretch = Stretch.None;
            VideoPlayer.Width = size.Width;
            VideoPlayer.ClearValue(HeightProperty);
            VideoPlayer.VideoContentHeight = size.Height;
            VideoScroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            VideoScroller.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            VideoScroller.HorizontalScrollMode = ScrollMode.Enabled;
            VideoScroller.VerticalScrollMode = ScrollMode.Enabled;
        }
        else
        {
            VideoPlayer.Stretch = Stretch.Uniform;
            VideoPlayer.ClearValue(WidthProperty);
            VideoPlayer.ClearValue(HeightProperty);
            VideoPlayer.VideoContentHeight = double.NaN;
            VideoScroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            VideoScroller.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            VideoScroller.HorizontalScrollMode = ScrollMode.Disabled;
            VideoScroller.VerticalScrollMode = ScrollMode.Disabled;
            VideoScroller.ChangeView(0, 0, null, true);
        }
    }

    // ─── Drag-to-pan (100% mode) ──────────────────────────────────────────

    /// <summary>Begins actual-size panning on the video surface while leaving native transport gestures alone.</summary>
    /// <param name="sender">The video surface's input host.</param>
    /// <param name="e">The pointer press and capture identity.</param>
    private void VideoHost_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!IsVideoActualSize || IsTransportPointer(e.OriginalSource as DependencyObject))
        {
            return;
        }

        _videoDragging = true;
        _videoDragStart = e.GetCurrentPoint(VideoScroller).Position;
        _videoDragStartH = VideoScroller.HorizontalOffset;
        _videoDragStartV = VideoScroller.VerticalOffset;
        VideoHost.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    /// <summary>Leaves native transport gestures to WinUI while retaining drag-to-pan on the video surface.</summary>
    private static bool IsTransportPointer(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is MediaTransportControls)
            {
                return true;
            }
            element = VisualTreeHelper.GetParent(element);
        }
        return false;
    }

    /// <summary>Moves the existing scroll viewport while an actual-size pan gesture is captured.</summary>
    /// <param name="sender">The video surface's input host.</param>
    /// <param name="e">The current pointer position.</param>
    private void VideoHost_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_videoDragging)
        {
            return;
        }

        var pos = e.GetCurrentPoint(VideoScroller).Position;
        VideoScroller.ChangeView(
            _videoDragStartH - (pos.X - _videoDragStart.X),
            _videoDragStartV - (pos.Y - _videoDragStart.Y),
            null,
            true);
        e.Handled = true;
    }

    /// <summary>Ends captured panning on release, cancellation or capture loss.</summary>
    /// <param name="sender">The video surface's input host.</param>
    /// <param name="e">The native gesture termination notification.</param>
    private void VideoHost_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_videoDragging)
        {
            return;
        }

        _videoDragging = false;
        VideoHost.ReleasePointerCaptures();
    }

    /// <summary>Initiates final cleanup on actual unloading; navigation retains this pane and stops playback through Shared.</summary>
    /// <param name="sender">The retained video pane.</param>
    /// <param name="e">The native unload notification.</param>
    private void VideoConverterTab_Unloaded(object sender, RoutedEventArgs e)
    {
        Dispose();
    }
}
