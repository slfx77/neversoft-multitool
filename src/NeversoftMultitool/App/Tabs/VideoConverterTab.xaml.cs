using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.WinUI.Controls;
using Slfx77.Multitool.WinUI.Layout;
using Slfx77.Multitool.WinUI.Workflows;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Concurrency;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool;

public sealed partial class VideoConverterTab : UserControl, IDisposable, IAsyncDisposable
{
    // .nds is included so the Proving Ground DS cart's bink/*.bik interview
    // videos can be browsed and played straight from the ROM.
    private static readonly string[] ArchiveExtensions = [".ps2", ".pak", ".wad", ".pre", ".prx", ".pkr", ".nds"];

    private readonly VideoConverterTabConversionController _conversionController = new();
    private readonly ObservableCollection<SfdFileEntry> _items = [];
    private readonly HashSet<Task> _archiveScans = [];
    private readonly DebouncedAction? _persistVolume;
    private readonly VideoConverterTabPreviewController _previewController;
    private readonly VideoBrowserPresentation _browser;
    private BrowserSnapshot? _conversionSnapshot;
    private ExploreSourceLifetime? _folderCartridges;
    private ScopedWindowWorkflowServices? _status;
    private ScopedWindowWorkflowServices? _paneStatus;
    private IExploreSourceActions? _sourceActions;
    private bool _sourceReady;
    private Task? _disposeTask;
    private Task? _presentationDisposal;
    private bool _playerDisposed;
    private bool _roundedClipDisposed;
    private bool _workspaceDisposalAttempted;
    private Exception? _workspaceDisposalFailure;
    private bool _disposed;
    private bool _ffmpegAvailable;
    private string _inputDir = string.Empty;
    private bool _outputManuallySet;
    private bool _settingDefaultOutput;
    private readonly LatestOnlyJob _probeJobs = new(maximumConcurrency: 1);
    private bool _probeShutdownObserved;
    private readonly ScrollViewerPanGesture _panGesture = new();
    private readonly IDisposable _roundedClip;

