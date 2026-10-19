using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Rle;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Concurrency;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.Media.Images;
using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.WinUI.Operations;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>Adapts bitmap decoding and width options to shared browsing, preview scheduling and conversion jobs.</summary>
public sealed partial class BitmapConverterTab : UserControl, IDisposable, IAsyncDisposable
{
    private readonly List<RleFileEntry> _files = [];
    private readonly BitmapBrowserPresentation _browser;
    private readonly ExclusiveWorkflowOperation _conversion;
    // A native callback can fail before the first attempt; keep those sources reachable until the drain stage.
    private readonly List<IAsyncDisposable> _pendingSourceRetirements = [];
    private readonly RetainedAsyncDisposal _retiredSources = new();
    private static readonly RetainedWorkflowOperationMessages InputMessages = new(
        "No bitmap conversion action owns input retirement.",
        "The bitmap conversion action has already drained.",
        "Bitmap conversion input preparation failed.",
        "Bitmap conversion and input retirement failed.",
        "Bitmap conversion cleanup reporting failed.",
        "Bitmap conversion input cleanup failed.",
        "Bitmap conversion input cleanup failed.");
    private RetainedWorkflowOperation? _conversionInputs;
    private ExploreSourceLifetime? _source;
    private LatestOnlyJob? _preview;
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _conversionCts;
    private ExportJobPresenter<BitmapConversionRequest, BitmapConversionOutcome>? _exportPresenter;
    private long? _presentedConversionGeneration;
    private ExclusiveWorkflowOperation? _scanOperation;
    private Task? _resetTask;
    private Task? _disposeTask;
    private RleFileEntry? _focused;
    private string _inputDir = "";
    private bool _outputManuallySet;
    private bool _settingDefaultOutput;
    private bool _outputInitialized;
    private bool _suppressWidthEvents;
    private bool _sourceReady;
    private bool _disposed;
    private bool _workspaceDisposalAttempted;
    private Exception? _workspaceDisposalFailure;
    private ScopedWindowWorkflowServices? _status;
    private ScopedWindowWorkflowServices? _paneStatus;
    private ScopedWindowWorkflowServices? _conversionStatus;
    private long _conversionStatusRevision;
    private long _conversionGeneration;
    private long _previewRevision;
    private RleFileEntry? _frameEntry;
    private ImageFrameOption[] _frameOptions = [];
    private int _displayedFrame;
    private string? _frameDiagnostic;

    /// <summary>Creates retained shared presentation and independent conversion admission.</summary>
    public BitmapConverterTab()
    {
        InitializeComponent();
        _browser = new BitmapBrowserPresentation(BitmapGallery, BitmapSearchToolbar, BitmapCacheActions, BitmapTableHost);
        _conversion = new ExclusiveWorkflowOperation(UpdateUiState, UpdateUiState,
            error =>
            {
                Trace.TraceError("Bitmap conversion failed: {0}", error);
                _conversionStatus?.SetStatusResource("Status.BitmapConversionFailed", error.Message);
            });
        _browser.PreviewRequested += Browser_PreviewRequested;
        _browser.ChecksChanged += Browser_ChecksChanged;
        BitmapPreview.FrameChanged += BitmapPreview_FrameChanged;
        BitmapOutputFolder.PathChanged += OutputPathChanged;
        BitmapOutputFolder.BrowseRequested += OutputBrowseRequested;
        Loaded += BitmapConverterTab_Loaded;
        Unloaded += BitmapConverterTab_Unloaded;
    }

    /// <summary>Captures pane or source authority without redirecting any accepted scan or conversion.</summary>
    /// <param name="status">The existing immutable window service supplied for the exact Explore source.</param>
    internal void ConfigureStatus(ScopedWindowWorkflowServices status)
    {
        ArgumentNullException.ThrowIfNull(status);
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Status follows identity and lifetime so canceled work can still report its terminal result.
        _status = status.WithStatusAuthority(() => !_disposed, token: CancellationToken.None);
        _paneStatus ??= _status;
        if (!_outputInitialized)
        {
            BitmapOutputFolder.Initialize(_paneStatus.Localization, "Bitmaps.Output",
                "Bitmaps.OutputPath", "Bitmaps.OutputBrowse");
            _outputInitialized = true;
        }
        _exportPresenter ??= new ExportJobPresenter<BitmapConversionRequest, BitmapConversionOutcome>(
            new BitmapConverterTabConversionOperation(), ConversionProgress, ConversionStatus, CancelButton,
            _paneStatus.Localization, static result => result.Success);
        _browser.ConfigureStatus(_paneStatus);
    }

    /// <summary>Borrows the window's bounded persistent thumbnail cache.</summary>
    internal void ConfigureThumbnailCache(ApplicationThumbnailCache cache) => _browser.ConfigureThumbnailCache(cache);

