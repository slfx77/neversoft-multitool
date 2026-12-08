using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Dispatching;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Concurrency;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Playback;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.WinUI.Playback;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Workflows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Settings;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool;

public sealed partial class AudioConverterTab : UserControl, IDisposable, IAsyncDisposable
{
    // .nds/.gob: the DS carts' sound effects ship as Nitro .swav waves inside the
    // GOB container, which is reachable only through the cart or its .gfc pair.
    private static readonly string[] ArchiveExtensions =
    [
        ".ps2", ".pak", ".wad", ".pre", ".prx", ".pkr", ".nds", ".gob", ".jar", ".raw", ".dz", ".dat", ".0",
        ".z64", ".gba", ".gbc", ".zip", ".ngc", ".hdp", ..HandheldAudioFormatSupport.Extensions
    ];

    private readonly Dictionary<AudioFileEntry, Task<bool>> _childLoads = [];

    private readonly AudioConverterTabConversionController _conversionController = new();
    private readonly AudioBrowserPresentation _browser;
    private readonly HashSet<Task> _browserActions = [];
    private ScopedWindowWorkflowServices? _status;
    private ScopedWindowWorkflowServices? _paneStatus;
    private IExploreSourceActions? _sourceActions;
    private readonly List<AudioFileEntry> _parentFiles = [];
    /// <summary>Captured display values for current-source N64 rows; language changes never reload a catalog.</summary>
    private readonly Dictionary<AudioFileEntry, (int Playable, int Unavailable, bool HasPinnedCueMap, string? CueMapReason)>
        _n64PreviewInfo = [];
    private readonly Dictionary<AudioPreviewCacheKey, string> _previewCache = [];