    /// <summary>Creates the retained shared browser beside the existing native preview and conversion workflow.</summary>
    public VideoConverterTab()
    {
        InitializeComponent();
        VideoOutputFolder.PathChanged += OutputPathChanged;
        VideoOutputFolder.BrowseRequested += OutputBrowseRequested;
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
            throw new InvalidOperationException("The video pane cannot change its window source owner.");
        }
        _sourceActions = sourceActions;
    }

    /// <summary>Retains initial pane authority and borrows each later scope for the current browsing source.</summary>
    /// <param name="status">The initial window scope or a replacement source scope captured by subsequent requests.</param>
    /// <exception cref="ArgumentNullException">The captured workflow services are null.</exception>
    /// <exception cref="ObjectDisposedException">The pane has begun retirement.</exception>
    internal void ConfigureStatus(ScopedWindowWorkflowServices status)
    {
        ArgumentNullException.ThrowIfNull(status);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_paneStatus is null)
        {
            VideoOutputFolder.Initialize(status.Localization, "Video.Output");
            _paneStatus = status.WithStatusAuthority(() => !_disposed, CancellationToken.None);
        }
        _status = status;
    }

    /// <summary>Gets the current borrowed scope solely for capturing a new synchronous request.</summary>
    /// <exception cref="InvalidOperationException">The window has not admitted this pane's status services.</exception>
    private ScopedWindowWorkflowServices StatusServices => _status
        ?? throw new InvalidOperationException("The video pane requires its admitted workflow status services.");

    /// <summary>Gets the initial borrowed pane scope for jobs that retain their own admitted input lifetime.</summary>
    /// <exception cref="InvalidOperationException">The window has not admitted this pane's status services.</exception>
    private ScopedWindowWorkflowServices PaneStatusServices => _paneStatus
        ?? throw new InvalidOperationException("The video pane requires its admitted workflow status services.");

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

        _conversionSnapshot = null;
        _sourceReady = false;
        UpdateUiState();
        await ClearPresentationAsync();
        if (_disposed) return;
        _items.Clear();
        UpdateUiState();
    }

    /// <summary>Initiates retained shutdown for legacy synchronous owners and reports asynchronous failures.</summary>
    public void Dispose() => _ = DisposeAndReportAsync();

    /// <summary>Stops media and drains conversion work, allowing failed conversion-source releases to be retried.</summary>
    /// <returns>The shared cleanup attempt; successful presentation teardown is never repeated.</returns>
    public ValueTask DisposeAsync()
    {
        if (_disposeTask is null || _disposeTask.IsFaulted || _disposeTask.IsCanceled)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposeTask = completion.Task;
            _ = CompleteDisposalAsync(completion);
        }
        return new ValueTask(_disposeTask);
    }

    /// <summary>Completes the task published before disposal invokes any reentrant callbacks.</summary>
    /// <param name="completion">The retained completion source shared by all shutdown callers.</param>
    /// <returns>Completion after shutdown succeeds or its exception has been retained.</returns>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        try
        {
            await DisposeCoreAsync();
            completion.TrySetResult();
        }
        catch (Exception exception) { completion.TrySetException(exception); }
    }

    /// <summary>Observes asynchronous cleanup from the legacy unload notification.</summary>
    /// <returns>Completion after any failure has been recorded in the existing diagnostic stream.</returns>
    private async Task DisposeAndReportAsync()
    {
        try { await DisposeAsync(); }
        catch (Exception exception) { System.Diagnostics.Trace.TraceError("Video browser shutdown failed: {0}", exception); }
    }

    /// <summary>Retries failed conversion and presentation owners while retaining successful shutdown results.</summary>
    /// <returns>Completion after both independent owners settle, retaining either failure.</returns>
    private async Task DisposeCoreAsync()
    {
        var conversionDisposal = DisposeOwnerAsync(_conversionController);
        if (_presentationDisposal is null || _presentationDisposal.IsFaulted || _presentationDisposal.IsCanceled)
        {
            _presentationDisposal = DisposePresentationAsync();
        }
        List<Exception> failures = [];
        foreach (var disposal in new[] { conversionDisposal, _presentationDisposal })
        {
            try
            {
                await disposal;
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }
        if (failures.Count != 0)
        {
            throw new AggregateException("Video browser shutdown failed.", failures);
        }
    }

    /// <summary>Detaches observers, drains admitted archive scans, then retires preview, browser, player and layout.</summary>
    /// <returns>Completion after owners settle; preview failures retain the player, and terminal layout failures remain observable.</returns>
    private async Task DisposePresentationAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            VideoOutputFolder.PathChanged -= OutputPathChanged;
            VideoOutputFolder.BrowseRequested -= OutputBrowseRequested;
            Loaded -= OnBrowserLoaded;
            Unloaded -= VideoConverterTab_Unloaded;
            _browser.PreviewRequested -= OnBrowserPreviewRequested;
            VideoSearchToolbar.SettingsFailed -= OnBrowserSettingsFailed;
            VideoPlayer.VolumeChanged -= OnPlaybackVolumeChanged;
        }
        await Task.WhenAll(_archiveScans.ToArray());
        RetireFolderCartridges();
        var failures = new List<Exception>();
        try { _panGesture.Dispose(); }
        catch (Exception exception) { failures.Add(exception); }
        // Native metadata work and its read guards retire before the browser can release their source.
        try { await DrainBackgroundProbeAsync(shutdown: true); }
        catch (Exception exception) { failures.Add(exception); }
        var previewDisposal = DisposeOwnerAsync(_previewController);
        var browserDisposal = DisposeOwnerAsync(_browser);
        try
        {
            if (!_roundedClipDisposed)
            {
                _roundedClip.Dispose();
                _roundedClipDisposed = true;
            }
        }
        catch (Exception exception) { failures.Add(exception); }
        foreach (var disposal in new[] { previewDisposal, browserDisposal })
        {
            try { await disposal; }
            catch (Exception exception) { failures.Add(exception); }
        }
        if (previewDisposal.IsCompletedSuccessfully && !_playerDisposed)
        {
            try { VideoPlayer.Dispose(); _playerDisposed = true; }
            catch (Exception exception) { failures.Add(exception); }
        }
        if (!_workspaceDisposalAttempted)
        {
            // Layout retirement is terminal; a later no-op Dispose cannot prove recovery.
            _workspaceDisposalAttempted = true;
            try { VideoWorkspace.Dispose(); }
            catch (Exception exception) { _workspaceDisposalFailure = exception; }
        }
        if (_workspaceDisposalFailure is { } workspaceFailure)
        {
            failures.Add(workspaceFailure);
        }
        if (failures.Count != 0)
        {
            throw new AggregateException("Video browser shutdown failed.", failures);
        }
    }

    /// <summary>Captures synchronous disposal failures while starting each independent owner drain.</summary>
    /// <param name="owner">A controller or browser whose retained work must finish before native teardown.</param>
    /// <returns>Completion or the captured disposal failure.</returns>
    private static async Task DisposeOwnerAsync(IAsyncDisposable owner) => await owner.DisposeAsync();

    /// <summary>Clears the old source's export display and retires preview/thumbnail work independently.</summary>
    /// <returns>Completion after presentation clears; independently leased conversions continue with their original results.</returns>
    private async Task ClearPresentationAsync()
    {
        RetireFolderCartridges();
        var probeDrain = DrainBackgroundProbeAsync(shutdown: false);
        var failures = new List<Exception>();
        try { _panGesture.End(); }
        catch (Exception exception) { failures.Add(exception); }
        try { _conversionController.ClearPresentation(); }
        catch (Exception exception) { failures.Add(exception); }
        try
        {
            UpdateUiState();
        }
        catch (Exception exception) { failures.Add(exception); }
        try { await probeDrain; }
        catch (Exception exception) { failures.Add(exception); }
        try { await _previewController.ClearPreviewAsync(); }
        catch (Exception exception) { failures.Add(exception); }
        try { await _browser.ClearAsync(); }
        catch (Exception exception) { failures.Add(exception); }
        if (failures.Count != 0)
        {
            throw new AggregateException("Video presentation cleanup failed.", failures);
        }
    }

    private void RetireFolderCartridges()
    {
        if (_folderCartridges is { } owner)
        {
            _previewController.RetainSourceRetirement(owner);
            _folderCartridges = null;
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

    /// <summary>Preserves the legacy folder entry point without admitting posters that lack a retained Explore snapshot.</summary>
    /// <param name="path">The loose folder to scan and display.</param>
    /// <returns>Completion of source scanning and metadata publication.</returns>
    internal Task LoadExploreFolderAsync(string path) => LoadExploreFolderAsync(path, null);

    /// <summary>Passes the window's lazy cache owner to the shared video gallery without creating storage.</summary>
    /// <param name="cache">The application cache owner belonging to this window.</param>
    internal void ConfigureThumbnailCache(ApplicationThumbnailCache cache) => _browser.ConfigureThumbnailCache(cache);

    /// <summary>Uses the window's Windows-first fallback codec registration for video previews.</summary>
    /// <param name="decoders">Optional FFmpeg followed by application codec providers.</param>
    internal void ConfigureMediaDecoders(Slfx77.Multitool.Media.Playback.DecodedMediaProviderChain decoders)
    {
        _previewController.ConfigureMediaDecoders(decoders);
        _browser.ConfigureMediaDecoders(decoders);
    }

    /// <summary>Scans the current folder and lets lazy posters retain their own source lease.</summary>
    /// <param name="path">The folder selected by the window's Explore session.</param>
    /// <param name="snapshot">The matching source snapshot; null retains the legacy metadata-only presentation.</param>
    /// <returns>Completion after scan and publication, without waiting for lazy posters.</returns>
    /// <exception cref="OperationCanceledException">The source owner cancels discovery before publication.</exception>
    internal async Task LoadExploreFolderAsync(string path, BrowserSnapshot? snapshot)
    {
        _conversionSnapshot = null;
        _sourceReady = false;
        UpdateUiState();
        _inputDir = path;
        InputPathText.Text = _inputDir;
        DefaultOutputToInput(path);
        await ClearPresentationAsync();
        if (_disposed) return;
        _items.Clear();

        // The recursive scan sniffs headers per file — keep it off the UI thread.
        var token = snapshot?.CancellationToken ?? CancellationToken.None;
        token.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _archiveScans.Add(completion.Task);
        ExploreSourceLifetime? preparing = null;
        try
        {
            preparing = snapshot is null ? null : new ExploreSourceLifetime(snapshot);
            var entries = await Task.Run(() => VideoConverterTabOperations.ReadFolderEntries(path, preparing, token), token);
            if (_disposed)
            {
                return;
            }
            token.ThrowIfCancellationRequested();
            preparing?.CompleteScan();
            RetireFolderCartridges();
            _folderCartridges = preparing;
            preparing = null;
            foreach (var entry in entries)
            {
                _items.Add(entry);
            }

            _conversionSnapshot = snapshot;
            _sourceReady = true;
            await _browser.ReplaceItemsAsync(_items, snapshot);
            UpdateUiState();
            StartBackgroundProbe();
        }
        finally
        {
            try
            {
                if (preparing is not null)
                {
                    try { await preparing.DisposeAsync(); }
                    catch
                    {
                        _previewController.RetainSourceRetirement(preparing);
                        throw;
                    }
                }
            }
            finally
            {
                _archiveScans.Remove(completion.Task);
                completion.TrySetResult();
            }
        }
    }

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
            var path = await status.PickFileAsync(ArchiveExtensions);
            return _disposed || path is null ? null : new ExploreSourceRequest(path, true);
        });
    }

    /// <summary>Routes the legacy archive entry point through the window's source owner.</summary>
    /// <param name="path">The archive to open in Explore.</param>
    /// <returns>Completion of the window's source change and selected-view discovery.</returns>
    /// <exception cref="InvalidOperationException">The view is not attached to a window source owner.</exception>
    internal Task LoadExploreArchiveAsync(string path)
    {
        if (_disposed) { return Task.CompletedTask; }
        var commands = _sourceActions
            ?? throw new InvalidOperationException("Archive video browsing requires a window-owned Explore source.");
        var request = new ExploreSourceRequest(path, true);
        return commands.RunAsync(() => Task.FromResult<ExploreSourceRequest?>(_disposed ? null : request));
    }

    /// <summary>Scans the archive already owned by Explore, retaining original entry occurrences and source lifetime.</summary>
    /// <param name="path">The archive selected through Explore.</param>
    /// <param name="snapshot">The window's actual archive source; the scan borrows its filesystem.</param>
    /// <returns>Completion of prior preview retirement, archive discovery and metadata publication.</returns>
    /// <exception cref="ObjectDisposedException">Pane shutdown has begun, preventing new scan admission.</exception>
    /// <remarks>Admitted scans drain before controller shutdown. Failed input cleanup retains its source lease for retry.</remarks>
    internal async Task LoadExploreArchiveAsync(string path, BrowserSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var scanCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _archiveScans.Add(scanCompletion.Task);
        try
        {
            var status = StatusServices;
            var loadingLease = snapshot.AcquireLease();
            var leaseTransferred = false;
            try
            {
                var source = snapshot.Source as ExploreArchiveSource
                    ?? throw new ArgumentException("The video archive loader requires an archive snapshot.", nameof(snapshot));
                var expectedSourceId = new Uri(Path.GetFullPath(path)).AbsoluteUri;
                if (!StringComparer.Ordinal.Equals(source.Id, expectedSourceId))
                {
                    throw new ArgumentException("The archive path does not match the retained Explore source.", nameof(path));
                }
                var token = snapshot.CancellationToken;
                token.ThrowIfCancellationRequested();
                _conversionSnapshot = null;
                _sourceReady = false;
                UpdateUiState();
                _inputDir = Path.GetDirectoryName(path) ?? "";
                InputPathText.Text = path;
                if (_inputDir.Length > 0)
                {
                    DefaultOutputToInput(_inputDir);
                }

                await ClearPresentationAsync();
                if (_disposed)
                {
                    return;
                }
                token.ThrowIfCancellationRequested();
                _items.Clear();

                var entries = await Task.Run<List<SfdFileEntry>?>(async () =>
                {
                    var backend = source.BorrowLegacyBackend();
                    if (backend == null)
                    {
                        return null;
                    }

                    var found = new List<SfdFileEntry>();
                    foreach (var archiveEntry in backend.Entries)
                    {
                        token.ThrowIfCancellationRequested();
                        var entrySource = new ArchiveAssetSource(backend, archiveEntry);
                        if (!await VideoConverterTabOperations.IsVideoFileAsync(entrySource, token))
                        {
                            continue;
                        }

                        found.Add(VideoConverterTabOperations.CreateEntryForArchiveEntry(entrySource));
                    }

                    return found;
                }, token);

                if (_disposed)
                {
                    return;
                }
                token.ThrowIfCancellationRequested();
                if (entries is null)
                {
                    status.SetStatusResource("Status.VideoArchiveUnsupported", Path.GetFileName(path));
                    UpdateUiState();
                    return;
                }
                _conversionSnapshot = snapshot;
                foreach (var entry in entries.OrderBy(en => en.RelativePath, StringComparer.OrdinalIgnoreCase))
                {
                    _items.Add(entry);
                }
                _sourceReady = true;
                await _browser.ReplaceItemsAsync(_items, snapshot);
                var archiveName = Path.GetFileName(path);
                if (entries.Count == 0)
                {
                    status.SetStatusResource("Status.VideoArchiveEmpty", archiveName);
                }
                else
                {
                    status.SetStatusResource("Status.VideoArchiveFound", entries.Count, archiveName);
                }
                UpdateUiState();
            }
            catch (Exception failure)
            {
                var retirement = ArchiveVideoAdmission.GetRetirement(failure);
                if (retirement is not null)
                {
                    _previewController.RetainSourceRetirement(new MediaInputOwner(retirement, loadingLease));
                    leaseTransferred = true;
                }
                throw;
            }
            finally
            {
                if (!leaseTransferred)
                {
                    await loadingLease.DisposeAsync();
                }
            }
        }
        finally
        {
            _archiveScans.Remove(scanCompletion.Task);
            scanCompletion.TrySetResult();
        }
    }

    /// <summary>Updates next-job admission on shared destination edits while preserving the current job's captured output.</summary>
    /// <param name="sender">The retained shared output control.</param>
    /// <param name="e">The native path-change notification after preceding validation clears.</param>
    private void OutputPathChanged(object? sender, EventArgs e)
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

    /// <summary>Uses Shared picker admission for the independent destination, accepting source changes while alive.</summary>
    /// <param name="sender">The shared output-folder browse command.</param>
    /// <param name="e">The native activation notification.</param>
    private async void OutputBrowseRequested(object sender, RoutedEventArgs e)
    {
        if (_disposed || _paneStatus is not { } status)
        {
            return;
        }
        try
        {
            var path = await VideoOutputFolder.PickAsync(() => status.PickFolderAsync(), () => !_disposed);
            if (path is null || _disposed)
            {
                return;
            }
            // Choosing the same automatic destination is still an explicit user preference.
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

    /// <summary>Uses the current input folder until the user types or explicitly chooses an independent destination.</summary>
    /// <param name="dir">The source folder or archive's containing directory.</param>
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
            VideoOutputFolder.Path = dir;
        }
        finally
        {
            _settingDefaultOutput = previous;
        }
        UpdateUiState();
    }

    /// <summary>Captures one original source and schedules metadata without delaying browser publication or playback.</summary>
    /// <remarks>The shared latest-request owner bounds probing to one worker and retains its source through guard cleanup.
    /// Existing nonempty metadata is never replaced by this deferred browse pass.</remarks>
    private void StartBackgroundProbe()
    {
        if (_disposed || !_sourceReady)
        {
            return;
        }
        var snapshot = _conversionSnapshot;
        if (snapshot?.CancellationToken.IsCancellationRequested == true)
        {
            return;
        }
        var entries = _items.Select(entry => (Entry: entry, Duration: entry.DurationDisplay,
            Resolution: entry.ResolutionDisplay)).ToArray();
        BrowserLease? sourceLease;
        try { sourceLease = snapshot?.AcquireLease(); }
        catch (InvalidOperationException) when (snapshot?.CancellationToken.IsCancellationRequested == true) { return; }
        var inputs = RetainedWorkflowOperation.CreateBatchProjected(VideoConverterTabOperations.GetProbeRetirement,
            static () => { },
            static error => System.Diagnostics.Trace.TraceError("Video metadata input failed: {0}", error),
            static () => { }, new RetainedWorkflowOperationMessages(
                "No video metadata preparation is active.", "Video metadata preparation already drained.",
                "Video metadata inputs failed.", "Video metadata preparation and input cleanup failed.",
                "Video metadata input cleanup reporting failed.", "Video metadata input retirement retry failed.",
                "Video metadata input retirement failed."));
        // The scan owns one existing source lease. Native work and guards retire before that original lease.
        var inputOwner = sourceLease is null ? new MediaInputOwner(inputs) : new MediaInputOwner(inputs, sourceLease);
        _ = RunBackgroundProbeAsync(snapshot, entries, inputs, inputOwner);
    }

    /// <summary>Transfers captured input cleanup to Shared even when closed admission prevents metadata preparation.</summary>
    /// <param name="snapshot">The exact source generation; null preserves legacy loose-folder presentation.</param>
    /// <param name="entries">Original rows and their metadata before the deferred request begins.</param>
    /// <param name="inputs">The request-local Shared owner of pending native and read-guard cleanup.</param>
    /// <param name="inputOwner">Native/guard retirement followed by the already acquired source lease.</param>
    /// <returns>Completion after this scan drains and its first ordered input-retirement attempt finishes.</returns>
    private async Task RunBackgroundProbeAsync(BrowserSnapshot? snapshot,
        (SfdFileEntry Entry, string Duration, string Resolution)[] entries,
        RetainedWorkflowOperation inputs, MediaInputOwner inputOwner)
    {
        try
        {
            await _probeJobs.RunOwnedRetainedOnContextAsync(token =>
                inputs.RunAsync(static () => MediaInputLease.Own(),
                    () => ProbeEntriesAsync(snapshot, entries, inputs.CaptureInputFailure(), token)),
                inputOwner, snapshot?.CancellationToken ?? CancellationToken.None);
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError("Video metadata preparation failed: {0}", error);
        }
    }

    /// <summary>Runs native metadata and game probes on the bounded worker, queueing only unchanged empty browse fields.</summary>
    /// <param name="snapshot">The admitted source generation, borrowed for identity checks only.</param>
    /// <param name="entries">Original rows with their pre-request duration and resolution.</param>
    /// <param name="captureFailure">The stable Shared receiver retaining fully published native/guard-cleanup failures.</param>
    /// <param name="token">The retained selection token, invalidated by replacement, clear or shutdown.</param>
    /// <returns>Completion after all admitted probes and their native source teardown finish.</returns>
    private async Task ProbeEntriesAsync(BrowserSnapshot? snapshot,
        (SfdFileEntry Entry, string Duration, string Resolution)[] entries,
        Action<Exception> captureFailure, CancellationToken token)
    {
        try
        {
            await Task.Run(async () =>
            {
                foreach (var (entry, previousDuration, previousResolution) in entries)
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }
                    if (entry.Source.FileSystemPath is not { } filePath)
                    {
                        continue;
                    }
                    try
                    {
                        var revision = new FileInfo(filePath);
                        var length = revision.Length;
                        var modified = revision.LastWriteTimeUtc;
                        var (duration, resolution) = await VideoConverterTabOperations.ProbeFileAsync(filePath, token)
                            .ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (!IsCurrentMetadataProbe(snapshot, token) || !IsSameProbeFile(filePath, length, modified))
                            {
                                return;
                            }
                            if (previousDuration.Length == 0 && entry.DurationDisplay.Length == 0 && duration.Length != 0)
                            {
                                entry.DurationDisplay = duration;
                            }
                            if (previousResolution.Length == 0 && entry.ResolutionDisplay.Length == 0 && resolution.Length != 0)
                            {
                                entry.ResolutionDisplay = resolution;
                            }
                        });
                    }
                    catch (Exception error)
                    {
                        captureFailure(error);
                        var cleanupPending = VideoConverterTabOperations.HasPendingProbeRetirement(error);
                        if (!cleanupPending && error is OperationCanceledException canceled
                            && canceled.CancellationToken == token && token.IsCancellationRequested)
                        {
                            return;
                        }
                        System.Diagnostics.Trace.TraceError("Video metadata probe failed for {0}: {1}", filePath, error);
                        if (cleanupPending)
                        {
                            // Stop before another native source or read guard can accumulate behind pending retirement.
                            return;
                        }
                    }
                }
            }, token);
        }
        catch (OperationCanceledException error) when (error.CancellationToken == token && token.IsCancellationRequested)
        {
            // Cancellation before worker admission has no prepared input and is an ordinary source transition.
        }
    }

    /// <summary>Rejects queued publication after source replacement, cancellation or application shutdown.</summary>
    /// <param name="snapshot">The exact source captured before scheduler admission.</param>
    /// <param name="token">Shared's retained request token, which remains valid after preparation returns.</param>
    /// <returns>Whether this pane still presents the admitted source generation.</returns>
    private bool IsCurrentMetadataProbe(BrowserSnapshot? snapshot, CancellationToken token)
        => !_disposed && _sourceReady && !token.IsCancellationRequested
           && ReferenceEquals(_conversionSnapshot, snapshot) && snapshot?.CancellationToken.IsCancellationRequested != true;

    /// <summary>Discards a probe result if its original loose file has changed since preparation began.</summary>
    /// <param name="path">The captured original file, never a name-based replacement.</param>
    /// <param name="length">The observed byte extent before acquiring the read guard.</param>
    /// <param name="modified">The observed UTC write time before acquiring the read guard.</param>
    /// <returns>Whether the file still has that length and write time; inaccessible files are not published.</returns>
    private static bool IsSameProbeFile(string path, long length, DateTime modified)
    {
        try
        {
            var current = new FileInfo(path);
            return current.Length == length && current.LastWriteTimeUtc == modified;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Invalidates queued metadata, drains native work and explicitly retries failed input cleanup.</summary>
    /// <param name="shutdown">Whether to close scheduler admission permanently.</param>
    /// <returns>Completion after current native probes and their ordered source prerequisites retire.</returns>
    /// <remarks>A first shutdown failure remains observable once; later attempts freshly drain rejected-input cleanup
    /// before retrying current ownership, without replaying the scheduler's historical result.</remarks>
    private async Task DrainBackgroundProbeAsync(bool shutdown)
    {
        List<Exception> failures = [];
        try
        {
            if (shutdown && !_probeShutdownObserved)
            {
                await _probeJobs.DisposeAsync();
            }
            else
            {
                // Fresh drainage includes rejected-input cleanup admitted after the original shutdown snapshot.
                await _probeJobs.CancelAndDrainAsync();
            }
        }
        catch (Exception error) { failures.Add(error); }
        finally
        {
            if (shutdown)
            {
                _probeShutdownObserved = true;
            }
        }
        try { await _probeJobs.RetryRetainedInputCleanupAsync(); }
        catch (Exception error) { failures.Add(error); }
        if (failures.Count == 0 && _probeJobs.HasRetainedInputs)
        {
            failures.Add(new InvalidOperationException("Video metadata inputs still retain source cleanup."));
        }
        if (failures.Count != 0)
        {
            throw new AggregateException("Video metadata retirement failed.", failures);
        }
    }

    /// <summary>Shows loaded or empty browser content and retains the existing output and ffmpeg conversion gates.</summary>
    private void UpdateUiState()
    {
        var hasFiles = _items.Count > 0;
        var hasOutput = !string.IsNullOrWhiteSpace(VideoOutputFolder.Path);

        EmptyStatePanel.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;
        FileListCard.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        // A leased export can outlive its displayed source; keep its cancellation command reachable.
        var converting = _conversionController.IsRunning;
        ConvertButton.Visibility = converting ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = converting ? Visibility.Visible : Visibility.Collapsed;
        ConvertButton.IsEnabled = _sourceReady && hasFiles && hasOutput && _ffmpegAvailable
            && _conversionSnapshot?.CancellationToken.IsCancellationRequested != true && !converting;
    }

    /// <summary>Initializes a recycled list checkbox from its original entry without writing back presentation state.</summary>
    /// <param name="sender">The checkbox in the existing shared gallery's custom list template.</param>
    /// <param name="args">The native loaded notification.</param>
    private void VideoCheck_Loaded(object sender, RoutedEventArgs args)
    {
        if (!_disposed && sender is CheckBox check)
        {
            VideoGallery.InitializeExportCheck(check);
        }
    }

    /// <summary>Changes only an admitted current visual's export check independently of preview focus.</summary>
    /// <param name="sender">The activating list checkbox.</param>
    /// <param name="args">The native pointer, keyboard or automation activation.</param>
    private void VideoCheck_Click(object sender, RoutedEventArgs args)
    {
        if (!_disposed && _sourceReady && _conversionSnapshot?.CancellationToken.IsCancellationRequested != true
            && sender is CheckBox check)
        {
            VideoGallery.ApplyExportCheck(check);
        }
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

    /// <summary>Runs the shared batch operation over captured checked entries while retaining the matching Explore source.</summary>
    /// <param name="sender">The workflow's conversion button.</param>
    /// <param name="e">The native activation notification.</param>
    private async void ConvertButton_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || !_sourceReady || _conversionSnapshot?.CancellationToken.IsCancellationRequested == true
            || _conversionController.IsRunning)
        {
            return;
        }
        var status = PaneStatusServices;
        try
        {
            if (!VideoOutputFolder.TryCapturePath(out var outputDirectory) || outputDirectory is null)
            {
                return;
            }
            var actionTask = _conversionController.ConvertAsync(
                _items,
                outputDirectory,
                (DispatcherQueue, status),
                ConvertButton,
                CancelButton,
                (ConversionProgress, ConversionStatus),
                _conversionSnapshot);
            status = _conversionController.GetStatusForAction(actionTask) ?? status;
            await actionTask;
        }
        catch (Exception error)
        {
            ReportConversionFailure(status, error);
        }
        finally
        {
            if (!_disposed)
            {
                UpdateUiState();
            }
        }
    }

    /// <summary>Requests cancellation through the existing conversion controller.</summary>
    /// <param name="sender">The active operation's cancellation button.</param>
    /// <param name="e">The native activation notification.</param>
    private async void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }
        var status = _conversionController.CurrentActionStatus ?? PaneStatusServices;
        try
        {
            await _conversionController.CancelAsync();
        }
        catch (Exception error)
        {
            ReportConversionFailure(status, error);
        }
    }

    /// <summary>Observes faulted conversion and cancellation events without touching retired controls or deleting outputs.</summary>
    /// <param name="status">The immutable job or pre-admission pane scope captured before awaiting its worker.</param>
    /// <param name="error">The original processing, callback or source-release failure.</param>
    private void ReportConversionFailure(ScopedWindowWorkflowServices status, Exception error)
    {
        System.Diagnostics.Trace.TraceError("Video conversion failed: {0}", error);
        if (!_disposed)
        {
            status.SetStatusResource("Status.VideoConversionFailed", error.Message);
        }
    }

    /// <summary>Passes explicit browser focus to the existing video preparation and native playback pipeline.</summary>
    /// <param name="sender">The application adapter over the shared browser.</param>
    /// <param name="entry">The original loose-file or archive occurrence.</param>
    private async void OnBrowserPreviewRequested(object? sender, SfdFileEntry entry)
    {
        if (_disposed || !_sourceReady || !_items.Contains(entry)
            || _conversionSnapshot?.CancellationToken.IsCancellationRequested == true)
        {
            return;
        }
        await _previewController.ShowPreviewAsync(entry, _ffmpegAvailable, _conversionSnapshot);
    }

    /// <summary>Attaches the mounted window's existing language owner and restores this browser's layout.</summary>
    /// <param name="sender">The retained native video pane.</param>
    /// <param name="args">Its first loaded notification.</param>
    private async void OnBrowserLoaded(object sender, RoutedEventArgs args)
    {
        Loaded -= OnBrowserLoaded;
        var status = StatusServices;
        try
        {
            var localization = Slfx77.Multitool.WinUI.Localization.Localization.GetContext(this)
                ?? throw new InvalidOperationException("The video browser has no mounted localization owner.");
            VideoWorkspace.Initialize(localization, "Explore.Video", null, "Video");
            await _browser.InitializeAsync(localization);
        }
        catch (Exception exception) { ReportBrowserSettingsFailure(status, exception); }
    }

    /// <summary>Reports preference failures without undoing the user's browser layout.</summary>
    /// <param name="sender">The shared toolbar or initial browser binding.</param>
    /// <param name="exception">The recoverable preference or initialization failure.</param>
    private void OnBrowserSettingsFailed(object? sender, Exception exception)
    {
        ReportBrowserSettingsFailure(StatusServices, exception);
    }

    /// <summary>Reports preference failures through the immutable scope captured before initialization or an event.</summary>
    /// <param name="status">The originating workflow status authority, never rebound by async completion.</param>
    /// <param name="exception">The original recoverable preference failure.</param>
    private void ReportBrowserSettingsFailure(ScopedWindowWorkflowServices status, Exception exception)
    {
        System.Diagnostics.Trace.TraceError("Video browser preferences failed: {0}", exception);
        if (!_disposed)
        {
            status.SetStatusResource("VideoBrowser.SettingsError", exception.Message);
        }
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
        if (_disposed || !IsVideoActualSize || IsTransportPointer(e.OriginalSource as DependencyObject))
        {
            return;
        }

        _panGesture.Begin(VideoHost, VideoScroller, e);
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
        _panGesture.Move(e);
    }

    /// <summary>Ends captured panning on release, cancellation or capture loss.</summary>
    /// <param name="sender">The video surface's input host.</param>
    /// <param name="e">The native gesture termination notification.</param>
    private void VideoHost_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _panGesture.End();
    }

    /// <summary>Initiates final cleanup on actual unloading; navigation retains this pane and stops playback through Shared.</summary>
    /// <param name="sender">The retained video pane.</param>
    /// <param name="e">The native unload notification.</param>
    private void VideoConverterTab_Unloaded(object sender, RoutedEventArgs e)
    {
        Dispose();
    }
}