    /// <summary>Initializes retained layout, restores view preferences and localizes menus through the borrowed window owner.</summary>
    private async void BitmapConverterTab_Loaded(object sender, RoutedEventArgs args)
    {
        var status = _paneStatus;
        try
        {
            if (!_disposed && status is { } window)
            {
                BitmapWorkspace.Initialize(window.Localization, "UI.Files", null, "Bitmaps");
                foreach (var item in BitmapActionsMenu.Items)
                {
                    Slfx77.Multitool.WinUI.Localization.Localization.SetContext(item, window.Localization);
                }
                await _browser.InitializeAsync(window.Localization);
                status = _status;
                if (_focused is { } focused)
                {
                    if (ReferenceEquals(_frameEntry, focused) && _frameOptions.Length > 0)
                    {
                        await PreviewFrameAsync(focused, _displayedFrame);
                    }
                    else
                    {
                        await PreviewAsync(focused, false);
                    }
                }
            }
        }
        catch (Exception error)
        {
            status?.SetStatusResource("Status.BitmapPreviewFailed", error.Message);
        }
    }

    /// <summary>Stops hidden preview work while retaining selection, checks and layout for navigation back.</summary>
    private void BitmapConverterTab_Unloaded(object sender, RoutedEventArgs args) => _preview?.Cancel();

    /// <summary>Refreshes conversion availability independently of preview focus.</summary>
    private void Browser_ChecksChanged(object? sender, EventArgs args) => UpdateUiState();

    /// <summary>Initializes checks when shared list containers are recycled.</summary>
    private void BitmapCheck_Loaded(object sender, RoutedEventArgs args)
    {
        if (!_disposed && sender is CheckBox check)
        {
            BitmapGallery.InitializeExportCheck(check);
        }
    }

    /// <summary>Updates only a checkbox belonging to the current source projection.</summary>
    private void BitmapCheck_Click(object sender, RoutedEventArgs args)
    {
        if (!_disposed && _sourceReady && sender is CheckBox check)
        {
            BitmapGallery.ApplyExportCheck(check);
        }
    }

    /// <summary>Checks visible rows without changing hidden checks or preview focus.</summary>
    private void CheckVisible_Click(object sender, RoutedEventArgs args)
    {
        if (_source is { } source && IsCurrent(source) && _sourceReady)
        {
            _browser.CheckVisible();
        }
    }

    /// <summary>Clears export checks without changing focus.</summary>
    private void ClearChecks_Click(object sender, RoutedEventArgs args)
    {
        if (_source is { } source && IsCurrent(source) && _sourceReady)
        {
            _browser.ClearChecks();
        }
    }

    /// <summary>Shares an in-flight source retirement across overlapping window requests.</summary>
    internal Task ResetExploreAsync()
    {
        if (_resetTask is not { IsCompleted: false })
        {
            _resetTask = ResetSourceAsync();
        }
        return _resetTask;
    }

    /// <summary>Drains obsolete scans, previews and thumbnails before retiring their original archives.</summary>
    private async Task ResetSourceAsync()
    {
        var scanCancellation = _scanCts;
        _scanCts = null;
        var scanOperation = _scanOperation;
        var preview = _preview;
        _preview = null;
        if (_source is { } source)
        {
            _pendingSourceRetirements.Add(source);
        }
        _source = null;
        _sourceReady = false;
        _focused = null;
        _previewRevision++;
        ClearFrameChoices();
        List<Exception> failures = [];
        try { ClearExportPresentation(); }
        catch (Exception error) { failures.Add(error); }
        try
        {
            if (scanCancellation is not null)
            {
                await scanCancellation.CancelAsync();
            }
        }
        catch (Exception error) { failures.Add(error); }
        var scanDrain = scanOperation?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        var previewDrain = preview?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        var thumbnailDrain = _browser.ClearAsync();
        _files.Clear();
        BitmapPreview.Clear();
        LiveText.SetValue(PreviewInfoText, TextBlock.TextProperty, "");
        UpdateUiState();
        ScanProgressRing.IsActive = false;
        ScanProgressRing.Visibility = Visibility.Collapsed;
        try { await Task.WhenAll(scanDrain, previewDrain, thumbnailDrain); }
        catch (Exception error) { failures.Add(error); }
        finally
        {
            scanCancellation?.Dispose();
            if (ReferenceEquals(_scanOperation, scanOperation))
            {
                _scanOperation = null;
            }
        }
        var pending = _pendingSourceRetirements.ToArray();
        var firstAttempts = new IAsyncDisposable?[pending.Length];
        for (var index = 0; index < pending.Length; index++)
        {
            try
            {
                firstAttempts[index] = _retiredSources.Own(pending[index]);
                _pendingSourceRetirements.Remove(pending[index]);
            }
            catch (Exception error) { failures.Add(error); }
        }
        // Publish all initial handles before callbacks; reentrant retries exclude these unattempted sources.
        try { await _retiredSources.RetryFailedAsync(); }
        catch (Exception error) { failures.Add(error); }
        foreach (var attempt in firstAttempts)
        {
            if (attempt is null) continue;
            try { await attempt.DisposeAsync(); }
            catch (Exception error) { failures.Add(error); }
        }
        try { await RetireConversionInputsAsync(); }
        catch (Exception error) { failures.Add(error); }
        if (failures.Count > 0)
        {
            throw new AggregateException("Bitmap source retirement failed.", failures);
        }
    }

    /// <summary>Rejects path-only dispatch that cannot retain the window source.</summary>
    internal Task LoadExploreFolderAsync(string path) => LoadExploreFolderAsync(path, null);

    /// <summary>Scans loose files from the exact window-owned folder generation.</summary>
    internal Task LoadExploreFolderAsync(string path, BrowserSnapshot? snapshot) => LoadSourceAsync(path, snapshot, true);