    // Temp file cache
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "NeversoftMultitool", "AudioPreview", Guid.NewGuid().ToString("N"));
    private bool _disposed;
    private int _expandRequestVersion;
    private string _inputDir = "";
    private readonly NativeMediaSession _media;
    private readonly MediaWaveformCacheOptions? _waveformCache = MediaWaveformCacheOptions.ForApplication("NeversoftMultitool");
    private DecodedMediaProviderChain? _mediaDecoders;
    private readonly List<IAsyncDisposable> _retiredPreviewOwners = [];
    private Task _playbackRetirement = Task.CompletedTask;
    private bool _mediaDisposed;
    private bool _outputManuallySet;
    private bool _settingDefaultOutput;
    private DebouncedAction? _persistVolume;
    private readonly LatestOnlyJob _previewJobs = new(maximumConcurrency: 1);
    private CancellationToken _previewToken = new(canceled: true);
    private long _previewGeneration;
    private bool _previewShutdownObserved;
    private CancellationTokenSource? _scanCts;
    private ExploreSourceLifetime? _source;
    private readonly RetainedAsyncDisposal _retiredSources = new();
    private readonly List<ExploreSourceLifetime> _pendingSourceRetirements = [];
    private Task _scanTask = Task.CompletedTask;
    private Task _metadataTask = Task.CompletedTask;
    private Task? _resetTask;
    private Task? _disposeTask;
    private bool _sourceReady;
    private bool _playerDisposed;
    private bool _layoutDisposalAttempted;
    private Exception? _layoutDisposalFailure;

    public AudioConverterTab()
    {
        InitializeComponent();
        AudioOutputFolder.PathChanged += OutputPathChanged;
        AudioOutputFolder.BrowseRequested += OutputBrowseRequested;
        _media = new NativeMediaSession(AudioPlayer);
        _media.Failed += OnPlaybackFailed;
        _browser = new AudioBrowserPresentation(AudioGallery, BrowserToolbar, ThumbnailCacheActions,
            FilesTableHost, ReportBrowserFailure);
        _browser.PreviewRequested += OnBrowserPreviewRequested;
        _browser.ExpansionRequested += OnBrowserExpansionRequested;
        _browser.ChecksChanged += OnBrowserChecksChanged;
        Unloaded += AudioConverterTab_Unloaded;

        AudioPlayer.Volume = UserSettings.PlayerVolume;
        _persistVolume = new DebouncedAction(DispatcherQueue, TimeSpan.FromMilliseconds(400),
            () =>
            {
                if (!_disposed)
                {
                    UserSettings.PlayerVolume = AudioPlayer.Volume;
                }
            });
        AudioPlayer.VolumeChanged += OnPlaybackVolumeChanged;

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
            Slfx77.Multitool.WinUI.Localization.Localization.SetContext(this, status.Localization);
            AudioOutputFolder.Initialize(status.Localization, "Audio.Output");
            _paneStatus = status.WithStatusAuthority(() => !_disposed, CancellationToken.None);
        }
        _status = status;
    }

    /// <summary>Hosts the window's retained dependency options beside audio conversion without replacing playback or jobs.</summary>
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
            throw new InvalidOperationException("The audio pane cannot replace its retained dependency options.");
        }
        WorkflowDependenciesHost.Content ??= content;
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
            throw new InvalidOperationException("The audio pane cannot change its window source owner.");
        }
        _sourceActions = sourceActions;
    }

    /// <summary>Gets the current borrowed scope solely for capturing a new synchronous request.</summary>
    /// <exception cref="InvalidOperationException">The window has not admitted this pane's status services.</exception>
    private ScopedWindowWorkflowServices StatusServices => _status
        ?? throw new InvalidOperationException("The audio pane requires its admitted workflow status services.");

    /// <summary>Gets the initial borrowed pane scope for jobs that retain their own admitted input lifetime.</summary>
    /// <exception cref="InvalidOperationException">The window has not admitted this pane's status services.</exception>
    private ScopedWindowWorkflowServices PaneStatusServices => _paneStatus
        ?? throw new InvalidOperationException("The audio pane requires its admitted workflow status services.");

    /// <summary>Uses the window's registered fallback decoders after Windows explicitly declines the source codec.</summary>
    /// <param name="decoders">Optional FFmpeg followed by application-provided codecs.</param>
    internal void ConfigureMediaDecoders(DecodedMediaProviderChain decoders)
    {
        ArgumentNullException.ThrowIfNull(decoders);
        _mediaDecoders = decoders;
    }

    /// <summary>Borrows the existing application cache while scoped services retain failure-display authority.</summary>
    /// <param name="cache">The existing per-application bounded cache.</param>
    internal void ConfigureThumbnailCache(ApplicationThumbnailCache cache)
    {
        _browser.Configure(cache, _mediaDecoders ?? throw new InvalidOperationException("Configure audio decoders first."));
    }

    /// <summary>Shares the window's live display owner with retained Audio layout, export and browser presentation.</summary>
    /// <param name="localization">The existing window localization controller.</param>
    /// <returns>The Shared toolbar initialization task.</returns>
    internal Task InitializeBrowserAsync(LocalizationController localization)
    {
        AudioWorkspace.Initialize(localization, "UI.Files", null, "Audio");
        _conversionController.Initialize(localization, ConversionProgress, ConversionStatus, CancelButton);
        return _browser.InitializeAsync(localization);
    }

    /// <summary>Reports presentation failures without importing application singletons into the shared-control adapter.</summary>
    /// <param name="error">The original settings, artwork or native-event failure.</param>
    private void ReportBrowserFailure(Exception error)
    {
        Trace.TraceError("Audio browser failed: {0}", error);
        if (!_disposed)
        {
            StatusServices.SetStatusResource("AudioBrowser.Failed", error.Message);
        }
    }

    /// <summary>Stops obsolete work before retiring its original archive and decoder resources.</summary>
    /// <returns>The retained retirement task, shared by overlapping source changes.</returns>
    internal Task ResetExploreAsync()
    {
        if (_resetTask is { IsCompleted: false })
        {
            return _resetTask;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _resetTask = completion.Task;
        _ = CompleteResetAsync(completion);
        return completion.Task;
    }

    /// <summary>Publishes the original reset outcome on the marker installed before any cleanup or native callback.</summary>
    /// <param name="completion">The completion already retained by overlapping or reentrant source changes.</param>
    /// <returns>Completion after the existing reset and its independent cleanup attempts settle.</returns>
    private async Task CompleteResetAsync(TaskCompletionSource completion)
    {
        try
        {
            await ResetSourceAsync();
            completion.TrySetResult();
        }
        catch (OperationCanceledException error) { completion.TrySetCanceled(error.CancellationToken); }
        catch (Exception error) { completion.TrySetException(error); }
    }

    /// <summary>Closes admission, cancels the current conversion policy, and drains all readers before release.</summary>
    /// <returns>Completion after source retirement; failed cleanup handles remain available for retry.</returns>
    private async Task ResetSourceAsync()
    {
        var cancellation = _scanCts;
        _scanCts = null;
        var source = _source;
        _source = null;
        _sourceReady = false;
        _expandRequestVersion++;
        if (source is not null)
        {
            _pendingSourceRetirements.Add(source);
        }
        List<Exception> failures = [];
        var browserDrain = _browser.ClearAsync();
        try { ClearPreview(); }
        catch (Exception error) { failures.Add(error); }
        _parentFiles.Clear();
        _n64PreviewInfo.Clear();
        UpdateUiState();
        var conversionDrain = _conversionController.CancelAndDrainAsync();
        try { _conversionController.ClearPresentation(); }
        catch (Exception error) { failures.Add(error); }
        try
        {
            if (cancellation is not null)
            {
                await cancellation.CancelAsync();
            }
        }
        catch (Exception error) { failures.Add(error); }
        try
        {
            await Task.WhenAll(_scanTask, _metadataTask, DrainPreviewJobsAsync(shutdown: false), _playbackRetirement, conversionDrain,
                browserDrain, Task.WhenAll(_browserActions.ToArray()), Task.WhenAll(_childLoads.Values));
        }
        catch (Exception error) { failures.Add(error); }
        finally
        {
            cancellation?.Dispose();
            _scanTask = _metadataTask = Task.CompletedTask;
            _childLoads.Clear();
            _previewCache.Clear();
        }
        // A canceled factory can publish a failed retirement handle after the first clear began.
        // Drain again after the complete preview task before releasing files or original source leases.
        if (!_mediaDisposed)
        {
            try { await _media.ClearAsync(); }
            catch (Exception error) { failures.Add(error); }
        }
        foreach (var retired in _retiredPreviewOwners.ToArray())
        {
            try
            {
                await retired.DisposeAsync();
                _retiredPreviewOwners.Remove(retired);
            }
            catch (Exception error) { failures.Add(error); }
        }
        // The scan can transfer a queued root behind a failed child while this reset drains it.
        // Register only the remaining roots after every scan/preview reader has settled.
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
        // Initial handles are all registered before retry callbacks; fresh failures wait for a later reset.
        try { await _retiredSources.RetryFailedAsync(); }
        catch (Exception error) { failures.Add(error); }
        foreach (var attempt in firstAttempts)
        {
            if (attempt is null)
            {
                continue;
            }
            try { await attempt.DisposeAsync(); }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count == 0 && !_retiredSources.HasPending && _pendingSourceRetirements.Count == 0
            && Directory.Exists(_tempDir))
        {
            // All readers, native requests and waveform cursors have drained. This pane's obsolete
            // auditions no longer need to occupy disk space until the application closes.
            try { Directory.Delete(_tempDir, true); }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Audio source retirement failed.", failures);
        }
    }

    /// <summary>Starts observed shutdown for native unload events and legacy synchronous callers.</summary>
    public void Dispose() => _ = ObserveDisposalAsync();

    /// <summary>Retains asynchronous shutdown and permits retry of failed resource cleanup.</summary>
    /// <returns>The complete shutdown task, including scan, preview and conversion retirement.</returns>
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

    /// <summary>Reports asynchronous cleanup failures from synchronous native events.</summary>
    /// <returns>Completion after shutdown has been observed.</returns>
    private async Task ObserveDisposalAsync()
    {
        try { await DisposeAsync(); }
        catch (Exception error) { Trace.TraceError("Audio browser shutdown failed: {0}", error); }
    }

    /// <summary>Stops every owner before completing the marker already published to reentrant callers.</summary>
    /// <param name="completion">The retained shutdown completion marker.</param>
    /// <returns>Completion after all independent cleanup attempts have settled.</returns>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        try
        {
            _disposed = true;
            AudioOutputFolder.PathChanged -= OutputPathChanged;
            AudioOutputFolder.BrowseRequested -= OutputBrowseRequested;
            _browser.PreviewRequested -= OnBrowserPreviewRequested;
            _browser.ExpansionRequested -= OnBrowserExpansionRequested;
            _browser.ChecksChanged -= OnBrowserChecksChanged;
            Unloaded -= AudioConverterTab_Unloaded;
            AudioPlayer.VolumeChanged -= OnPlaybackVolumeChanged;
            _media.Failed -= OnPlaybackFailed;
            List<Exception> failures = [];
            try { await ResetExploreAsync(); }
            catch (Exception error) { failures.Add(error); }
            try { await DrainPreviewJobsAsync(shutdown: true); }
            catch (Exception error) { failures.Add(error); }
            try { await _browser.DisposeAsync(); }
            catch (Exception error) { failures.Add(error); }
            // Shared closes layout admission before fallible cleanup; preserve its first failure on retries.
            if (!_layoutDisposalAttempted)
            {
                _layoutDisposalAttempted = true;
                try { AudioWorkspace.Dispose(); }
                catch (Exception error) { _layoutDisposalFailure = error; }
            }
            if (_layoutDisposalFailure is { } layoutFailure)
            {
                failures.Add(layoutFailure);
            }
            try { await _conversionController.DisposeAsync(); }
            catch (Exception error) { failures.Add(error); }
            if (!_mediaDisposed)
            {
                try
                {
                    await _media.DisposeAsync();
                    _mediaDisposed = true;
                }
                catch (Exception error) { failures.Add(error); }
            }
            if (_mediaDisposed && !_playerDisposed)
            {
                try
                {
                    AudioPlayer.Dispose();
                    _playerDisposed = true;
                }
                catch (Exception error) { failures.Add(error); }
            }
            try
            {
                // This generated directory belongs only to this pane; never remove another instance's previews.
                if (_mediaDisposed && _playerDisposed && _retiredPreviewOwners.Count == 0
                    && !_retiredSources.HasPending && _pendingSourceRetirements.Count == 0 && Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, true);
                }
            }
            catch (Exception error) { failures.Add(error); }
            if (failures.Count > 0)
            {
                throw new AggregateException("Audio browser shutdown failed.", failures);
            }
            completion.TrySetResult();
        }
        catch (Exception error) { completion.TrySetException(error); }
    }

    /// <summary>Tests whether asynchronous work still belongs to the presented source generation.</summary>
    /// <param name="source">The initiating source owner.</param>
    /// <returns>True while its presentation remains current and uncanceled.</returns>
    private bool IsCurrent(ExploreSourceLifetime source) =>
        !_disposed && ReferenceEquals(_source, source) && !source.Snapshot.CancellationToken.IsCancellationRequested;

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

    /// <summary>Requires the window-owned snapshot rather than reopening a path-only source.</summary>
    /// <param name="path">The selected folder.</param>
    /// <returns>The source-aware load task.</returns>
    internal Task LoadExploreFolderAsync(string path) => LoadExploreFolderAsync(path, null);

    /// <summary>Scans a folder through its exact retained source generation.</summary>
    /// <param name="path">The selected folder.</param>
    /// <param name="snapshot">The window-owned source snapshot.</param>
    /// <returns>Completion after publication or cancellation.</returns>
    internal Task LoadExploreFolderAsync(string path, BrowserSnapshot? snapshot) => LoadSourceAsync(path, snapshot, false);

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
            var path = await status.PickFileAsync(ArchiveExtensions);
            return _disposed || path is null ? null : new ExploreSourceRequest(path, true);
        });
    }

    /// <summary>Requires the window-owned snapshot rather than reopening a path-only source.</summary>
    /// <param name="path">The selected archive or complete ROM.</param>
    /// <returns>The source-aware load task.</returns>
    internal Task LoadExploreArchiveAsync(string path) => LoadExploreArchiveAsync(path, null);

    /// <summary>Scans an archive while retaining its original entry table and nested resources.</summary>
    /// <param name="path">The selected archive or complete ROM.</param>
    /// <param name="snapshot">The window-owned source snapshot.</param>
    /// <returns>Completion after publication or cancellation.</returns>
    internal Task LoadExploreArchiveAsync(string path, BrowserSnapshot? snapshot) => LoadSourceAsync(path, snapshot, true);

    /// <summary>Retires the previous source before admitting readers of the replacement.</summary>
    /// <param name="path">The physical source selected by Explore.</param>
    /// <param name="snapshot">The exact generation to retain.</param>
    /// <param name="archive">Whether the path represents an archive or ROM.</param>
    /// <returns>The tracked scan and publication task.</returns>
    private async Task LoadSourceAsync(string path, BrowserSnapshot? snapshot, bool archive)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var status = StatusServices;
        await ResetExploreAsync();
        if (_disposed || snapshot.CancellationToken.IsCancellationRequested)
        {
            return;
        }
        _inputDir = archive ? Path.GetDirectoryName(path) ?? "" : path;
        InputPathText.Text = path;
        if (_inputDir.Length > 0)
        {
            DefaultOutputToInput(_inputDir);
        }
        var source = new ExploreSourceLifetime(snapshot);
        _source = source;
        _scanCts = CancellationTokenSource.CreateLinkedTokenSource(snapshot.CancellationToken);
        _scanTask = RunAudioScanAsync(path, archive, source, status, (_scanCts?.Token ?? new CancellationToken(true)));
        await _scanTask;
    }

    /// <summary>Runs format discovery off-thread and publishes only a still-current retained result.</summary>
    /// <param name="path">The source path.</param>
    /// <param name="archive">Selects archive or loose-folder discovery.</param>
    /// <param name="source">The scan's owning source.</param>
    /// <param name="status">The immutable status scope captured before this scan's source reset.</param>
    /// <param name="token">Cancels scanning, pending dialogs and publication.</param>
    /// <returns>Completion after accepted publication or complete failed-scan cleanup.</returns>
    private async Task RunAudioScanAsync(string path, bool archive, ExploreSourceLifetime source,
        ScopedWindowWorkflowServices status, CancellationToken token)
    {
        var published = false;
        MediaInputOwner? failedInputs = null;
        try
        {
            source.ValidateScanSource(path, !archive);
            var scan = await Task.Run(() => archive ? ScanArchive(path, source, token) : ScanFolder(path, source, token), token);
            if (!IsCurrent(source) || token.IsCancellationRequested)
            {
                return;
            }
            if (scan.Unsupported.Count > 0 &&
                !await ScanSummaryDialog.ShowIfNeeded(XamlRoot, scan.Entries.Count, scan.Unsupported, token))
            {
                return;
            }
            if (!IsCurrent(source) || token.IsCancellationRequested)
            {
                return;
            }
            source.CompleteScan();
            await _browser.ReplaceItemsAsync(scan.Entries, source);
            if (!IsCurrent(source) || token.IsCancellationRequested)
            {
                return;
            }
            _sourceReady = true;
            foreach (var entry in scan.Entries)
            {
                _parentFiles.Add(entry);
            }
            published = true;
            status.SetStatus(FormatAudioScanStatus(archive ? Path.GetFileName(path) : null, scan));
            UpdateUiState();
            StartAudioMetadataProbe();
        }
        catch (OperationCanceledException error) when (token.IsCancellationRequested)
        {
            if (AudioSourceInput.GetRetirement(error) is { } retirement)
            {
                failedInputs = new MediaInputOwner(retirement, source);
                _pendingSourceRetirements.Remove(source);
                await RetainFailedAudioProbeAsync(error, failedInputs);
            }
            // Source or selection replacement cancels obsolete work without publishing an error.
        }
        catch (Exception error)
        {
            if (AudioSourceInput.GetRetirement(error) is { } retirement)
            {
                failedInputs = new MediaInputOwner(retirement, source);
                _pendingSourceRetirements.Remove(source);
                await RetainFailedAudioProbeAsync(error, failedInputs);
            }
            Trace.TraceError("Audio scan failed: {0}", error);
            if (IsCurrent(source))
            {
                status.SetStatusResource("Status.AudioScanFailed", error.Message);
            }
        }
        finally
        {
            // Reset can already have nulled _source and queued this lifetime while its scan was draining.
            if (failedInputs is not null)
            {
                _pendingSourceRetirements.Remove(source);
            }
            if (!published && ReferenceEquals(_source, source))
            {
                _source = null;
                _sourceReady = false;
                if (failedInputs is null)
                {
                    _pendingSourceRetirements.Add(source);
                }
                try { await _browser.ClearAsync(); }
                catch (Exception error) { Trace.TraceError("Audio artwork scan cleanup failed: {0}", error); }
                if (failedInputs is null && _resetTask is not { IsCompleted: false })
                {
                    try
                    {
                        // An overlapping reset owns the drain; otherwise retire only this unpublished root.
                        var retirement = _retiredSources.Own(source)!;
                        _pendingSourceRetirements.Remove(source);
                        await retirement.DisposeAsync();
                    }
                    catch (Exception error) { Trace.TraceError("Audio scan cleanup failed: {0}", error); }
                }
                UpdateUiState();
            }
        }
    }

    /// <summary>Finds loose audio while retaining complete ROMs and same-directory cue ownership.</summary>
    /// <param name="path">The original folder.</param>
    /// <param name="source">The lifetime receiving lazy audio sessions.</param>
    /// <param name="token">Cancels scanning and probing.</param>
    /// <returns>Ordered audio rows and unsupported-file diagnostics.</returns>
    private static AudioScanResult ScanFolder(string path, ExploreSourceLifetime source, CancellationToken token)
    {
        Dictionary<string, LatePlatformAudioProbeResult?> latePlatformMetadata = new(StringComparer.Ordinal);
        var (files, cartridges, nintendoBanks, wiiStreamWads) = AudioConverterTabOperations.FindAudioFiles(path, latePlatformMetadata, token);
        List<ScanSummaryDialog.UnsupportedFile> unsupported = [];
        List<string> supported = [];
        Dictionary<string, StandardAudioFormatSupport.ProbeResult?> standardMetadata = new(StringComparer.Ordinal);
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (!AudioConverterTabOperations.IsN64RomCandidate(file) && !AudioConverterTabOperations.IsSfxCueSheet(file)
                && !GbcThps3WaveAudition.HasCartridgeExtension(file)
                && !latePlatformMetadata.ContainsKey(file))
            {
                StandardAudioFormatSupport.ProbeResult? metadata = null;
                var extension = Path.GetExtension(file);
                var isWave = extension.Equals(".wav", StringComparison.OrdinalIgnoreCase);
                var isWindowsMedia = extension.Equals(".wma", StringComparison.OrdinalIgnoreCase);
                FormatProbe.FormatProbeResult probe;
                if (isWave)
                {
                    probe = FormatProbeAudio.ProbeStandardWaveSource(new FileSystemAssetSource(file), out metadata, token);
                }
                else if (isWindowsMedia)
                {
                    probe = FormatProbeAudio.ProbeWindowsMediaAudioSource(new FileSystemAssetSource(file), out metadata, token);
                }
                else if (extension.Equals(".swav", StringComparison.OrdinalIgnoreCase)
                         || extension.Equals(".strm", StringComparison.OrdinalIgnoreCase)
                         || extension.Equals(".hwas", StringComparison.OrdinalIgnoreCase))
                {
                    probe = FormatProbeAudio.ProbeNintendoDsSource(new FileSystemAssetSource(file), token);
                }
                else
                {
                    probe = FormatProbe.ProbeAudio(file);
                }
                if (probe.Support == FormatProbe.FormatSupport.Unsupported)
                {
                    unsupported.Add(new ScanSummaryDialog.UnsupportedFile(Path.GetFileName(file), probe.UnsupportedReason ?? "Unknown format"));
                    continue;
                }
                if (isWave || isWindowsMedia)
                {
                    standardMetadata.Add(file, metadata);
                }
            }
            supported.Add(file);
        }
        var loose = BuildAudioScan(supported.Select(file =>
        {
            var relative = MakeRelativePath(file, path);
            var prepared = standardMetadata.TryGetValue(file, out var metadata);
            latePlatformMetadata.TryGetValue(file, out var lateMetadata);
            return new AudioScanAsset(relative, Path.GetFileName(file), relative, new FileInfo(file).Length, new FileSystemAssetSource(file))
            {
                StandardMetadataPrepared = prepared,
                StandardDurationSeconds = metadata?.DurationSeconds,
                LatePlatformMetadata = lateMetadata
            };
        }), source, token) with { Unsupported = unsupported };
        if (cartridges.Count == 0 && nintendoBanks.Count == 0 && wiiStreamWads.Count == 0)
        {
            return loose;
        }

        // Pair each source's cue sheets with its own banks before combining the folder's rows.
        List<AudioScanResult> scans = [loose];
        foreach (var wadPath in wiiStreamWads)
        {
            token.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(path, wadPath);
            var scan = new AudioScanResult([], 0, 0, 0) { Unsupported = unsupported };
            scans.Add(AddProvingGroundWiiWadRows(scan, wadPath, Path.GetDirectoryName(relative), relative, source, token));
        }
        foreach (var bankPath in nintendoBanks)
        {
            token.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(path, bankPath);
            try
            {
                scans.Add(new AudioScanResult(NintendoSfxAudioRows.Read(bankPath, relative, source, token), 0, 0, 0));
            }
            catch (Exception error) when ((error is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
                                          && AudioSourceInput.GetRetirement(error) is null)
            {
                token.ThrowIfCancellationRequested();
                unsupported.Add(new ScanSummaryDialog.UnsupportedFile(relative, error.Message));
            }
        }
        foreach (var cartridgePath in cartridges)
        {
            token.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(path, cartridgePath);
            try
            {
                if (source.OpenFolderArchive(cartridgePath, token, ".nds", ArchiveAssetType.Nds) is { } cartridge)
                {
                    var scan = ScanArchive(cartridgePath, source, token, cartridge, Path.GetDirectoryName(relative));
                    scans.Add(scan);
                    unsupported.AddRange(scan.Unsupported);
                }
            }
            catch (Exception error) when ((error is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException)
                                          && AudioSourceInput.GetRetirement(error) is null)
            {
                token.ThrowIfCancellationRequested();
                unsupported.Add(new ScanSummaryDialog.UnsupportedFile(relative, error.Message));
            }
        }
        return new AudioScanResult(scans.SelectMany(static scan => scan.Entries)
                .OrderBy(static entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static entry => entry.RelativePath, StringComparer.Ordinal).ToList(),
            scans.Sum(static scan => scan.ExactStemCueSheets),
            scans.Sum(static scan => scan.AliasCueSheets),
            scans.Sum(static scan => scan.OmittedCueSheets)) { Unsupported = unsupported };
    }

    /// <summary>Walks original archive occurrences without opening a second root; ROMs keep their complete context.</summary>
    /// <param name="path">The original physical container.</param>
    /// <param name="sourceOwner">The lifetime receiving nested archives and decoder sessions.</param>
    /// <param name="token">Cancels discovery while retaining already opened resources for cleanup.</param>
    /// <param name="folderCartridge">The cartridge already retained by a folder scan.</param>
    /// <param name="folderParent">The cartridge's parent directory relative to that folder.</param>
    /// <returns>The format-aware catalog.</returns>
    private static AudioScanResult ScanArchive(string path, ExploreSourceLifetime sourceOwner, CancellationToken token,
        ArchiveAssetBackend? folderCartridge = null, string? folderParent = null)
    {
        var pathExtension = Path.GetExtension(path);
        if (ProvingGroundWiiStreamBank.HasIndexName(path))
        {
            return new AudioScanResult(ProvingGroundWiiAudioRows.ReadIndex(path, folderParent, sourceOwner, token), 0, 0, 0);
        }
        if (folderCartridge is null && HandheldAudioFormatSupport.DetectFormat(pathExtension) is { } handheldFormat)
        {
            return ScanLooseHandheld(path, handheldFormat, sourceOwner, token);
        }

        if (NintendoSfxBank.HasBankName(path))
        {
            return new AudioScanResult(NintendoSfxAudioRows.Read(path, Path.GetFileName(path), sourceOwner, token), 0, 0, 0);
        }
        if (AudioConverterTabOperations.IsN64RomCandidate(path) || GbcThps3WaveAudition.HasCartridgeExtension(path) ||
            (pathExtension.Equals(".gba", StringComparison.OrdinalIgnoreCase) &&
             AudioConverterTabOperations.IsAudioFile(path, null, token)))
        {
            return BuildLooseAudioScan(new FileSystemAssetSource(path), sourceOwner, token);
        }
        var backend = folderCartridge ?? sourceOwner.BorrowArchive(includeCut: false,
            includeZip: pathExtension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            ?? throw new NotSupportedException("Unsupported audio archive.");
        var assets = new List<AudioScanAsset>();

        // Breadth-first over nested archives, like the Texture tab: a DS cart's
        // waves are not in the cart's own file table but inside the .gob it
        // carries, so walking only the top level lists nothing at all.
        var pending = new Queue<ArchiveAssetBackend>();
        pending.Enqueue(backend);
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();

            var current = pending.Dequeue();
            foreach (var archiveEntry in current.Entries)
            {
                token.ThrowIfCancellationRequested();

                var source = new ArchiveAssetSource(current, archiveEntry);
                var extension = Path.GetExtension(archiveEntry.Name);
                var isDee = extension.Equals(".dee", StringComparison.OrdinalIgnoreCase);
                var isSmo = extension.Equals(".smo", StringComparison.OrdinalIgnoreCase);
                var isPmf = extension.Equals(".pmf", StringComparison.OrdinalIgnoreCase);
                var isLatePlatform = LatePlatformAudio.HasSupportedFileName(archiveEntry.Name);
                var needsContentProbe = isDee || isSmo
                                        || isPmf
                                        || MobileAudioFormatSupport.NeedsContentProbe(archiveEntry.Name)
                                        || isLatePlatform;
                var isNamedAudio = false;
                double? admittedDuration = null;
                var metadataPrepared = false;
                LatePlatformAudioProbeResult? admittedLateMetadata = null;
                string? streamedMobileFormat = null;
                MobileAudioFormatSupport.Info? admittedMobileMetadata = null;
                try
                {
                    // Retain strict Bink metadata from the original occurrence without a complete payload read.
                    if (GbcThps3WaveAudition.HasCartridgeExtension(archiveEntry.Name))
                    {
                        isNamedAudio = archiveEntry.Size == GbcThps3AudioCatalog.SupportedRomBytes;
                    }
                    else if (isDee)
                    {
                        var metadata = Thps4PcDeeAudio.ProbeSource(source, token);
                        isNamedAudio = metadata != null;
                        admittedDuration = metadata?.DurationSeconds;
                    }
                    else if (isSmo)
                    {
                        var metadata = Thps4PcSmoAudio.ProbeSource(source, token);
                        isNamedAudio = metadata != null;
                        admittedDuration = metadata?.DurationSeconds;
                    }
                    else if (isPmf)
                    {
                        var metadata = PsmfAudioExtractor.ProbeSource(source, token);
                        isNamedAudio = metadata?.HasAudio == true;
                        admittedDuration = metadata?.DurationSeconds;
                        metadataPrepared = true;
                    }
                    else if (isLatePlatform)
                    {
                        admittedLateMetadata = LatePlatformAudio.ProbeSource(source, token);
                        isNamedAudio = admittedLateMetadata != null;
                        admittedDuration = admittedLateMetadata?.DurationSeconds;
                        metadataPrepared = true;
                    }
                    else
                    {
                        var probeData = needsContentProbe
                            ? MobileAudioFormatSupport.ReadContentProbeData(source, out _, out admittedMobileMetadata, token)
                            : null;
                        streamedMobileFormat = admittedMobileMetadata?.Format;
                        if (streamedMobileFormat is null && probeData is not null && probeData.AsSpan().StartsWith("#!AMR"u8))
                        {
                            streamedMobileFormat = "AMR";
                        }
                        else if (streamedMobileFormat is null && probeData is not null && probeData.AsSpan().StartsWith("OggS"u8))
                        {
                            streamedMobileFormat = "OGG";
                        }
                        if (streamedMobileFormat is not null)
                        {
                            admittedDuration = admittedMobileMetadata?.DurationSeconds;
                            metadataPrepared = true;
                        }
                        if (extension.Equals(".dat", StringComparison.OrdinalIgnoreCase) && streamedMobileFormat is not null)
                        {
                            isNamedAudio = admittedMobileMetadata is not null;
                        }
                        else if (extension.Equals(".dat", StringComparison.OrdinalIgnoreCase)
                            && probeData is not null && KvagAudio.HasMagic(probeData))
                        {
                            // Preserve mobile DAT's complete-extent gate without materializing its encoded payload.
                            var metadata = KvagAudio.ProbeSource(source, token);
                            isNamedAudio = metadata is not null && metadata.EncodedBytes + 14L <= 64 * 1024 * 1024;
                        }
                        else
                        {
                            isNamedAudio = AudioConverterTabOperations.IsAudioFile(archiveEntry.Name, probeData, token);
                        }
                    }
                }
                catch (Exception error) when (needsContentProbe && error is not OperationCanceledException
                                             && AudioSourceInput.GetRetirement(error) is null)
                {
                    // One unreadable strict candidate cannot abort the scan.
                }

                var isHeaderlessAudio = false;
                WiiDspAudioProbeResult? admittedDspMetadata = null;
                if (!isNamedAudio && string.IsNullOrEmpty(Path.GetExtension(archiveEntry.Name)))
                {
                    try
                    {
                        admittedDspMetadata = WiiDspAudio.ProbeSource(source, token);
                        isHeaderlessAudio = admittedDspMetadata is not null;
                    }
                    catch (Exception error) when (error is not OperationCanceledException
                                                  && AudioSourceInput.GetRetirement(error) is null)
                    {
                        token.ThrowIfCancellationRequested();
                        // Ordinary unreadable entries do not abort discovery. Failed cursor retirement
                        // and cancellation must reach the scan owner before its source lease retires.
                    }
                }

                if (isNamedAudio || isHeaderlessAudio)
                {
                    var entryPath = archiveEntry.FullName;
                    var relativePath = $"{current.DisplayPath}::{entryPath}";
                    assets.Add(new AudioScanAsset(
                        entryPath,
                        EntryLeaf(entryPath),
                        string.IsNullOrEmpty(folderParent) ? relativePath : Path.Combine(folderParent, relativePath),
                        archiveEntry.Size,
                        source)
                    {
                        StandardMetadataPrepared = metadataPrepared,
                        StandardDurationSeconds = admittedDuration,
                        LatePlatformMetadata = admittedLateMetadata,
                        StreamedMobileFormat = streamedMobileFormat,
                        MobileMetadata = admittedMobileMetadata,
                        DspMetadata = admittedDspMetadata
                    });
                    continue;
                }

                if (!ArchiveTypeDetector.CanNest(archiveEntry.Name))
                {
                    continue;
                }

                var nested = sourceOwner.OpenNested(current, archiveEntry, token);
                if (nested != null)
                {
                    pending.Enqueue(nested);
                }
            }
        }

        var scan = BuildAudioScan(assets, sourceOwner, token);
        return ProvingGroundWiiAudioRows.HasWadName(path)
            ? AddProvingGroundWiiWadRows(scan, path, folderParent, Path.GetFileName(path), sourceOwner, token)
            : scan;
    }

    private static AudioScanResult AddProvingGroundWiiWadRows(AudioScanResult scan, string wadPath,
        string? relativeFolder, string displayPath, ExploreSourceLifetime sourceOwner, CancellationToken token)
    {
        try
        {
            var rows = ProvingGroundWiiAudioRows.ReadWad(wadPath, relativeFolder, sourceOwner, token);
            return rows.Count == 0 ? scan : scan with { Entries = [.. scan.Entries, .. rows] };
        }
        catch (Exception error) when ((error is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
                                      && AudioSourceInput.GetRetirement(error) is null)
        {
            token.ThrowIfCancellationRequested();
            scan.Unsupported.Add(new ScanSummaryDialog.UnsupportedFile(displayPath, error.Message));
            return scan;
        }
    }

    private static AudioScanResult ScanLooseHandheld(string path, string format, ExploreSourceLifetime owner,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var source = new FileSystemAssetSource(path);
        var probe = format == "AT3"
            ? FormatProbe.ProbeAudio(path)
            : FormatProbeAudio.ProbeNintendoDsSource(source, token);
        token.ThrowIfCancellationRequested();
        if (probe.Support == FormatProbe.FormatSupport.Unsupported)
        {
            return new AudioScanResult([], 0, 0, 0)
            {
                Unsupported = [new ScanSummaryDialog.UnsupportedFile(source.EntryName, probe.UnsupportedReason ?? "Unknown format")]
            };
        }

        return BuildLooseAudioScan(source, owner, token);
    }

    private static AudioScanResult BuildLooseAudioScan(FileSystemAssetSource source, ExploreSourceLifetime owner,
        CancellationToken token)
    {
        var name = source.EntryName;
        return BuildAudioScan([new AudioScanAsset(name, name, name, new FileInfo(source.FileSystemPath).Length, source)],
            owner, token);
    }

    /// <summary>
    ///     Duration probes can walk or read an entire stream, so they run only
    ///     after the rows are visible. XA reuses one bounded metadata scan for
    ///     interleaved channel children and expandability as well.
    /// </summary>
    private void StartAudioMetadataProbe()
    {
        // A bank has no truthful aggregate timeline; its independent child durations resolve lazily.
        // Standard, AMR/MP3/OGG and late-platform admission resolved metadata even with an unknown duration; strict Bink resolves a positive duration.
        var entries = _parentFiles
            .Where(static parent =>
                !parent.StandardMetadataPrepared
                && !((parent.AudioFormat is "DEE" or "SMO") && parent.DurationSeconds is > 0)
                && parent.AudioFormat is not ("VAB" or "KAT" or "FSB3" or "THAW XMA" or "GAX" or "Zodiac SFX"
                    or "N64 ROM"))
            .ToList();
        if (entries.Count == 0)
        {
            return;
        }

        var token = _scanCts?.Token ?? new CancellationToken(true);
        var dispatcher = DispatcherQueue;
        if (_source is { } source)
        {
            _metadataTask = RunAudioMetadataProbeAsync(entries, source, dispatcher, token);
        }
    }

    /// <summary>Runs metadata off-thread while retaining one original source lease through failed cursor retirement.</summary>
    /// <param name="entries">The captured parent rows that still require metadata.</param>
    /// <param name="source">The completed source lifetime captured before scheduling.</param>
    /// <param name="dispatcher">Publishes only still-current rows on their owning UI thread.</param>
    /// <param name="token">Cancels obsolete inspection without invalidating retained retirement ownership.</param>
    /// <returns>Completion after worker drainage and lease retirement or publication to the existing retry store.</returns>
    /// <remarks>The outer continuation retains the UI context. A marked input failure precedes its captured
    /// lease in the same existing MediaInputOwner; reset can close source admission without releasing that lease early.</remarks>
    private async Task RunAudioMetadataProbeAsync(IReadOnlyList<AudioFileEntry> entries, ExploreSourceLifetime source,
        DispatcherQueue dispatcher, CancellationToken token)
    {
        MediaInputLease? sourceLease = null;
        try
        {
            sourceLease = source.AcquireLease();
            await Task.Run(async () =>
            {
                foreach (var entry in entries)
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    try
                    {
                        XaSourceMetadata? xaMetadata = null;
                        double? duration;
                        if (entry.AudioFormat == "WAV")
                        {
                            duration = (await StandardAudioFormatSupport.ProbeWaveAsync(entry.Source, token)
                                .ConfigureAwait(false))?.DurationSeconds;
                        }
                        else if (entry.AudioFormat == "WMA")
                        {
                            duration = (await StandardAudioFormatSupport.ProbeWindowsMediaAudioAsync(entry.Source, token)
                                .ConfigureAwait(false))?.DurationSeconds;
                        }
                        else if (entry.AudioFormat == "DEE")
                        {
                            duration = Thps4PcDeeAudio.ProbeSource(entry.Source, token)?.DurationSeconds;
                        }
                        else if (entry.AudioFormat == "SMO")
                        {
                            duration = Thps4PcSmoAudio.ProbeSource(entry.Source, token)?.DurationSeconds;
                        }
                        else if (entry is { AudioFormat: "DSP", Source.FileSystemPath: { } dspPath })
                        {
                            duration = WiiDspAudio.Probe(dspPath, token)?.DurationSeconds;
                        }
                        else if (entry.AudioFormat == "AT3")
                        {
                            duration = AudioDurationProbe.ProbeAt3(entry.Source, token);
                        }
                        else if (entry.AudioFormat == "VID")
                        {
                            duration = AudioDurationProbe.ProbeVid(entry.Source, token);
                        }
                        else if (entry.AudioFormat == "PMF")
                        {
                            duration = AudioDurationProbe.ProbePmf(entry.Source, token);
                        }
                        else if (entry.AudioFormat == "PSS")
                        {
                            duration = AudioDurationProbe.ProbePss(entry.Source, token);
                        }
                        else if (entry.AudioFormat == "PCM")
                        {
                            duration = AudioDurationProbe.ProbePcm(entry.Source, token);
                        }
                        else if (entry.AudioFormat == "SND")
                        {
                            duration = AudioDurationProbe.ProbeSnd(entry.Source, token);
                        }
                        else if (entry.AudioFormat is "SWAV" or "STRM" or "HWAS")
                        {
                            duration = AudioDurationProbe.ProbeNds(entry.Source, token);
                        }
                        else if (entry.AudioFormat is "VAG" or "KVAG")
                        {
                            duration = AudioDurationProbe.ProbeVag(entry.Source, token);
                        }
                        else if (entry.AudioFormat is "AMR" or "MP3" or "OGG")
                        {
                            _ = MobileAudioFormatSupport.ReadContentProbeData(entry.Source, out _, out var metadata, token);
                            duration = metadata?.DurationSeconds;
                        }
                        else if (LatePlatformAudio.HasSupportedFileName(entry.FileName))
                        {
                            duration = LatePlatformAudio.ProbeSource(entry.Source, token)?.DurationSeconds;
                        }
                        else if (entry.AudioFormat == "XA")
                        {
                            xaMetadata = XaExtractor.ProbeSource(entry.Source, token);
                            duration = xaMetadata.DurationSeconds;
                        }
                        else if (entry.AudioFormat == "FSB3")
                        {
                            // Bank children are independent timelines; no parent duration requires reading the bank.
                            duration = null;
                        }
                        else if (entry.AudioFormat == "ADX")
                        {
                            duration = AdxDecoder.ProbeSource(entry.Source, token)?.DurationSeconds;
                        }
                        else
                        {
                            var data = entry.Source.ReadBytes();
                            duration = AudioDurationProbe.Probe(entry.AudioFormat, data);
                        }

                        var xaChildren = xaMetadata is not null
                            ? AudioConverterTabOperations.EnumerateXaChannels(xaMetadata.Channels, entry)
                            : null;

                        if (token.IsCancellationRequested)
                        {
                            return;
                        }

                        dispatcher.TryEnqueue(() =>
                        {
                            // A queued publication can outlive its scan or the tab.
                            if (_disposed || token.IsCancellationRequested || !_parentFiles.Contains(entry))
                            {
                                return;
                            }

                            entry.DurationSeconds = duration;
                            if (xaChildren is not { Count: > 0 } || entry.CachedChildren != null)
                            {
                                return;
                            }

                            entry.CachedChildren = xaChildren;
                            entry.NotifyExpandabilityChanged();
                        });
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception error) when (AudioSourceInput.GetRetirement(error) is null)
                    {
                        // Unreadable or malformed leaves retain blank metadata and
                        // must not prevent later rows from being probed.
                    }
                }
            }, CancellationToken.None); // Run even when canceled so the retained lease always reaches retirement.
        }
        catch (Exception error)
        {
            if (AudioSourceInput.GetRetirement(error) is { } retirement)
            {
                IAsyncDisposable inputs = retirement;
                if (sourceLease is not null)
                {
                    inputs = new MediaInputOwner(retirement, sourceLease);
                    sourceLease = null;
                }
                await RetainFailedAudioProbeAsync(error, inputs);
            }
            if (error is not OperationCanceledException || !token.IsCancellationRequested)
            {
                Trace.TraceError("Audio metadata probe failed: {0}", error);
            }
        }
        finally
        {
            if (sourceLease is not null)
            {
                try { await sourceLease.DisposeAsync(); }
                catch (Exception error) { await RetainFailedAudioProbeAsync(error, sourceLease); }
            }
        }
    }

    /// <summary>Stores failed probe inputs on the UI thread without abandoning their owner if registration fails.</summary>
    /// <param name="failure">The original failure whose exact input ownership has already been composed.</param>
    /// <param name="inputs">Failed inputs followed by their original source or captured source lease.</param>
    /// <returns>Completion after registration or an immediate cleanup attempt if registration fails.</returns>
    /// <remarks>Registration failure preserves the original exception and owner in Data. An independent cleanup
    /// failure remains separate; a failed retry never releases later prerequisites or becomes ordinary metadata.</remarks>
    private async Task RetainFailedAudioProbeAsync(Exception failure, IAsyncDisposable inputs)
    {
        failure.Data["AudioProbe.RetainedInputs"] = inputs;
        try
        {
            _retiredPreviewOwners.Add(inputs);
        }
        catch (Exception registration)
        {
            failure.Data["AudioProbe.RegistrationFailure"] = registration;
            try { await inputs.DisposeAsync(); }
            catch (Exception cleanup) { failure.Data["AudioProbe.CleanupFailure"] = cleanup; }
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private static string MakeRelativePath(string file, string rootDir)
    {
        if (string.IsNullOrEmpty(rootDir))
        {
            return Path.GetFileName(file);
        }

        try
        {
            return Path.GetRelativePath(rootDir, file);
        }
        catch
        {
            return Path.GetFileName(file);
        }
    }

    /// <summary>Pairs cue sheets and builds source-owned rows without slicing complete ROM inputs.</summary>
    /// <param name="input">The exact loose files or original archive entries.</param>
    /// <param name="sourceOwner">The owner retaining every lazily populated decoder session.</param>
    /// <param name="cancellationToken">Cancels discovery before publication.</param>
    /// <returns>Ordered rows and cue-pairing diagnostics.</returns>
    private static AudioScanResult BuildAudioScan(
        IEnumerable<AudioScanAsset> input, ExploreSourceLifetime sourceOwner, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var assets = input
            .OrderBy(static asset => asset.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static asset => asset.RelativePath, StringComparer.Ordinal)
            .ToArray();
        var ownership = SfxExactStemOwnership.Plan(assets
            .Select(static (asset, index) => new SfxScanCandidate(
                index,
                asset.EntryPath,
                TryReadCueData(asset)))
            .ToArray());
        var sheetsByBank = new Dictionary<int, List<AudioCueSheetBinding>>();
        var exactPaired = 0;
        var aliasPaired = 0;
        var omitted = 0;

        foreach (var item in ownership)
        {
            if (item.BankIndex is not { } bankIndex ||
                item.CueIndex < 0 || item.CueIndex >= assets.Length ||
                bankIndex < 0 || bankIndex >= assets.Length)
            {
                omitted++;
                continue;
            }

            var cue = assets[item.CueIndex];
            if (!sheetsByBank.TryGetValue(bankIndex, out var sheets))
            {
                sheets = [];
                sheetsByBank.Add(bankIndex, sheets);
            }

            sheets.Add(new AudioCueSheetBinding(cue.FileName, cue.RelativePath, cue.Source));
            if (item.IsAlias)
            {
                aliasPaired++;
            }
            else
            {
                exactPaired++;
            }
        }

        var entries = new List<AudioFileEntry>();
        for (var index = 0; index < assets.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var asset = assets[index];
            if (AudioConverterTabOperations.IsSfxCueSheet(asset.FileName))
            {
                continue;
            }

            var extension = Path.GetExtension(asset.FileName).ToLowerInvariant();
            if (extension == ".gbc")
            {
                if (GbcWaveAudioRows.TryCreate(asset.Source, asset.RelativePath, asset.Size, cancellationToken) is { } waveBank)
                {
                    entries.Add(waveBank);
                }
                continue;
            }
            var cueSheets = sheetsByBank.TryGetValue(index, out var ownedSheets)
                ? ownedSheets
                    .OrderBy(static sheet => sheet.RelativePath, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(static sheet => sheet.RelativePath, StringComparer.Ordinal)
                    .ToArray()
                : [];
            var isPhysicalDsp = string.IsNullOrEmpty(extension)
                                && asset.Source.FileSystemPath is { } dspPath
                                && WiiDspAudio.Probe(dspPath, cancellationToken) != null;
            // Archive sources are immutable within this retained scan snapshot. Reuse the complete
            // admitted DSP verdict instead of reopening the payload for row identity and duration.
            // Ambiguous FSB3 prefixes retain the original full-byte classification priority.
            var sourceDspMetadata = AudioConverterTabOperations.CanUseDspScanMetadata(asset.DspMetadata)
                ? asset.DspMetadata
                : null;
            var isDsp = isPhysicalDsp || sourceDspMetadata is not null;
            var isLatePlatform = LatePlatformAudio.HasSupportedFileName(asset.FileName);
            var lateMetadata = isLatePlatform
                ? asset.LatePlatformMetadata ?? LatePlatformAudio.ProbeSource(asset.Source, cancellationToken)
                : null;
            var preparedDuration = sourceDspMetadata?.DurationSeconds
                ?? (isLatePlatform ? lateMetadata?.DurationSeconds : asset.StandardDurationSeconds);
            if (preparedDuration == null && extension == ".dee")
            {
                preparedDuration = Thps4PcDeeAudio.ProbeSource(asset.Source, cancellationToken)?.DurationSeconds;
            }
            else if (preparedDuration == null && extension == ".smo")
            {
                preparedDuration = Thps4PcSmoAudio.ProbeSource(asset.Source, cancellationToken)?.DurationSeconds;
            }
            byte[]? probeData = null;
            var streamedMobileFormat = asset.StreamedMobileFormat;
            var streamedInfo = asset.MobileMetadata;
            if (!isDsp && !isLatePlatform && streamedMobileFormat is null)
            {
                if (string.IsNullOrEmpty(extension))
                {
                    probeData = asset.Source.ReadBytes();
                }
                else if (MobileAudioFormatSupport.NeedsContentProbe(asset.FileName))
                {
                    probeData = MobileAudioFormatSupport.ReadContentProbeData(asset.Source, out _, out streamedInfo,
                        cancellationToken);
                    streamedMobileFormat = streamedInfo?.Format;
                    if (streamedMobileFormat is null && probeData.AsSpan().StartsWith("#!AMR"u8))
                    {
                        streamedMobileFormat = "AMR";
                    }
                    else if (streamedMobileFormat is null && probeData.AsSpan().StartsWith("OggS"u8))
                    {
                        streamedMobileFormat = "OGG";
                    }
                }
            }
            if (streamedMobileFormat is not null)
            {
                preparedDuration = streamedInfo?.DurationSeconds;
            }
            cancellationToken.ThrowIfCancellationRequested();
            string audioFormat;
            if (isLatePlatform)
            {
                audioFormat = LatePlatformAudio.GetFormatDisplay(lateMetadata);
            }
            else if (isDsp)
            {
                audioFormat = "DSP";
            }
            else if (streamedMobileFormat is not null)
            {
                audioFormat = streamedInfo?.Format ?? streamedMobileFormat;
            }
            else
            {
                audioFormat = AudioConverterTabOperations.DetectFormat(asset.FileName, probeData);
            }
            string? audioNotice;
            if (streamedMobileFormat is not null)
            {
                audioNotice = streamedInfo?.RecoveryNote;
            }
            else
            {
                audioNotice = probeData == null ? null : MobileAudioFormatSupport.Probe(probeData)?.RecoveryNote;
            }
            var row = new AudioFileEntry
            {
                FileName = asset.FileName,
                AudioFormat = audioFormat,
                AudioNotice = audioNotice,
                Source = asset.Source,
                RelativePath = asset.RelativePath,
                Size = asset.Size,
                StandardMetadataPrepared = asset.StandardMetadataPrepared || isLatePlatform
                                           || streamedMobileFormat is not null || sourceDspMetadata is not null,
                DurationSeconds = preparedDuration,
                CueSheets = cueSheets,
                N64Session = AudioConverterTabOperations.IsN64RomCandidate(asset.FileName)
                    ? new N64RomAudioSession(asset.Source)
                    : null
            };
            if (row.N64Session is { } session)
            {
                try { sourceOwner.RegisterResource(session); }
                catch
                {
                    session.Dispose();
                    throw;
                }
            }
            entries.Add(row);
        }

        return new AudioScanResult(entries, exactPaired, aliasPaired, omitted);
    }

    private static byte[]? TryReadCueData(AudioScanAsset asset)
    {
        if (!AudioConverterTabOperations.IsSfxCueSheet(asset.FileName))
        {
            return null;
        }

        try
        {
            return asset.Source.ReadBytes();
        }
        catch
        {
            // Exact-stem ownership remains path-based so an unreadable sheet can
            // conservatively fall back to the raw bank. Cross-stem ownership,
            // which needs positive cue-layout evidence, simply omits it.
            return null;
        }
    }

    private static string FormatAudioScanStatus(string? containerName, AudioScanResult scan)
    {
        var location = string.IsNullOrEmpty(containerName) ? string.Empty : $" in {containerName}";
        var message = scan.Entries.Count == 0
            ? $"No audio entries found{location}."
            : $"Found {scan.Entries.Count} audio entrie(s){location}.";

        if (scan.ExactStemCueSheets > 0)
        {
            message += $" Paired {scan.ExactStemCueSheets} exact-stem SFX cue sheet(s).";
        }

        if (scan.AliasCueSheets > 0)
        {
            message += $" Paired {scan.AliasCueSheets} high-confidence cross-stem SFX alias sheet(s).";
        }

        if (scan.OmittedCueSheets > 0)
        {
            message += $" Omitted {scan.OmittedCueSheets} unpaired or ambiguous SFX cue sheet(s).";
        }

        return message;
    }

    private static string EntryLeaf(string entryPath)
    {
        var normalized = entryPath.Replace('\\', '/');
        var separator = normalized.LastIndexOf('/');
        return separator < 0 ? normalized : normalized[(separator + 1)..];
    }

    /// <summary>Updates next-job admission when the shared destination changes without retargeting active conversion.</summary>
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

    /// <summary>Uses Shared picker admission for the independent destination while the pane remains alive.</summary>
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
            var path = await AudioOutputFolder.PickAsync(() => status.PickFolderAsync(), () => !_disposed);
            if (path is null || _disposed)
            {
                return;
            }
            // An explicit same-path choice still pins the destination against later input defaults.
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

    /// <summary>Follows the accepted input default until the user types or explicitly chooses an output.</summary>
    /// <param name="dir">The existing automatic output derived from the current input.</param>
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
            AudioOutputFolder.Path = dir;
        }
        finally
        {
            _settingDefaultOutput = previous;
        }
        UpdateUiState();
    }

    /// <summary>Reflects current source and destination availability without reopening an active conversion's admission.</summary>
    private void UpdateUiState()
    {
        var hasFiles = _sourceReady && !_disposed && _source is { } source && IsCurrent(source) && _parentFiles.Count > 0;
        var hasOutput = !string.IsNullOrWhiteSpace(AudioOutputFolder.Path);

        EmptyStatePanel.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;
        FileListCard.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        ConvertButton.IsEnabled = hasFiles && hasOutput && _conversionController.CurrentActionStatus is null;
        ConvertCheckedButton.IsEnabled = ConvertButton.IsEnabled && _browser.CheckedCount > 0;
    }

    /// <summary>Refreshes export availability after Shared commits checks without changing preview focus.</summary>
    /// <param name="sender">The retained audio browser.</param>
    /// <param name="args">The committed selection notification.</param>
    private void OnBrowserChecksChanged(object? sender, EventArgs args)
    {
        if (!_disposed) { UpdateUiState(); }
    }

    /// <summary>Initializes the same committed check state when native list rows are recycled.</summary>
    /// <param name="sender">The realized check control.</param>
    /// <param name="args">The native loading notification.</param>
    private void AudioCheck_Loaded(object sender, RoutedEventArgs args)
    {
        if (!_disposed && sender is CheckBox check) { AudioGallery.InitializeExportCheck(check); }
    }

    /// <summary>Applies only a current gallery check, leaving audition and bank expansion unchanged.</summary>
    /// <param name="sender">The activated native check control.</param>
    /// <param name="args">The pointer, keyboard or automation activation.</param>
    private void AudioCheck_Click(object sender, RoutedEventArgs args)
    {
        if (!_disposed && _sourceReady && sender is CheckBox check)
        {
            try { AudioGallery.ApplyExportCheck(check); }
            catch (Exception error) { ReportBrowserFailure(error); }
        }
    }

    /// <summary>Checks visible parent files while retaining hidden checks and current playback.</summary>
    /// <param name="sender">The contextual selection command.</param>
    /// <param name="args">The native activation notification.</param>
    private void AudioCheckVisible_Click(object sender, RoutedEventArgs args)
    {
        if (!_disposed && _sourceReady && _source is { } source && IsCurrent(source))
        {
            try { _browser.CheckVisible(); }
            catch (Exception error) { ReportBrowserFailure(error); }
        }
    }

    /// <summary>Clears file checks across the current catalog without altering focus or visibility.</summary>
    /// <param name="sender">The contextual clear command.</param>
    /// <param name="args">The native activation notification.</param>
    private void AudioClearChecks_Click(object sender, RoutedEventArgs args)
    {
        if (!_disposed && _sourceReady && _source is { } source && IsCurrent(source))
        {
            try { _browser.ClearChecks(); }
            catch (Exception error) { ReportBrowserFailure(error); }
        }
    }

    /// <summary>Expands the exact original bank through the same lazy path used by thumbnail context commands.</summary>
    /// <param name="sender">The native row expander carrying its retained tile.</param>
    /// <param name="e">The click notification.</param>
    private void ExpandCollapse_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AudioBrowserTile { IsParent: true } tile })
        {
            OnBrowserExpansionRequested(sender, tile.Parent);
        }
    }

    /// <summary>Tracks an expansion action without selecting the bank or disturbing focused playback.</summary>
    /// <param name="sender">The native row or Shared context menu.</param>
    /// <param name="parent">The exact original bank row.</param>
    private void OnBrowserExpansionRequested(object? sender, AudioFileEntry parent)
    {
        if (!_disposed && _sourceReady && _parentFiles.Contains(parent))
        {
            _ = ObserveBrowserActionAsync(() => ToggleExpansionAsync(parent));
        }
    }

    /// <summary>Changes expansion state using cached children or the existing cancellable lazy enumeration.</summary>
    /// <param name="parent">The original current bank.</param>
    /// <returns>Completion after current children and expansion are published.</returns>
    private async Task ToggleExpansionAsync(AudioFileEntry parent)
    {
        if (!parent.IsExpandable || !_sourceReady || !_parentFiles.Contains(parent))
        {
            return;
        }
        _expandRequestVersion++;
        var requestVersion = ++parent.ExpandRequestVersion;
        if (parent.IsExpanded)
        {
            parent.IsExpanded = false;
        }
        else
        {
            parent.IsExpanded = true;
            if (!await EnsureChildrenAsync(parent, (_scanCts?.Token ?? new CancellationToken(true))) || !parent.IsExpanded
                                                                   || requestVersion != parent.ExpandRequestVersion)
            {
                return;
            }

            if (_disposed || !_parentFiles.Contains(parent))
            {
                return;
            }
        }
        _browser.Refresh();
    }

    /// <summary>Shares one complete child-enumeration task while retaining its source until publication settles.</summary>
    /// <param name="parent">The current source row.</param>
    /// <param name="token">Cancellation tied to its source generation.</param>
    /// <returns>Whether the row's children or diagnostic were published for the current source.</returns>
    private Task<bool> EnsureChildrenAsync(AudioFileEntry parent, CancellationToken token)
    {
        if (token.IsCancellationRequested || _disposed || !_sourceReady || !_parentFiles.Contains(parent))
        {
            return Task.FromResult(false);
        }
        if (parent.CachedChildren != null)
        {
            return Task.FromResult(true);
        }
        if (!_childLoads.TryGetValue(parent, out var load))
        {
            load = LoadChildrenAsync(parent, token);
            _childLoads.Add(parent, load);
        }
        return load;
    }

    /// <summary>Enumerates and publishes children before allowing the retained source to retire.</summary>
    /// <param name="parent">The original parent row.</param>
    /// <param name="token">The originating source cancellation token.</param>
    /// <returns>Whether the children or failure diagnostic still belong to the current row.</returns>
    /// <remarks>The source lease is captured before scheduling. Failed cursor or snapshot retirement is
    /// retained ahead of that lease before cancellation or stale-row handling can suppress its diagnostic.</remarks>
    private async Task<bool> LoadChildrenAsync(AudioFileEntry parent, CancellationToken token)
    {
        var source = _source;
        if (source is null)
        {
            return false;
        }

        MediaInputLease? sourceLease = null;
        var status = StatusServices;
        try
        {
            sourceLease = source.AcquireLease();
            var children = await Task.Run(
                () => AudioConverterTabOperations.EnumerateChildren(parent, token), token);
            if (token.IsCancellationRequested || _disposed || !ReferenceEquals(_source, source)
                || !_parentFiles.Contains(parent))
            {
                return false;
            }

            parent.CachedChildren = children;
            if (parent.AudioFormat == "N64 ROM")
            {
                var playable = children.Count(static child => child.IsPlayable);
                var catalog = parent.N64Session!.GetCatalog(token);
                _n64PreviewInfo[parent] = (playable, children.Count - playable,
                    catalog.HasPinnedCueMap, catalog.CueMapUnavailableReason);
                var cueMapNotice = catalog.HasPinnedCueMap
                    ? ""
                    : $"Cue map unavailable: {catalog.CueMapUnavailableReason ?? "no executable-pinned mapping for this ROM"}. ";
                parent.Details = $"{playable} playable references; {children.Count - playable} unavailable rows. " +
                                 cueMapNotice + N64AudioOutput.FidelityNotice;
            }
            _browser.Refresh();
            return true;
        }
        catch (Exception ex)
        {
            if (AudioSourceInput.GetRetirement(ex) is { } retirement)
            {
                IAsyncDisposable inputs = retirement;
                if (sourceLease is not null)
                {
                    inputs = new MediaInputOwner(retirement, sourceLease);
                    sourceLease = null;
                }
                await RetainFailedAudioProbeAsync(ex, inputs);
            }
            if (ex is OperationCanceledException)
            {
                return false;
            }

            Trace.TraceError("Audio child metadata failed: {0}", ex);
            if (token.IsCancellationRequested || _disposed || !ReferenceEquals(_source, source)
                || !_parentFiles.Contains(parent))
            {
                return false;
            }

            parent.CachedChildren = [];
            parent.Details = ex.Message;
            parent.Status = ExtractionStatus.Error;
            status.SetStatus($"{parent.FileName}: {ex.Message}");
            _browser.Refresh();
            return true;
        }
        finally
        {
            if (sourceLease is not null)
            {
                try { await sourceLease.DisposeAsync(); }
                catch (Exception error) { await RetainFailedAudioProbeAsync(error, sourceLease); }
            }
        }
    }

    /// <summary>Tracks bulk expansion through existing lazy bank loading.</summary>
    /// <param name="sender">The contextual expand-all command.</param>
    /// <param name="e">The click notification.</param>
    private void ExpandAll_Click(object sender, RoutedEventArgs e)
    {
        if (!_disposed && _sourceReady)
        {
            _ = ObserveBrowserActionAsync(ExpandAllAsync);
        }
    }

    /// <summary>Loads explicitly requested banks and publishes one cached hierarchy after current work finishes.</summary>
    /// <returns>Completion after expansion or source cancellation.</returns>
    private async Task ExpandAllAsync()
    {
        if (_parentFiles.Count == 0)
        {
            return;
        }

        // Children enumerate lazily (each bank parses on demand) — build them
        // off-thread, then rebuild the flat list in one pass.
        var parents = _parentFiles.Where(p => p.IsExpandable).ToList();
        var token = (_scanCts?.Token ?? new CancellationToken(true));
        var requestVersion = ++_expandRequestVersion;
        foreach (var parent in parents)
        {
            parent.ExpandRequestVersion++;
            if (!await EnsureChildrenAsync(parent, token))
            {
                return;
            }
        }

        if (token.IsCancellationRequested || _disposed || requestVersion != _expandRequestVersion)
        {
            return;
        }

        foreach (var parent in _parentFiles)
        {
            if (!parent.IsExpandable || parent.CachedChildren is not { Count: > 0 })
            {
                continue;
            }

            parent.IsExpanded = true;
        }
        _browser.Refresh();
    }

    private void CollapseAll_Click(object sender, RoutedEventArgs e)
    {
        _expandRequestVersion++;
        if (_parentFiles.Count == 0)
        {
            return;
        }

        foreach (var parent in _parentFiles)
        {
            parent.ExpandRequestVersion++;
            parent.IsExpanded = false;
        }

        _browser.Refresh();
    }

    /// <summary>
    ///     Selected VAB output rate; 0 = auto, letting the extractor derive each
    ///     sample's rate from its tone table (center note + fine tune).
    /// </summary>
    private int GetSelectedVabSampleRate()
    {
        return VabSampleRateCombo.SelectedIndex switch
        {
            1 => 11025,
            2 => 22050,
            3 => 44100,
            _ => 0
        };
    }

    /// <summary>
    ///     Reflects the selected VAB bank's dominant tone-table rate in the
    ///     "Auto" combo item so the user can see what detection resolved to.
    /// </summary>
    private async Task UpdateDetectedVabRateAsync(AudioFileEntry parent)
    {
        if (_disposed || parent.AudioFormat != "VAB")
        {
            return;
        }

        if (!await EnsureChildrenAsync(parent, (_scanCts?.Token ?? new CancellationToken(true))))
        {
            return;
        }

        if (_disposed || !ReferenceEquals(_browser.SelectedEntry, parent))
        {
            return;
        }

        var dominant = parent.CachedChildren!
            .Where(c => c.SampleRate > 0)
            .GroupBy(c => c.SampleRate)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .FirstOrDefault();

        VabAutoRateItem.Content = dominant > 0
            ? $"Auto (detected: {dominant} Hz)"
            : "Auto (detected)";
    }

    /// <summary>Converts the complete original catalog, independent of current visibility or checks.</summary>
    /// <param name="sender">The existing conversion command.</param>
    /// <param name="e">The native activation notification.</param>
    private async void ConvertButton_Click(object sender, RoutedEventArgs e) => await ConvertFilesAsync(false);

    /// <summary>Converts only checked parent files without using the focused preview as an export selection.</summary>
    /// <param name="sender">The checked-file conversion command.</param>
    /// <param name="args">The native activation notification.</param>
    private async void ConvertCheckedButton_Click(object sender, RoutedEventArgs args) => await ConvertFilesAsync(true);

    /// <summary>Captures file checks, full-catalog protection and one output path before admitting the retained job.</summary>
    /// <param name="checkedOnly">Whether the captured job contains checked parents rather than every parent file.</param>
    /// <returns>Completion after conversion, source retirement and existing terminal reporting.</returns>
    private async Task ConvertFilesAsync(bool checkedOnly)
    {
        if (_disposed || !_sourceReady || _source is not { } source || !IsCurrent(source)
            || _conversionController.CurrentActionStatus is not null)
        {
            return;
        }
        var status = PaneStatusServices;
        try
        {
            var catalog = _parentFiles.ToArray();
            var entries = checkedOnly ? _browser.CaptureChecked() : catalog;
            if (entries.Count == 0) { return; }
            if (!AudioOutputFolder.TryCapturePath(out var outputDirectory) || outputDirectory is null)
            {
                return;
            }
            var actionTask = _conversionController.ConvertAsync(
                entries,
                outputDirectory,
                GetSelectedVabSampleRate(),
                (DispatcherQueue, status),
                ConvertButton,
                CancelButton,
                ConversionProgress,
                source,
                catalog);
            status = _conversionController.GetStatusForAction(actionTask) ?? status;
            UpdateUiState();
            await actionTask;
        }
        catch (Exception error) { ReportConversionFailure(status, error); }
        finally
        {
            if (!_disposed)
            {
                UpdateUiState();
            }
        }
    }

    private async void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        var status = _conversionController.CurrentActionStatus ?? PaneStatusServices;
        try { await _conversionController.CancelAsync(ConvertButton, CancelButton); }
        catch (Exception error) { ReportConversionFailure(status, error); }
    }

    /// <summary>Observes a native event failure under the exact admitted job's retained presentation authority.</summary>
    /// <param name="status">The immutable job or pre-admission pane scope captured before awaiting its worker.</param>
    /// <param name="error">The original operation or cancellation failure.</param>
    private void ReportConversionFailure(ScopedWindowWorkflowServices status, Exception error)
    {
        Trace.TraceError("Audio conversion failed: {0}", error);
        if (!_disposed)
        {
            status.SetStatusResource("Status.AudioConversionFailed", error.Message);
        }
    }

    // ── Audio Preview ────────────────────────────────────────────────────

    /// <summary>Tracks the complete user-selection callback, including lazy bank metadata and native playback preparation.</summary>
    /// <param name="sender">The retained Shared browser.</param>
    /// <param name="entry">The exact original row requested by the user.</param>
    private void OnBrowserPreviewRequested(object? sender, IListEntry entry)
    {
        if (!_disposed && _sourceReady)
        {
            _ = ObserveBrowserActionAsync(() => ShowSelectionAsync(entry));
        }
    }

    /// <summary>Publishes a retirement marker before starting native-event work and observes its original failure.</summary>
    /// <param name="action">The source-bound presentation action.</param>
    /// <returns>Completion after reporting any failure; reset and shutdown also await its retained marker.</returns>
    private async Task ObserveBrowserActionAsync(Func<Task> action)
    {
        var source = _source;
        var status = StatusServices;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _browserActions.Add(completion.Task);
        try { await action(); }
        catch (OperationCanceledException) when (_disposed || source is null || !IsCurrent(source))
        {
            // Retired sources cannot publish selection or expansion results into the replacement browser.
        }
        catch (Exception error)
        {
            Trace.TraceError("Audio browser action failed: {0}", error);
            if (source is not null && IsCurrent(source))
            {
                status.SetStatusResource("AudioBrowser.Failed", error.Message);
            }
        }
        finally
        {
            _browserActions.Remove(completion.Task);
            completion.TrySetResult();
        }
    }

    /// <summary>Prepares only the current original row; filters and view changes never invoke this path.</summary>
    /// <param name="entry">The exact selected file or sample.</param>
    /// <returns>Completion after bank metadata or preview preparation settles.</returns>
    private async Task ShowSelectionAsync(IListEntry entry)
    {
        if (_disposed || !_sourceReady || !ReferenceEquals(_browser.SelectedEntry, entry))
        {
            return;
        }
        switch (entry)
        {
            case AudioFileEntry { IsExpandable: true } parent:
                ShowParentInfo(parent);
                if (parent.AudioFormat == "N64 ROM")
                {
                    var token = (_scanCts?.Token ?? new CancellationToken(true));
                    if (await EnsureChildrenAsync(parent, token) && !token.IsCancellationRequested
                                                                 && ReferenceEquals(_browser.SelectedEntry, parent))
                    {
                        ShowParentInfo(parent);
                    }
                }

                await UpdateDetectedVabRateAsync(parent);
                break;
            case AudioFileEntry parent:
                await LoadAudioPreview(parent);
                break;
            case AudioSampleEntry sample:
                if (!sample.IsPlayable)
                {
                    ShowUnavailableSample(sample);
                    break;
                }

                await LoadAudioPreview(sample);
                break;
            default:
                ClearPreview();
                break;
        }
    }

    /// <summary>Binds current bank instructions and captured catalog metadata without a language-triggered source operation.</summary>
    /// <param name="parent">The exact selected parent row, never identified by its display name.</param>
    private void ShowParentInfo(AudioFileEntry parent)
    {
        if (_disposed || !_sourceReady || !ReferenceEquals(_browser.SelectedEntry, parent))
        {
            return;
        }
        ClearPreview(); // Cancel any child decode before showing a non-playing parent.
        if (_disposed || !_sourceReady || !ReferenceEquals(_browser.SelectedEntry, parent))
        {
            return;
        }
        PreviewPlaceholderText.Visibility = Visibility.Collapsed;
        LiveText.SetValue(PreviewFileNameText, TextBlock.TextProperty, parent.FileName);
        switch (parent.AudioFormat)
        {
            case "N64 ROM":
                if (_n64PreviewInfo.TryGetValue(parent, out var info))
                {
                    PaneStatusServices.Localization.Bind(PreviewInfoText, TextBlock.TextProperty, catalog =>
                    {
                        var summary = catalog.Format("AudioPreview.N64Summary", info.Playable, info.Unavailable);
                        var notice = catalog.GetString("AudioPreview.N64Notice");
                        if (info.HasPinnedCueMap)
                        {
                            return catalog.Format("AudioPreview.N64Information", summary, notice);
                        }
                        var reason = info.CueMapReason ?? catalog.GetString("AudioPreview.N64CueMapUnknownReason");
                        return catalog.Format("AudioPreview.N64InformationWithCueMap", summary, reason, notice);
                    });
                }
                else if (parent.Details is { Length: > 0 } details)
                {
                    LiveText.Bind(PreviewInfoText, TextBlock.TextProperty,
                        "AudioPreview.N64InstructionsWithDiagnostic", details);
                }
                else
                {
                    LiveText.Bind(PreviewInfoText, TextBlock.TextProperty, "AudioPreview.N64Instructions");
                }
                break;
            case "XA":
                LiveText.Bind(PreviewInfoText, TextBlock.TextProperty, "AudioPreview.XaInstructions");
                break;
            default:
                LiveText.Bind(PreviewInfoText, TextBlock.TextProperty, "AudioPreview.BankInstructions", parent.AudioFormat);
                break;
        }
        PreviewLoading.IsActive = false;
        AudioIcon.Visibility = Visibility.Visible;
        PreviewErrorText.Visibility = Visibility.Collapsed;
    }

    /// <summary>Localizes authored reference labels while preserving source filenames, identifiers and their invariant padding.</summary>
    /// <param name="sample">The exact selected sample or cue whose identifying values are captured for display.</param>
    private void BindSamplePreviewName(AudioSampleEntry sample)
    {
        if (sample.N64Entry is { } n64)
        {
            var index = n64.Id.Index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
            if (n64.Id.CueSource is { } cueSource)
            {
                LiveText.Bind(PreviewFileNameText, TextBlock.TextProperty, "AudioPreview.N64CueName",
                    sample.ParentFileName, cueSource, index);
            }
            else
            {
                LiveText.Bind(PreviewFileNameText, TextBlock.TextProperty, "AudioPreview.N64EffectName",
                    sample.ParentFileName, index);
            }
            return;
        }
        if (sample.CueIndex is { } cueIndex && sample.CueSheet is { } sheet)
        {
            var cue = cueIndex.ToString("D3", System.Globalization.CultureInfo.InvariantCulture);
            var index = sample.SampleIndex.ToString("D3", System.Globalization.CultureInfo.InvariantCulture);
            if (sample.Parent.CueSheets.Count > 1)
            {
                LiveText.Bind(PreviewFileNameText, TextBlock.TextProperty, "AudioPreview.NamedSheetCueName",
                    sample.ParentFileName, sheet.FileName, cue, index);
            }
            else
            {
                LiveText.Bind(PreviewFileNameText, TextBlock.TextProperty, "AudioPreview.CueName",
                    sample.ParentFileName, cue, index);
            }
            return;
        }
        LiveText.SetValue(PreviewFileNameText, TextBlock.TextProperty, $"{sample.ParentFileName} — {sample.IndexDisplay}");
    }

    /// <summary>Formats captured codec/rate/channel data and optional N64 fidelity text without touching playback.</summary>
    /// <param name="sample">The selected sample's stable metadata, copied before the retained display callback is registered.</param>
    private void BindSamplePreviewInfo(AudioSampleEntry sample)
    {
        var encoding = sample.Encoding;
        var rate = sample.SampleRate;
        var channelKey = sample.Channels switch
        {
            > 1 => "AudioPreview.Stereo",
            1 => "AudioPreview.Mono",
            _ => "AudioPreview.ChannelsUnknown"
        };
        var n64 = sample.N64Entry is not null;
        PaneStatusServices.Localization.Bind(PreviewInfoText, TextBlock.TextProperty, catalog =>
        {
            var channels = catalog.GetString(channelKey);
            var information = rate > 0
                ? catalog.Format("AudioPreview.SampleMetadata", encoding, rate, channels)
                : catalog.Format("AudioPreview.SampleMetadataUnknownRate", encoding, channels);
            return n64
                ? catalog.Format("AudioPreview.FormatNotice", information, catalog.GetString("AudioPreview.N64Notice"))
                : information;
        });
    }

    /// <summary>Admits the selected source to Shared's serial preparation while playback retains its own source lease.</summary>
    /// <param name="item">The selected parent or exact child row.</param>
    /// <returns>Completion after this selection's preparation and input cleanup; obsolete queued work never starts.</returns>
    private Task LoadAudioPreview(IListEntry item)
    {
        if (!_sourceReady || _source is not { } source || !IsCurrent(source))
        {
            return Task.CompletedTask;
        }
        var generation = checked(++_previewGeneration);
        _previewToken = new CancellationToken(canceled: true);
        _previewJobs.Cancel();
        StopPlayback();
        if (!IsCurrentPreview(item, generation, CancellationToken.None))
        {
            return Task.CompletedTask;
        }
        long? autoplayVersion = AudioPlayer.IsPresentationActive ? AudioPlayer.PresentationVersion : null;
        MediaInputLease inputLease;
        try { inputLease = source.AcquireLease(); }
        catch (InvalidOperationException) when (!_sourceReady || !IsCurrent(source))
        {
            // A source retired during the synchronous native clear cannot admit another selection.
            return Task.CompletedTask;
        }
        return RunAudioPreviewAsync(item, source, inputLease, generation, autoplayVersion,
            _scanCts?.Token ?? new CancellationToken(true));
    }

    /// <summary>Gives Shared preparation-input ownership even when closed admission rejects the selected work.</summary>
    /// <param name="item">The exact selected row.</param>
    /// <param name="source">The original source, captured before admission.</param>
    /// <param name="inputLease">The synchronously acquired unique lease transferred to Shared's admitted or rejected-input cleanup.</param>
    /// <param name="generation">The presentation identity, independent of preparation ownership.</param>
    /// <param name="autoplayVersion">The active native presentation eligible for autoplay.</param>
    /// <param name="sourceLifetime">The original scan cancellation lifetime.</param>
    /// <returns>Completion after preparation or rejection and the first input cleanup attempt have settled.</returns>
    private async Task RunAudioPreviewAsync(IListEntry item, ExploreSourceLifetime source, MediaInputLease inputLease,
        long generation, long? autoplayVersion, CancellationToken sourceLifetime)
    {
        var token = sourceLifetime;
        try
        {
            await _previewJobs.RunOwnedRetainedOnContextAsync(async selectionToken =>
            {
                token = selectionToken;
                _previewToken = selectionToken;
                if (IsCurrentPreview(item, generation, selectionToken))
                {
                    await PrepareAudioPreviewAsync(item, source, generation, autoplayVersion, selectionToken);
                }
            }, inputLease, sourceLifetime);
        }
        catch (Exception error)
        {
            // Shared suppresses matching selection cancellation; cleanup failures remain observable even if canceled.
            Trace.TraceError("Audio preview preparation or input retirement failed: {0}", error);
            if (IsCurrentPreview(item, generation, token))
            {
                PreviewLoading.IsActive = false;
                AudioIcon.Visibility = Visibility.Visible;
                LiveText.Bind(PreviewErrorText, TextBlock.TextProperty, "Audio.PreviewFailed", error.Message);
                PreviewErrorText.Visibility = Visibility.Visible;
            }
        }
    }

    /// <summary>Prepares a source-owned audio preview without publishing stale rows or restarting a hidden pane.</summary>
    /// <param name="item">The exact selected row.</param>
    /// <param name="source">The retained source captured at selection admission.</param>
    /// <param name="generation">The active preview presentation identity.</param>
    /// <param name="token">The source-linked cancellation token.</param>
    /// <param name="autoplayVersion">The native presentation that requested playback.</param>
    /// <returns>Completion after decoding and guarded publication.</returns>
    private async Task PrepareAudioPreviewAsync(IListEntry item, ExploreSourceLifetime source, long generation,
        long? autoplayVersion, CancellationToken token)
    {
        await _playbackRetirement;
        token.ThrowIfCancellationRequested();

        // Loading state
        PreviewPlaceholderText.Visibility = Visibility.Collapsed;
        PreviewLoading.IsActive = true;
        AudioIcon.Visibility = Visibility.Collapsed;
        LiveText.SetValue(PreviewErrorText, TextBlock.TextProperty, string.Empty);
        PreviewErrorText.Visibility = Visibility.Collapsed;

        // The selected VAB rate is part of the cache identity — without it,
        // changing the rate would replay a stale WAV converted at the old one.
        var vabSampleRate = GetSelectedVabSampleRate();

        AudioPreviewCacheKey cacheKey;
        var midiOptions = MidiRenderOptions.FromSettings();

        if (item is AudioFileEntry parent)
        {
            cacheKey = new AudioPreviewCacheKey(parent, null, vabSampleRate,
                parent.AudioFormat switch
                {
                    "MIDI" => midiOptions.CacheIdentity,
                    "SMAF" => SmafPortableFmRenderer.RenderModel + ":" + SmafPortableFmRenderer.ExpectedTableSha256,
                    _ => null
                });
            LiveText.SetValue(PreviewFileNameText, TextBlock.TextProperty, parent.FileName);
            switch (parent.AudioFormat)
            {
                case "MIDI":
                    LiveText.Bind(PreviewInfoText, TextBlock.TextProperty, "AudioPreview.FormatNotice",
                        parent.AudioFormat, new ResourceArgument("AudioPreview.MidiNotice"));
                    break;
                case "SMAF":
                    LiveText.Bind(PreviewInfoText, TextBlock.TextProperty, "AudioPreview.FormatNotice",
                        parent.AudioFormat, new ResourceArgument("AudioPreview.SmafNotice"));
                    break;
                default:
                    LiveText.SetValue(PreviewInfoText, TextBlock.TextProperty, parent.AudioFormat);
                    break;
            }
        }
        else if (item is AudioSampleEntry sample)
        {
            if (!sample.IsPlayable)
            {
                ShowUnavailableSample(sample);
                return;
            }

            // Cue indices repeat across sheets and can target the same bank
            // sample. The child object is the exact session-local selection.
            cacheKey = new AudioPreviewCacheKey(sample, null, vabSampleRate);
            BindSamplePreviewName(sample);
            BindSamplePreviewInfo(sample);
        }
        else
        {
            ClearPreview();
            return;
        }

        if (!IsCurrent(source))
        {
            return;
        }
        var decoders = _mediaDecoders ?? throw new InvalidOperationException("Audio decoders have not been registered.");
        await _media.ReplaceAsync(
            preparationToken => PreparePlaybackInputAsync(item, source, cacheKey, vabSampleRate, midiOptions,
                decoders, preparationToken),
            AudioPlayer.IsPresentationActive && autoplayVersion == AudioPlayer.PresentationVersion,
            token);
        if (IsCurrentPreview(item, generation, token))
        {
            PreviewLoading.IsActive = false;
            AudioIcon.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Retains the original source while staging encoded media or preparing a game-specific audition.</summary>
    /// <param name="item">The exact selected parent or sample.</param>
    /// <param name="source">The source generation owning its original archive occurrence and companions.</param>
    /// <param name="cacheKey">Identity including sample selection and captured rendering settings.</param>
    /// <param name="vabSampleRate">The requested VAB sample rate.</param>
    /// <param name="midiOptions">The captured explicit MIDI sound bank and rendering policy.</param>
    /// <param name="decoders">Ordered optional fallback providers.</param>
    /// <param name="cancellationToken">Cancels staging, decoding and native admission.</param>
    /// <returns>The shared session's owned native input with an independent waveform cursor.</returns>
    private async Task<PreparedMediaInput> PreparePlaybackInputAsync(IListEntry item, ExploreSourceLifetime source,
        AudioPreviewCacheKey cacheKey, int vabSampleRate, MidiRenderOptions midiOptions,
        DecodedMediaProviderChain decoders, CancellationToken cancellationToken)
    {
        MediaInputLease? sourceLease = source.AcquireLease();
        PreparedMediaFile? preparedFile = null;
        try
        {
            string preparedPath;
            string originalName;
            var xaParent = item switch
            {
                AudioFileEntry { AudioFormat: "XA" } file => file,
                AudioSampleEntry { Parent: { AudioFormat: "XA" } file } => file,
                _ => null
            };
            if (xaParent is not null)
            {
                int? channel = item is AudioSampleEntry sample ? sample.SampleIndex : null;
                preparedFile = await Task.Run(() => XaPlaybackPreparation.Prepare(
                    xaParent.Source, channel, cancellationToken), cancellationToken);
                if (preparedFile is null)
                {
                    throw new NotSupportedException("The selected XA channel has no supported playable timeline.");
                }
                preparedPath = preparedFile.FilePath;
                originalName = EntryLeaf(xaParent.FileName);
            }
            else if (item is AudioFileEntry { Source: ProvingGroundWiiStereoSource stereo })
            {
                preparedFile = await Task.Run(() => ProvingGroundWiiAudioRows.PreparePlaybackAsync(stereo,
                    cancellationToken), cancellationToken);
                preparedPath = preparedFile.FilePath;
                originalName = Path.ChangeExtension(stereo.EntryName, ".wav");
            }
            else if (item is AudioFileEntry { AudioFormat: "DSP", AudioNotice: null } dspParent &&
                     (preparedFile = await Task.Run(() => DspPlaybackPreparation.TryPrepareAsync(
                         dspParent.Source, dspParent.FileName, dspParent.Size, cancellationToken), cancellationToken)) is not null)
            {
                preparedPath = preparedFile.FilePath;
                originalName = EntryLeaf(dspParent.FileName);
            }
            // A clean unsupported game profile falls through to the original cached-WAV adapter below.
            else if (item is AudioFileEntry { AudioFormat: "VAG", AudioNotice: null } vagParent &&
                     (preparedFile = await Task.Run(() => VagPlaybackPreparation.TryPrepareAsync(
                         vagParent.Source, vagParent.FileName, vagParent.Size, cancellationToken), cancellationToken)) is not null)
            {
                preparedPath = preparedFile.FilePath;
                originalName = EntryLeaf(vagParent.FileName);
            }
            else if (item is AudioFileEntry { AudioNotice: null } parent && AudioPlaybackPreparation.IsNativeCandidate(parent.AudioFormat))
            {
                preparedFile = await Task.Run(() => AudioPlaybackPreparation.PrepareAsync(
                    parent.Source, parent.FileName, parent.Size, cancellationToken), cancellationToken);
                preparedPath = preparedFile.FilePath;
                originalName = EntryLeaf(parent.FileName);
            }
            else
            {
                // Bank samples, repaired MP3 carriers and authored MIDI/cue interpretation belong to the game adapter.
                // Their existing rendered files remain private to this pane and are retired after the player.
                if (!_previewCache.TryGetValue(cacheKey, out var cached) || !File.Exists(cached))
                {
                    cached = await Task.Run(() => AudioConverterTabOperations.ConvertForPreview(
                        item, _tempDir, vabSampleRate, midiOptions, cancellationToken), cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (cached is null)
                    {
                        throw new NotSupportedException("The selected audio has no supported playable timeline.");
                    }
                    _previewCache[cacheKey] = cached;
                }
                preparedPath = cached;
                originalName = Path.GetFileName(cached);
            }
            cancellationToken.ThrowIfCancellationRequested();
            var decoderInput = new MediaDecoderInput(preparedPath, originalName);
            var owner = preparedFile is null
                ? new MediaInputOwner(sourceLease)
                : new MediaInputOwner(preparedFile, sourceLease);
            preparedFile = null;
            sourceLease = null; // WindowsFirstMediaInput owns prerequisites on entry, including failed admission.
            return await WindowsFirstMediaInput.CreateAsync(decoderInput, owner, decoders,
                _waveformCache, cancellationToken);
        }
        catch (Exception error)
        {
            List<IAsyncDisposable> pending = [];
            if (error.Data[AudioPlaybackPreparation.RetirementDataKey] is IAsyncDisposable staging)
            {
                pending.Add(staging);
            }
            var sourceRetirement = AudioSourceInput.GetRetirement(error);
            if (sourceRetirement is not null)
            {
                pending.Add(sourceRetirement);
            }
            if (preparedFile is not null)
            {
                pending.Add(preparedFile);
            }
            if (sourceLease is not null)
            {
                pending.Add(sourceLease);
            }
            if (pending.Count > 0)
            {
                var owner = new MediaInputOwner([.. pending]);
                if (error.Data[AudioPlaybackPreparation.RetirementDataKey] is IAsyncDisposable
                    || sourceRetirement is not null)
                {
                    // Keep the failed stream and its original source together for explicit retirement retry.
                    _retiredPreviewOwners.Add(owner);
                }
                else
                {
                    try { await owner.DisposeAsync(); }
                    catch (Exception cleanup)
                    {
                        _retiredPreviewOwners.Add(owner);
                        error.Data["AudioPlayback.InputCleanupFailure"] = cleanup;
                    }
                }
            }
            throw;
        }
    }

    /// <summary>Detaches playback synchronously; source reset observes completion of native and waveform retirement.</summary>
    private void StopPlayback()
    {
        if (_mediaDisposed)
        {
            return;
        }
        _playbackRetirement = _media.ClearAsync().AsTask();
        _ = ObservePlaybackRetirementAsync(_playbackRetirement);
    }

    /// <summary>Observes a background clear without releasing its retained retry handles on failure.</summary>
    /// <param name="retirement">The shared session's current retirement attempt.</param>
    /// <returns>Completion after diagnostic publication.</returns>
    private static async Task ObservePlaybackRetirementAsync(Task retirement)
    {
        try { await retirement; }
        catch (Exception error) { Trace.TraceError("Audio playback retirement failed: {0}", error); }
    }

    /// <summary>Invalidates preview presentation while Shared owns cancellation callback and token drainage.</summary>
    private void CancelPreviewRequest()
    {
        _previewGeneration = checked(_previewGeneration + 1);
        _previewToken = new CancellationToken(canceled: true);
        _previewJobs.Cancel();
    }

    /// <summary>Drains accepted preparation and explicitly retries failed inputs only during reset or shutdown.</summary>
    /// <param name="shutdown">Whether admission permanently closes instead of remaining available to a new source.</param>
    /// <returns>Completion after current failed input ownership is retried; distinct drain and cleanup failures propagate in that order.</returns>
    /// <remarks>Historical shutdown failures propagate once, separately from retryable current ownership.
    /// Later attempts freshly drain rejected-input cleanup before retrying failed inputs. Pending ownership prevents success;
    /// a successful explicit retry does not change Shared's immutable historical shutdown task.</remarks>
    private async Task DrainPreviewJobsAsync(bool shutdown)
    {
        Exception? drainFailure = null;
        try
        {
            if (shutdown && !_previewShutdownObserved)
            {
                await _previewJobs.DisposeAsync();
            }
            else
            {
                await _previewJobs.CancelAndDrainAsync();
            }
        }
        catch (Exception error) { drainFailure = error; }
        finally
        {
            if (shutdown) { _previewShutdownObserved = true; }
        }
        try { await _previewJobs.RetryRetainedInputCleanupAsync(); }
        catch (Exception cleanup)
        {
            if (drainFailure is not null && !ReferenceEquals(drainFailure, cleanup))
            {
                throw new AggregateException("Audio preview drainage and input cleanup failed.", drainFailure, cleanup);
            }
            throw;
        }
        if (drainFailure is not null)
        {
            ExceptionDispatchInfo.Capture(drainFailure).Throw();
        }
        if (_previewJobs.HasRetainedInputs)
        {
            throw new InvalidOperationException("Audio preview inputs still retain source cleanup.");
        }
    }

    /// <summary>Displays a current-session failure without rebuilding controls or losing language bindings.</summary>
    /// <param name="sender">The owning shared session.</param>
    /// <param name="message">The decoder or platform diagnostic.</param>
    private void OnPlaybackFailed(object? sender, string message)
    {
        if (_disposed || !_sourceReady || _previewToken.IsCancellationRequested)
        {
            return;
        }
        PreviewLoading.IsActive = false;
        AudioIcon.Visibility = Visibility.Visible;
        LiveText.Bind(PreviewErrorText, TextBlock.TextProperty, "Audio.PreviewFailed", message);
        PreviewErrorText.Visibility = Visibility.Visible;
    }

    /// <summary>Debounces changes from the attached native player into the existing workflow volume preference.</summary>
    private void OnPlaybackVolumeChanged(object? sender, double volume) => _persistVolume?.Invoke();


    /// <summary>Stops playback and cancels preparation while its tracked task retains cleanup ownership.</summary>
    private void ClearPreview()
    {
        StopPlayback();
        CancelPreviewRequest();
        PreviewPlaceholderText.Visibility = Visibility.Visible;
        PreviewLoading.IsActive = false;
        AudioIcon.Visibility = Visibility.Visible;

        LiveText.SetValue(PreviewFileNameText, TextBlock.TextProperty, string.Empty);
        LiveText.SetValue(PreviewInfoText, TextBlock.TextProperty, string.Empty);
        LiveText.SetValue(PreviewErrorText, TextBlock.TextProperty, string.Empty);
        PreviewErrorText.Visibility = Visibility.Collapsed;

    }

    private void AudioConverterTab_Unloaded(object sender, RoutedEventArgs e)
    {
        Dispose();
    }

    private sealed record AudioScanAsset(
        string EntryPath,
        string FileName,
        string RelativePath,
        long Size,
        AssetSource Source)
    {
        /// <summary>Whether standard, archived PMF, AMR/MP3/OGG or late-platform admission completed, independently of a known duration.</summary>
        internal bool StandardMetadataPrepared { get; init; }

        /// <summary>The format-specific duration retained from standard, archived PMF, AMR/MP3/OGG or strict Bink admission.</summary>
        internal double? StandardDurationSeconds { get; init; }

        /// <summary>Compound-suffix audio metadata retained from its original loose file or archive occurrence.</summary>
        internal LatePlatformAudioProbeResult? LatePlatformMetadata { get; init; }

        /// <summary>The format whose complete streamed metadata probe ran, including malformed named candidates.</summary>
        internal string? StreamedMobileFormat { get; init; }

        /// <summary>The complete AMR, MP3 or Ogg/Vorbis metadata retained from its original archive occurrence, or null for malformed content.</summary>
        internal MobileAudioFormatSupport.Info? MobileMetadata { get; init; }

        /// <summary>The complete DSP verdict from the original immutable archive occurrence, separate from mobile metadata.</summary>
        internal WiiDspAudioProbeResult? DspMetadata { get; init; }
    }

    private sealed record AudioScanResult(
        IReadOnlyList<AudioFileEntry> Entries,
        int ExactStemCueSheets,
        int AliasCueSheets,
        int OmittedCueSheets)
    {
        /// <summary>Gets unsupported loose files shown before this catalog is admitted.</summary>
        internal List<ScanSummaryDialog.UnsupportedFile> Unsupported { get; init; } = [];
    }
}