    /// <summary>Rejects path-only dispatch that cannot retain original archive occurrences.</summary>
    internal Task LoadExploreArchiveAsync(string path) => LoadExploreArchiveAsync(path, null);

    /// <summary>Borrows the window's opened archive and retains nested containers.</summary>
    internal Task LoadExploreArchiveAsync(string path, BrowserSnapshot? snapshot) => LoadSourceAsync(path, snapshot, false);

    /// <summary>Retires the previous generation and starts one captured scan without reopening its root.</summary>
    private async Task LoadSourceAsync(string path, BrowserSnapshot? snapshot, bool directory)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await ResetExploreAsync();
        if (_disposed || snapshot.CancellationToken.IsCancellationRequested)
        {
            return;
        }
        _inputDir = directory ? path : Path.GetDirectoryName(path) ?? "";
        DefaultOutputToInput(_inputDir);
        var source = new ExploreSourceLifetime(snapshot);
        _source = source;
        _preview = new LatestOnlyJob(1);
        _scanCts = CancellationTokenSource.CreateLinkedTokenSource(snapshot.CancellationToken);
        var token = _scanCts.Token;
        var scan = new ExclusiveWorkflowOperation(static () => { }, static () => { }, static _ => { });
        _scanOperation = scan;
        await scan.RunTrackedUntilRetiredAsync(() => ScanAsync(path, directory, source, token));
    }

    /// <summary>Publishes only a complete current scan; partial scans remain owned until reset.</summary>
    private async Task ScanAsync(string path, bool directory, ExploreSourceLifetime source, CancellationToken token)
    {
        // Keep failure reporting independent of worker cancellation; source identity rejects stale scans.
        var status = _status?.WithStatusAuthority(() => IsCurrent(source), token: CancellationToken.None);
        ScanProgressRing.IsActive = true;
        ScanProgressRing.Visibility = Visibility.Visible;
        try
        {
            var entries = await Task.Run(() => directory
                ? BitmapSourceScanner.ScanDirectory(path, source, token)
                : BitmapSourceScanner.ScanArchive(path, source, token), token);
            if (!IsCurrent(source) || token.IsCancellationRequested)
            {
                return;
            }
            source.CompleteScan();
            _files.AddRange(entries.Select(entry => new RleFileEntry
            {
                Source = entry.Source, FileName = entry.FileName, RelativePath = entry.RelativePath,
                DetectedWidth = entry.DetectedWidth, Reference = entry.Reference
            }));
            await _browser.ReplaceItemsAsync(_files, source);
            if (IsCurrent(source) && !token.IsCancellationRequested)
            {
                _sourceReady = true;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { /* Source replacement is normal. */ }
        catch (Exception error)
        {
            if (IsCurrent(source))
            {
                status?.SetStatusResource("Status.BitmapScanFailed", error.Message);
            }
        }
        finally
        {
            if (IsCurrent(source))
            {
                ScanProgressRing.IsActive = false;
                ScanProgressRing.Visibility = Visibility.Collapsed;
                UpdateUiState();
            }
        }
    }

    /// <summary>Determines whether asynchronous presentation still belongs to this pane's current source.</summary>
    private bool IsCurrent(ExploreSourceLifetime source) => !_disposed && ReferenceEquals(_source, source)
        && !source.Snapshot.CancellationToken.IsCancellationRequested;

    /// <summary>Updates conversion admission for the current destination without changing an active job.</summary>
    /// <param name="sender">The retained shared output control.</param>
    /// <param name="args">The shared notification for the current path value.</param>
    private void OutputPathChanged(object? sender, EventArgs args)
    {
        if (_disposed)
        {
            return;
        }
        if (!_settingDefaultOutput)
        {
            _outputManuallySet = true;
        }
        UpdateUiState();
    }

    /// <summary>Uses Shared picker admission for the independent output, rejecting late results after pane retirement.</summary>
    /// <param name="sender">The shared output-folder browse command.</param>
    /// <param name="args">The native activation notification.</param>
    private async void OutputBrowseRequested(object sender, RoutedEventArgs args)
    {
        if (_disposed || _paneStatus is not { } status)
        {
            return;
        }
        try
        {
            var path = await BitmapOutputFolder.PickAsync(() => status.PickFolderAsync(), () => !_disposed);
            if (path is null || _disposed)
            {
                return;
            }
            // An explicit choice of the automatic path still pins the output for later source changes.
            _outputManuallySet = true;
            UpdateUiState();
        }
        catch (Exception error)
        {
            if (!_disposed)
            {
                status.SetStatus(error.Message);
            }
        }
    }

    /// <summary>Follows the accepted input default until the user edits or explicitly chooses an independent destination.</summary>
    /// <param name="dir">The original input-derived automatic destination.</param>
    private void DefaultOutputToInput(string dir)
    {
        if (_outputManuallySet)
        {
            return;
        }
        var previous = _settingDefaultOutput;
        _settingDefaultOutput = true;
        try
        {
            BitmapOutputFolder.Path = dir;
        }
        finally
        {
            _settingDefaultOutput = previous;
        }
        UpdateUiState();
    }

    /// <summary>Updates native command state without changing search, checks or preview focus.</summary>
    private void UpdateUiState()
    {
        var ready = !_disposed && _sourceReady && _files.Count > 0;
        var idle = _conversion?.IsBusy != true;
        EmptyStatePanel.Visibility = _files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FileListCard.Visibility = _files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ConvertButton.IsEnabled = ready && idle && !string.IsNullOrWhiteSpace(BitmapOutputFolder.Path);
        ConvertCheckedButton.IsEnabled = ConvertButton.IsEnabled && _browser.CheckedCount > 0;
        CancelButton.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Starts a preview for one original row, leaving its export check unchanged.</summary>
    private async void Browser_PreviewRequested(object? sender, RleFileEntry entry)
    {
        if (_source is not { } source || !IsCurrent(source) || !_sourceReady)
        {
            return;
        }
        _focused = entry;
        _suppressWidthEvents = true;
        try
        {
            var selfDescribed = BitmapFile.HasSelfDescribedDimensions(entry.FileName);
            AutoWidthCheckbox.IsEnabled = !selfDescribed;
            AutoWidthCheckbox.IsChecked = selfDescribed || !entry.WidthOverride.HasValue;
            WidthNumberBox.IsEnabled = !selfDescribed && entry.WidthOverride.HasValue;
            WidthNumberBox.Value = entry.EffectiveWidth;
        }
        finally { _suppressWidthEvents = false; }
        await PreviewAsync(entry, false);
    }

    /// <summary>Restores detected width or applies the current manual width to the focused image.</summary>
    private async void AutoWidthCheckbox_Changed(object sender, RoutedEventArgs args)
    {
        if (_suppressWidthEvents || _focused is not { } entry)
        {
            return;
        }
        var automatic = AutoWidthCheckbox.IsChecked == true;
        WidthNumberBox.IsEnabled = !automatic && AutoWidthCheckbox.IsEnabled;
        entry.WidthOverride = automatic ? null : (int)Math.Clamp(WidthNumberBox.Value, 1, 1024);
        _suppressWidthEvents = true;
        try { WidthNumberBox.Value = entry.EffectiveWidth; }
        finally { _suppressWidthEvents = false; }
        await PreviewAsync(entry, false);
    }

    /// <summary>Debounces manual width changes through the same bounded preview scheduler.</summary>
    private async void WidthNumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_suppressWidthEvents || !double.IsFinite(args.NewValue) || _focused is not { } entry
            || AutoWidthCheckbox.IsChecked == true)
        {
            return;
        }
        entry.WidthOverride = (int)Math.Clamp(args.NewValue, 1, 1024);
        await PreviewAsync(entry, true);
    }

    /// <summary>Uses one shared decode worker and rejects obsolete width, selection and source results.</summary>
    private async Task PreviewAsync(RleFileEntry entry, bool debounce)
    {
        if (_source is not { } source || !IsCurrent(source) || !_sourceReady || _preview is not { } preview)
        {
            return;
        }
        var revision = ++_previewRevision;
        ClearFrameChoices();
        var width = entry.EffectiveWidth;
        var widthKey = entry.WidthOverride.HasValue ? "BitmapBrowser.ManualDimensions" : "BitmapBrowser.AutoDimensions";
        if (BitmapFile.HasSelfDescribedDimensions(entry.FileName))
        {
            widthKey = "BitmapBrowser.HeaderDimensions";
        }
        BitmapPreview.SetLoading(true);
        LiveText.SetValue(PreviewInfoText, TextBlock.TextProperty, "");
        try
        {
            await preview.RunOnContextAsync(async token =>
            {
                if (debounce)
                {
                    await Task.Delay(300, token);
                }
                return await Task.Run(() =>
                {
                    RleConversionResult result;
                    ImageFrameInspection? frames = null;
                    string? diagnostic = null;
                    if (entry.FileName.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
                    {
                        (result, frames, diagnostic) = BitmapGifPreview.ReadFirst(entry.Source, BitmapGifPreview.DefaultPolicy, token);
                    }
                    else
                    {
                        result = BitmapConversion.Decode(entry.Source, entry.FileName, width, token);
                    }
                    token.ThrowIfCancellationRequested();
                    var image = result.Success ? NormalizePreview(result, token) : null;
                    token.ThrowIfCancellationRequested();
                    return (Result: result, Image: image, Frames: frames, Diagnostic: diagnostic);
                }, token);
            }, previewResult =>
            {
                var result = previewResult.Result;
                if (!IsCurrent(source) || !ReferenceEquals(_focused, entry) || entry.EffectiveWidth != width || revision != _previewRevision)
                {
                    return;
                }
                if (previewResult.Image is { } image)
                {
                    BitmapPreview.SetSource(image);
                    _frameDiagnostic = previewResult.Diagnostic;
                    if (previewResult.Frames is { FrameCount: > 0 } frames)
                    {
                        _frameEntry = entry;
                        _frameOptions = Enumerable.Range(0, frames.FrameCount).Select(index => new ImageFrameOption(index)).ToArray();
                        BitmapPreview.SetFrames(_frameOptions);
                    }
                    if (_frameEntry is not null || _frameDiagnostic is not null)
                    {
                        ShowFrameDetails(image);
                    }
                    else
                    {
                        LiveText.Bind(PreviewInfoText, TextBlock.TextProperty, widthKey, result.Width, result.Height);
                    }
                }
                else
                {
                    BitmapPreview.Clear();
                    LiveText.Bind(PreviewInfoText, TextBlock.TextProperty, "Status.BitmapPreviewFailed", result.ErrorMessage ?? "");
                }
            }, source.Snapshot.CancellationToken);
        }
        catch (Exception error)
        {
            if (IsCurrent(source) && ReferenceEquals(_focused, entry) && entry.EffectiveWidth == width && revision == _previewRevision)
            {
                BitmapPreview.Clear();
                LiveText.Bind(PreviewInfoText, TextBlock.TextProperty, "Status.BitmapPreviewFailed", error.Message);
            }
        }
    }

    /// <summary>Routes native pointer and keyboard frame choices through the retained preview scheduler.</summary>
    /// <param name="sender">The existing Shared image control.</param>
    /// <param name="frameIndex">The source's admitted zero-based frame identity.</param>
    private async void BitmapPreview_FrameChanged(object? sender, int frameIndex)
    {
        if (_frameEntry is { } entry && ReferenceEquals(_focused, entry) &&
            _frameOptions.Any(option => option.Index == frameIndex))
        {
            await PreviewFrameAsync(entry, frameIndex);
        }
    }

    /// <summary>Decodes a chosen GIF frame without replacing the source, selection, checks or preview worker.</summary>
    /// <param name="entry">The retained original occurrence owning the displayed frame choices.</param>
    /// <param name="frameIndex">A frame from the admitted optional prefix.</param>
    /// <returns>Completion after decoding, guarded publication or restoration of the last displayed choice.</returns>
    private async Task PreviewFrameAsync(RleFileEntry entry, int frameIndex)
    {
        if (_source is not { } source || !IsCurrent(source) || !_sourceReady || _preview is not { } preview ||
            !ReferenceEquals(_focused, entry) || !ReferenceEquals(_frameEntry, entry))
        {
            return;
        }
        var revision = ++_previewRevision;
        var width = entry.EffectiveWidth;
        BitmapPreview.SetLoading(true);
        try
        {
            await preview.RunAsync(token => BitmapGifPreview.DecodeFrame(entry.Source, frameIndex, BitmapGifPreview.DefaultPolicy, token),
                image =>
                {
                    if (!IsCurrent(source) || !ReferenceEquals(_focused, entry) || !ReferenceEquals(_frameEntry, entry) ||
                        entry.EffectiveWidth != width || revision != _previewRevision)
                    {
                        return;
                    }
                    BitmapPreview.SetSource(image, preserveViewport: true);
                    _displayedFrame = frameIndex;
                    ShowFrameDetails(image);
                }, source.Snapshot.CancellationToken);
        }
        catch (Exception error)
        {
            if (IsCurrent(source) && ReferenceEquals(_focused, entry) && ReferenceEquals(_frameEntry, entry) &&
                entry.EffectiveWidth == width && revision == _previewRevision)
            {
                LiveText.Bind(PreviewInfoText, TextBlock.TextProperty, "BitmapBrowser.FramePreviewFailed", frameIndex + 1, error.Message);
            }
        }
        finally
        {
            if (IsCurrent(source) && ReferenceEquals(_focused, entry) && ReferenceEquals(_frameEntry, entry) &&
                entry.EffectiveWidth == width && revision == _previewRevision)
            {
                // SetFrames changes the selector without firing FrameChanged. Decode failure/cancellation
                // never called SetSource, so the previous image remains visible while its choice is restored.
                BitmapPreview.SetFrames(_frameOptions, _displayedFrame);
                BitmapPreview.SetLoading(false);
            }
        }
    }

    /// <summary>Reports the selected original frame and any incomplete census without claiming a total frame count.</summary>
    /// <param name="image">The successfully decoded current frame.</param>
    private void ShowFrameDetails(DecodedImage image)
    {
        if (_frameDiagnostic is { } diagnostic)
        {
            LiveText.Bind(PreviewInfoText, TextBlock.TextProperty, "BitmapBrowser.FrameDimensionsLimited",
                image.Width, image.Height, _displayedFrame + 1, diagnostic);
        }
        else
        {
            LiveText.Bind(PreviewInfoText, TextBlock.TextProperty, "BitmapBrowser.FrameDimensions",
                image.Width, image.Height, _displayedFrame + 1);
        }
    }

    /// <summary>Removes obsolete frame identities before source or preview replacement without starting a decode.</summary>
    private void ClearFrameChoices()
    {
        _frameEntry = null;
        _frameOptions = [];
        _displayedFrame = 0;
        _frameDiagnostic = null;
        BitmapPreview.SetFrames([]);
    }

    /// <summary>Normalizes decoded preview pixels on the worker without applying gallery size limits.</summary>
    /// <param name="result">The unchanged decoder result, whose pixels must exactly match its positive dimensions.</param>
    /// <param name="token">Cancellation observed during RGB expansion; the caller checks it again before publication.</param>
    /// <returns>A borrowed RGBA view or one newly allocated opaque RGBA expansion of RGB pixels.</returns>
    /// <exception cref="ArgumentException">The dimensions are invalid or the pixels do not exactly describe one image.</exception>
    /// <exception cref="OperationCanceledException">RGB expansion is canceled before completion.</exception>
    private static DecodedImage NormalizePreview(RleConversionResult result, CancellationToken token)
    {
        if (result.RgbaPixels is { Length: > 0 } rgba)
        {
            return new DecodedImage(result.Width, result.Height, rgba);
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(result.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(result.Height);
        var length = result.RgbPixels.Length;
        if ((long)result.Width * result.Height * 3 != length)
        {
            throw new ArgumentException("Pixel data does not match the image dimensions.", nameof(result));
        }
        return new DecodedImage(result.Width, result.Height, PixelBuffers.OpaqueRgba(result.RgbPixels, token));
    }

    /// <summary>Preserves the original convert-all action under shared exclusive admission.</summary>
    private async void ConvertButton_Click(object sender, RoutedEventArgs args) =>
        await RunConversionAsync(false);

    /// <summary>Converts checked inputs even when a search currently hides them.</summary>
    private async void ConvertChecked_Click(object sender, RoutedEventArgs args) =>
        await RunConversionAsync(true);

    /// <summary>Captures source and persistent request authority before conversion admission.</summary>
    /// <param name="checkedOnly">Whether to convert only the captured checked inputs.</param>
    /// <returns>The complete existing conversion action and its failure reporting.</returns>
    private Task RunConversionAsync(bool checkedOnly)
    {
        if (_disposed || _conversion.IsBusy)
        {
            return Task.CompletedTask;
        }
        var revision = ++_conversionStatusRevision;
        // Job ownership and its result outlive the source currently displayed by Explore.
        var status = _paneStatus?.WithStatusAuthority(() => !_disposed && revision == _conversionStatusRevision, token: CancellationToken.None);
        _conversionStatus = status;
        return _conversion.RunAsync(() => ConvertAsync(checkedOnly, status));
    }

    /// <summary>Captures options and output names once, then runs shared ordered processing with partial failure reporting.</summary>
    /// <param name="checkedOnly">Whether the existing checked-only route is used.</param>
    /// <param name="status">Immutable request authority retained beyond successful job cleanup.</param>
    private async Task ConvertAsync(bool checkedOnly, ScopedWindowWorkflowServices? status)
    {
        if (_disposed || _source is not { } source || !IsCurrent(source) || !_sourceReady)
        {
            return;
        }
        if (!BitmapOutputFolder.TryCapturePath(out var outputDir) || outputDir is null)
        {
            return;
        }
        var entries = checkedOnly ? _browser.CaptureChecked().ToArray() : _files.ToArray();
        if (entries.Length == 0)
        {
            return;
        }
        // Include unchecked PNGs in reservations so in-place conversion cannot replace an authored source.
        var plans = BitmapOutputPathPlanner.Plan(_files.Select(entry => entry.Source.DisplayName).ToArray(), _inputDir);
        var paths = _files.Select((entry, index) => (entry, plans[index].RelativePngPath))
            .ToDictionary(item => item.entry, item => item.RelativePngPath);
        Action<Exception>? captureInputFailure = null;
        var requests = entries.Select(entry => new BitmapConversionRequest(entry.Source, entry.EffectiveWidth,
            Path.Combine(outputDir, paths[entry]))
        {
            CaptureInputFailure = error => captureInputFailure!(error)
        }).ToArray();
        await RetireConversionInputsAsync();
        if (!IsCurrent(source) || !_sourceReady)
        {
            return;
        }
        Exception? inputFailure = null;
        var inputOwner = RetainedWorkflowOperation.CreateBatchProjected(source.AcquireLease, BitmapConversion.GetRetirement,
            static () => { }, error => inputFailure = error, () => _conversionCts?.Cancel(), InputMessages);
        // The outer Shared workflow owns preflight and reporting; this exact source owner survives
        // only until its completed input cleanup succeeds, including explicit retry before another job.
        _conversionInputs = inputOwner;
        await inputOwner.RunAsync(() =>
        {
            captureInputFailure = inputOwner.CaptureInputFailure();
            return ConvertOwnedAsync(source, entries, requests, status, captureInputFailure);
        });
        if (inputFailure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(inputFailure);
        }
    }

    /// <summary>Runs the existing conversion and native result policy while Shared retains its exact original source.</summary>
    /// <param name="source">The immutable source captured before preflight cleanup and revalidated before admission.</param>
    /// <param name="entries">Original rows captured before cleanup or later selection changes.</param>
    /// <param name="requests">Original width and output plans with the admitted source owner's stable failure receiver.</param>
    /// <param name="status">The existing immutable outer workflow status authority.</param>
    /// <param name="captureInputFailure">The Shared receiver captured before worker processing or cancellation normalization.</param>
    /// <returns>Completion after worker, native terminal reconciliation and original status publication.</returns>
    private async Task ConvertOwnedAsync(ExploreSourceLifetime source, RleFileEntry[] entries,
        BitmapConversionRequest[] requests, ScopedWindowWorkflowServices? status, Action<Exception> captureInputFailure)
    {
        var presenter = _exportPresenter
            ?? throw new InvalidOperationException("Configure bitmap window services before conversion.");
        var progressStatus = status
            ?? throw new InvalidOperationException("Configure bitmap window services before conversion.");
        using var cancellation = new CancellationTokenSource();
        _conversionCts = cancellation;
        var token = cancellation.Token;
        var generation = ++_conversionGeneration;
        _presentedConversionGeneration = generation;
        var stopwatch = Stopwatch.StartNew();
        var processed = 0;
        var failures = 0;
        var canceled = false;
        Exception? operationFailure = null;
        List<Exception> presentationFailures = [];
        try
        {
            foreach (var entry in entries)
            {
                entry.Status = ExtractionStatus.Pending;
                entry.ConversionError = "";
            }
            ApplyExportPresentation(source, generation, () => ConversionStatus.Visibility = Visibility.Visible);
            using var scope = progressStatus.BeginProgressResource("BitmapBrowser.Converting");
            var request = new SequentialOperationRequest<BitmapConversionRequest, BitmapConversionOutcome>(requests,
                starting: (index, _) => DispatcherQueue.TryEnqueue(() =>
                {
                    if (IsCurrent(source) && _conversionGeneration == generation)
                    {
                        entries[index].Status = ExtractionStatus.Processing;
                    }
                }),
                completed: item =>
                {
                    var done = Interlocked.Increment(ref processed);
                    if (!item.Result.Success)
                    {
                        Interlocked.Increment(ref failures);
                    }
                    scope.Report(done, entries.Length);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!IsCurrent(source) || _conversionGeneration != generation)
                        {
                            return;
                        }
                        entries[item.Index].Status = item.Result.Success ? ExtractionStatus.Done : ExtractionStatus.Error;
                        entries[item.Index].ConversionError = item.Result.ErrorMessage ?? "";
                    });
                });
            // This action retains the original child lease until worker and presentation drain.
            // Failed bitmap inputs must retire before that lease, including canceled unobserved items.
            var execution = presenter.RunAsync(request, cancellationToken: token);
            if (!CanPresentExport(source, generation))
            {
                // Row/setup notifications can replace the source before native job admission.
                // Drain the admitted job even if clearing its obsolete controls fails.
                try { presenter.ClearPresentation(); }
                catch (Exception error) { presentationFailures.Add(error); }
                try { UpdateUiState(); }
                catch (Exception error) { presentationFailures.Add(error); }
            }
            var presented = await execution;
            if (presented.Operation.ExecutionFailure is { } executionFailure)
            {
                captureInputFailure(executionFailure);
            }
            canceled = presented.Operation.Outcome == OperationJobOutcome.Canceled;
            // Keep retirement/observer failures outside the cooperative-cancellation catch below.
            operationFailure = GetExportFailure(presented, token.IsCancellationRequested);
        }
        catch (OperationCanceledException error) when (token.IsCancellationRequested)
        {
            captureInputFailure(error);
            // Completed outputs remain valid under the existing cancellation policy.
        }
        catch (Exception error)
        {
            captureInputFailure(error);
            operationFailure = error;
        }
        finally
        {
            _conversionCts = null;
            try
            {
                // Shared uses item counts while running and hides terminal progress. Keep Bitmap's
                // original visible percentage, based on completed callbacks rather than post-cancel returns.
                ApplyExportPresentation(source, generation, () => ConversionProgress.Maximum = 100);
                ApplyExportPresentation(source, generation, () => ConversionProgress.Value = 100.0 * processed / entries.Length);
                ApplyExportPresentation(source, generation, () => ConversionProgress.Visibility = Visibility.Visible);
            }
            catch (Exception error) { presentationFailures.Add(error); }
        }
        if (presentationFailures.Count > 0)
        {
            if (operationFailure is not null)
            {
                presentationFailures.Insert(0, operationFailure);
            }
            operationFailure = presentationFailures.Count == 1
                ? presentationFailures[0]
                : new AggregateException("Bitmap export presentation failed.", presentationFailures);
        }
        if (operationFailure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(operationFailure);
        }
        status?.SetStatusResource(
            canceled || token.IsCancellationRequested ? "Status.BitmapConversionCancelled" : "Status.BitmapConversionCompleted",
            processed, failures, stopwatch.Elapsed.TotalSeconds);
    }

    /// <summary>Preserves Bitmap's original execution-then-release failure policy while observing native failures.</summary>
    /// <param name="presentation">The result after the admitted worker and native presentation have drained.</param>
    /// <param name="cancellationRequested">The existing caller token state used by Bitmap's cancellation policy.</param>
    /// <returns>The retained original failure or aggregate, or null for a successful/cooperatively canceled job.</returns>
    private static Exception? GetExportFailure(
        ExportPresentationResult<BitmapConversionRequest, BitmapConversionOutcome> presentation,
        bool cancellationRequested)
    {
        var result = presentation.Operation;
        var failure = result.ExecutionFailure;
        if (failure is OperationCanceledException && cancellationRequested)
        {
            failure = null;
        }
        if (result.CleanupFailure is { } cleanupFailure)
        {
            failure = failure is null ? cleanupFailure : new AggregateException(failure, cleanupFailure);
        }
        List<Exception> displayFailures = [.. presentation.PresentationFailures, .. result.PresentationFailures];
        if (result.CancellationFailure is { } cancellationFailure)
        {
            displayFailures.Add(cancellationFailure);
        }
        if (displayFailures.Count > 0)
        {
            if (failure is not null)
            {
                displayFailures.Insert(0, failure);
            }
            failure = displayFailures.Count == 1 ? displayFailures[0]
                : new AggregateException("Bitmap export presentation failed.", displayFailures);
        }
        return failure;
    }

    /// <summary>Revokes obsolete inline progress without canceling an independently leased conversion.</summary>
    /// <remarks>The existing busy-state refresh keeps cancellation reachable after a source replacement.</remarks>
    private void ClearExportPresentation()
    {
        _presentedConversionGeneration = null;
        try
        {
            _exportPresenter?.ClearPresentation();
        }
        finally
        {
            if (!_disposed && _presentedConversionGeneration is null)
            {
                ConversionStatus.Visibility = Visibility.Collapsed;
            }
        }
    }

    /// <summary>Checks the original displayed source and export identity before a native property write.</summary>
    /// <param name="source">The source captured before job admission.</param>
    /// <param name="generation">The original conversion's independent identity.</param>
    /// <returns>Whether this export still owns local progress presentation.</returns>
    private bool CanPresentExport(ExploreSourceLifetime source, long generation) =>
        IsCurrent(source) && _presentedConversionGeneration == generation;

    /// <summary>Applies one native property update while rejecting source reset or reentrant replacement.</summary>
    /// <param name="source">The originally displayed source.</param>
    /// <param name="generation">The exact admitted conversion.</param>
    /// <param name="mutation">One property update, not a group of reentrant writes.</param>
    private void ApplyExportPresentation(ExploreSourceLifetime source, long generation, Action mutation)
    {
        if (CanPresentExport(source, generation))
        {
            mutation();
        }
    }

    /// <summary>Cancels the active conversion independently of browser navigation.</summary>
    private void CancelButton_Click(object sender, RoutedEventArgs args) => _conversionCts?.Cancel();

    /// <summary>Retires the previous completed source owner without canceling an export still using it.</summary>
    /// <returns>Completion after one explicit input cleanup attempt; a failed owner remains available for retry.</returns>
    private async Task RetireConversionInputsAsync()
    {
        if (_conversionInputs is not { } owner || owner.IsBusy)
        {
            return;
        }
        await owner.DisposeAsync();
        if (ReferenceEquals(_conversionInputs, owner))
        {
            _conversionInputs = null;
        }
    }

    /// <summary>Starts observed shutdown for callers that cannot await it.</summary>
    public void Dispose() => _ = ObserveDisposalAsync();

    /// <summary>Stops admission and retains a retryable shutdown until all accepted work has drained.</summary>
    public ValueTask DisposeAsync()
    {
        if (_disposeTask is null || _disposeTask.IsFaulted)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposeTask = completion.Task;
            _ = CompleteDisposalAsync(completion);
        }
        return new ValueTask(_disposeTask);
    }

    /// <summary>Observes shutdown failures for legacy synchronous callers.</summary>
    private async Task ObserveDisposalAsync()
    {
        try { await DisposeAsync(); }
        catch (Exception error) { Trace.TraceError("Bitmap browser shutdown failed: {0}", error); }
    }

    /// <summary>Visits all cleanup owners and completes the marker already visible to reentrant callers.</summary>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        _disposed = true;
        Loaded -= BitmapConverterTab_Loaded;
        Unloaded -= BitmapConverterTab_Unloaded;
        _browser.PreviewRequested -= Browser_PreviewRequested;
        _browser.ChecksChanged -= Browser_ChecksChanged;
        BitmapPreview.FrameChanged -= BitmapPreview_FrameChanged;
        BitmapOutputFolder.PathChanged -= OutputPathChanged;
        BitmapOutputFolder.BrowseRequested -= OutputBrowseRequested;
        List<Exception> failures = [];
        try
        {
            if (_conversionCts is { } cancellation)
            {
                await cancellation.CancelAsync();
            }
        }
        catch (Exception error) { failures.Add(error); }
        var conversionDrain = _conversion.DisposeAsync();
        try { await ResetExploreAsync(); }
        catch (Exception error) { failures.Add(error); }
        try { await conversionDrain; }
        catch (Exception error) { failures.Add(error); }
        try
        {
            // Original explicit cancellation and the full action drain retire all admitted work first.
            // Shared then detaches idle borrowed controls without replaying a failed lease retirement.
            if (_exportPresenter is not null)
            {
                await _exportPresenter.DisposeAsync();
            }
        }
        catch (Exception error) { failures.Add(error); }
        try { await RetireConversionInputsAsync(); }
        catch (Exception error) { failures.Add(error); }
        try { await _browser.DisposeAsync(); }
        catch (Exception error) { failures.Add(error); }
        // Shared closes layout admission before fallible cleanup; retain its first failure on retries.
        if (!_workspaceDisposalAttempted)
        {
            _workspaceDisposalAttempted = true;
            try { BitmapWorkspace.Dispose(); }
            catch (Exception error) { _workspaceDisposalFailure = error; }
        }
        if (_workspaceDisposalFailure is { } workspaceFailure)
        {
            failures.Add(workspaceFailure);
        }
        if (failures.Count == 0)
        {
            completion.TrySetResult();
        }
        else
        {
            completion.TrySetException(new AggregateException("Bitmap browser shutdown failed.", failures));
        }
    }
}
