using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.WinUI.Operations;
using Slfx77.Multitool.WinUI.Workflows;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Pvr;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Concurrency;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool;

public sealed partial class TextureTab : UserControl, IDisposable, IAsyncDisposable
{
    // .nds/.gob: the DS carts keep essentially all content in the GOB container,
    // which opens in place inside a cart or beside its .gfc once extracted.
    private static readonly string[] ArchiveExtensions =
    [
        ".ps2", ".pak", ".wad", ".pre", ".prx", ".pkr", ".z64", ".nds", ".gob",
        ".jar", ".raw", ".dat", ".dz", ".0", ".gbc", ".zip"
    ];

    private readonly ObservableCollection<IListEntry> _items = [];
    private readonly List<PsxFileEntry> _parentFiles = [];
    private readonly TextureBrowserPresentation _browser;
    private readonly Thps4J2MeSequencePreview _handsetSequences;
    private readonly GbcThps3SequencePreview _gbcSequences;
    private CancellationTokenSource? _cts;
    private bool _disposed;
    private string _inputDir = "";
    private bool _outputManuallySet;
    private bool _settingDefaultOutput;
    private bool _outputInitialized;
    private readonly LatestOnlyJob _previewJobs = new(1);
    private long _previewRevision;
    private bool _previewShutdownObserved;
    private CancellationTokenSource? _scanCts;
    private ExploreSourceLifetime? _source;
    private readonly RetainedAsyncDisposal _retiredSources = new();
    private readonly List<ExploreSourceLifetime> _pendingSourceRetirements = [];
    private static readonly RetainedWorkflowOperationMessages ExportInputMessages = new(
        "No texture extraction action owns input retirement.",
        "The texture extraction action has already drained.",
        "Texture extraction input preparation failed.",
        "Texture extraction and input cleanup failed.",
        "Texture extraction cleanup reporting failed.",
        "Texture export input cleanup failed.",
        "Texture export input cleanup failed.");
    private readonly RetainedWorkflowOperation _exportInputs;
    private static readonly RetainedWorkflowOperationMessages CountInputMessages = new(
        "No texture count action owns input retirement.",
        "The texture count action has already drained.",
        "Texture count input preparation failed.",
        "Texture counting and input cleanup failed.",
        "Texture count cleanup reporting failed.",
        "Texture count input cleanup failed.",
        "Texture count input cleanup failed.");
    private readonly RetainedWorkflowOperation _countInputs;
    private static readonly RetainedWorkflowOperationMessages ExpansionInputMessages = new(
        "No texture expansion action owns input retirement.",
        "The texture expansion action has already drained.",
        "Texture expansion input preparation failed.",
        "Texture expansion and input cleanup failed.",
        "Texture expansion cleanup reporting failed.",
        "Texture expansion input cleanup failed.",
        "Texture expansion input cleanup failed.");
    private readonly RetainedWorkflowOperation _expandInputs;
    private Exception? _reportedExportInputFailure;
    private readonly ExclusiveWorkflowOperation _extraction;
    private Task _scanTask = Task.CompletedTask;
    private Task _countTask = Task.CompletedTask;
    private IReadOnlyList<DecodedImage> _previewImages = [];
    private ScenePalette? _previewPalette;
    private ExploreSourceLifetime? _previewImagesSource;
    private Task _expandTask = Task.CompletedTask;
    private ExploreSourceLifetime? _expandingImageSource;
    private PsxFileEntry? _expandingImageParent;
    private long _expansionRevision;
    private Task? _resetTask;
    private Task? _disposeTask;
    private bool _layoutDisposalAttempted;
    private Exception? _layoutDisposalFailure;
    private bool _sourceReady;
    private ScopedWindowWorkflowServices? _status;
    private ScopedWindowWorkflowServices? _paneStatus;
    private IExploreSourceActions? _sourceActions;
    private ScopedWindowWorkflowServices? _extractionStatus;
    private long _extractionStatusRevision;
    private NativeExportJobStatus? _exportStatus;
    private long? _presentedExtractionRevision;

    /// <summary>Creates the retained texture presentation and its exclusive export coordinator.</summary>
    public TextureTab()
    {
        InitializeComponent();
        _handsetSequences = new(HandsetSequencePanel, HandsetSequence, HandsetStep, SaveHandsetStep, SaveHandsetSequence,
            TexturePreview, () => _status);
        _gbcSequences = new(GbcSequencePanel, GbcSequence, GbcSequenceStep, SaveGbcSequenceStep,
            TexturePreview, () => _status);
        _extraction = new ExclusiveWorkflowOperation(UpdateUiState, UpdateUiState,
            error =>
            {
                Trace.TraceError("Texture extraction failed: {0}", error);
                _extractionStatus?.SetStatusResource("Status.TextureExtractionFailed", error.Message);
            });
        // Outer export admission serializes this report slot without rebinding a source owner.
        _exportInputs = RetainedWorkflowOperation.CreateBatchProjected(TextureSourceDecoding.GetInputRetirement, static () => { },
            error => _reportedExportInputFailure = error, static () => { }, ExportInputMessages);
        // Counting has an independent source lease and reports through its tracked completion, never the export slot.
        _countInputs = RetainedWorkflowOperation.CreateBatchProjected(TextureSourceDecoding.GetInputRetirement, static () => { },
            static error => Trace.TraceError("Texture counting failed: {0}", error), static () => { }, CountInputMessages);
        // Expansion owns independent source-bound inputs while counting or preview work remains active.
        _expandInputs = RetainedWorkflowOperation.CreateBatchProjected(TextureSourceDecoding.GetInputRetirement,
            static () => { }, static error =>
            {
                if (error is not OperationCanceledException)
                {
                    Trace.TraceError("Texture expansion or input retirement failed: {0}", error);
                }
            }, static () => { }, ExpansionInputMessages);
        _browser = new TextureBrowserPresentation(TextureGallery, TextureSearchToolbar, TextureCacheActions, TextureTableHost,
            TextureLocation);
        _browser.PreviewRequested += Browser_PreviewRequested;
        _browser.ChecksChanged += Browser_ChecksChanged;
        _browser.ContainerActivated += Browser_ContainerActivated;
        TexturePreview.MipLevelChanged += TexturePreview_MipLevelChanged;
        TextureOutputFolder.PathChanged += OutputPathChanged;
        TextureOutputFolder.BrowseRequested += OutputBrowseRequested;
        Loaded += TextureTab_Loaded;
        Unloaded += TextureTab_Unloaded;
    }

    /// <summary>Captures the supplied pane or exact Explore-source authority without rebinding accepted work.</summary>
    /// <param name="status">The immutable service supplied before source loading or reset.</param>
    internal void ConfigureStatus(ScopedWindowWorkflowServices status)
    {
        ArgumentNullException.ThrowIfNull(status);
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Status follows identity and lifetime so canceled work can still report its terminal result.
        _status = status.WithStatusAuthority(() => !_disposed, token: CancellationToken.None);
        _paneStatus ??= _status;
        if (!_outputInitialized)
        {
            TextureOutputFolder.Initialize(_paneStatus.Localization, "Textures.Output");
            _outputInitialized = true;
        }
        _exportStatus ??= new NativeExportJobStatus(ExtractionProgress, ExtractionStatusText, _paneStatus.Localization);
        _browser.ConfigureStatus(_paneStatus);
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
            throw new InvalidOperationException("The texture pane cannot change its window source owner.");
        }
        _sourceActions = sourceActions;
    }

    /// <summary>Shares the window's existing bounded cache with lazy texture thumbnails.</summary>
    internal void ConfigureThumbnailCache(Slfx77.Multitool.Core.Caching.ApplicationThumbnailCache cache) =>
        _browser.ConfigureThumbnailCache(cache);

    /// <summary>Initializes shared layout and browser preferences with the existing window localization owner.</summary>
    private async void TextureTab_Loaded(object sender, RoutedEventArgs args)
    {
        var status = _paneStatus;
        try
        {
            if (!_disposed && status is { } window)
            {
                TextureWorkspace.Initialize(window.Localization, "Explore.Textures", null, "Textures");
                foreach (var item in TextureActionsMenu.Items)
                {
                    Slfx77.Multitool.WinUI.Localization.Localization.SetContext(item, window.Localization);
                }
                await _browser.InitializeAsync(window.Localization);
            }
        }
        catch (Exception error)
        {
            status?.SetStatusResource("Status.TexturePreviewFailed", error.Message);
        }
    }

    /// <summary>Refreshes checked extraction availability without changing preview focus.</summary>
    private void Browser_ChecksChanged(object? sender, EventArgs args) => UpdateUiState();

    /// <summary>Initializes recycled native list checks using the gallery's shared check presentation.</summary>
    private void TextureCheck_Loaded(object sender, RoutedEventArgs args)
    {
        if (!_disposed && sender is CheckBox check)
        {
            TextureGallery.InitializeExportCheck(check);
        }
    }

    /// <summary>Applies a user check only through current gallery membership.</summary>
    private void TextureCheck_Click(object sender, RoutedEventArgs args)
    {
        if (!_disposed && _sourceReady && sender is CheckBox check)
        {
            TextureGallery.ApplyExportCheck(check);
        }
    }

    /// <summary>Checks visible containers while leaving all hidden checks intact.</summary>
    private void CheckVisible_Click(object sender, RoutedEventArgs args)
    {
        if (_source is { } source && IsCurrent(source) && _sourceReady)
        {
            _browser.CheckVisible();
        }
    }

    /// <summary>Clears the current source's container checks independently of selection.</summary>
    private void ClearChecks_Click(object sender, RoutedEventArgs args)
    {
        if (_source is { } source && IsCurrent(source) && _sourceReady)
        {
            _browser.ClearChecks();
        }
    }

    /// <summary>Clears stale browsing previews when the window publishes another source.</summary>
    /// <returns>The current reset task, shared by overlapping source changes until its readers retire.</returns>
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

    /// <summary>Completes the reset marker installed before any cleanup or native callback can reenter.</summary>
    /// <param name="completion">The task completion already shared by overlapping source changes.</param>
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

    /// <summary>Cancels obsolete presentation and drains readers before releasing their archive owners.</summary>
    /// <returns>Completion after workers stop; failed source cleanup remains retained for a later retry.</returns>
    private async Task ResetSourceAsync()
    {
        var cancellation = _scanCts;
        _scanCts = null;
        var source = _source;
        _source = null;
        _sourceReady = false;
        _expansionRevision++;
        _expandingImageSource = null;
        _expandingImageParent = null;
        if (source is not null)
        {
            _pendingSourceRetirements.Add(source);
        }
        List<Exception> failures = [];
        try { ClearExportPresentation(); }
        catch (Exception error) { failures.Add(error); }
        try
        {
            if (cancellation is not null)
            {
                await cancellation.CancelAsync();
            }
        }
        catch (Exception error) { failures.Add(error); }
        try { ClearPreview(); }
        catch (Exception error) { failures.Add(error); }
        var previewDrain = DrainTexturePreviewsAsync(shutdown: _disposed);
        // Visit marked count inputs before dropping the original source reference; failed owners retain their lease.
        var countDrain = _countInputs.CancelAndDrainAsync();
        var expansionDrain = _expandInputs.CancelAndDrainAsync();
        var countToken = cancellation?.Token ?? CancellationToken.None;
        var thumbnails = _browser.ClearAsync();
        _items.Clear();
        _parentFiles.Clear();
        UpdateUiState();
        SetScanIndicator(false);
        var readers = Task.WhenAll(_scanTask, ObserveCountCancellationAsync(_countTask, countToken),
            ObserveCountCancellationAsync(countDrain, countToken), previewDrain, _expandTask, expansionDrain, thumbnails);
        try
        {
            await readers;
        }
        catch (Exception error)
        {
            // Preserve independent worker and retirement faults rather than only WhenAll's first awaited cause.
            failures.Add(readers.Exception ?? error);
        }
        finally
        {
            cancellation?.Dispose();
            _scanTask = _countTask = _expandTask = Task.CompletedTask;
        }
        // Scans can still attach failed child inputs to their lifetime until the readers above drain.
        // Transfer only those completed roots, retaining the raw queue across earlier callback failures.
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
        // Capture older failures before any fresh attempt can fail; no same-reset retry of new failures.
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
        try
        {
            await _exportInputs.RetryRetainedInputsAsync();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Texture source retirement failed.", failures);
        }
    }

    /// <summary>Starts observed cleanup for legacy synchronous owners.</summary>
    public void Dispose() => _ = ObserveDisposalAsync();

    /// <summary>Stops admission and retains shutdown until all accepted work has released its sources.</summary>
    /// <returns>The retained shutdown operation; a later call retries failed resource cleanup.</returns>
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

    /// <summary>Observes failures when the synchronous unload event initiates cleanup.</summary>
    /// <returns>Completion after shutdown settles and any failure is written to diagnostics.</returns>
    private async Task ObserveDisposalAsync()
    {
        try
        {
            await DisposeAsync();
        }
        catch (Exception error)
        {
            Trace.TraceError("Texture browser shutdown failed: {0}", error);
        }
    }

    /// <summary>Drains exports and presentation independently before completing the published shutdown task.</summary>
    /// <param name="completion">The marker already visible to reentrant disposal callers.</param>
    /// <returns>Completion after all owners are visited and the shutdown marker receives their combined result.</returns>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        try
        {
            await DisposeCoreAsync();
            completion.TrySetResult();
        }
        catch (Exception error)
        {
            completion.TrySetException(error);
        }
    }

    /// <summary>Attempts source, job and layout retirement while retaining every observed failure.</summary>
    /// <returns>Completion after all cleanup owners are visited.</returns>
    private async Task DisposeCoreAsync()
    {
        _disposed = true;
        Unloaded -= TextureTab_Unloaded;
        Loaded -= TextureTab_Loaded;
        _browser.PreviewRequested -= Browser_PreviewRequested;
        _browser.ChecksChanged -= Browser_ChecksChanged;
        _browser.ContainerActivated -= Browser_ContainerActivated;
        TexturePreview.MipLevelChanged -= TexturePreview_MipLevelChanged;
        TextureOutputFolder.PathChanged -= OutputPathChanged;
        TextureOutputFolder.BrowseRequested -= OutputBrowseRequested;
        List<Exception> failures = [];
        try
        {
            if (_cts is { } cancellation)
            {
                await cancellation.CancelAsync();
            }
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        var exportDrain = _extraction.DisposeAsync();
        try
        {
            await ResetExploreAsync();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        // A reset already in flight may have captured reusable rather than permanent preview drainage.
        if (!_previewShutdownObserved)
        {
            try { await DrainTexturePreviewsAsync(shutdown: true); }
            catch (Exception error) { failures.Add(error); }
        }
        try
        {
            // Reset drains the reusable action first; permanent retirement remains retryable on cleanup failure.
            await _countInputs.DisposeAsync();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        try
        {
            await _expandInputs.DisposeAsync();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        try
        {
            await exportDrain;
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        try
        {
            // The outer action has drained, so its input reporter remains live through source release.
            await _exportInputs.DisposeAsync();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        try { _exportStatus?.Dispose(); }
        catch (Exception error) { failures.Add(error); }
        try { await _browser.DisposeAsync(); }
        catch (Exception error) { failures.Add(error); }
        // Shared closes layout admission before fallible cleanup; preserve its first failure on retries.
        if (!_layoutDisposalAttempted)
        {
            _layoutDisposalAttempted = true;
            try { TextureWorkspace.Dispose(); }
            catch (Exception error) { _layoutDisposalFailure = error; }
        }
        if (_layoutDisposalFailure is { } layoutFailure)
        {
            failures.Add(layoutFailure);
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Texture browser shutdown failed.", failures);
        }
    }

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

    /// <summary>Loads the shared Explore source using the existing native scan and preview pipeline.</summary>
    /// <param name="path">The folder supplied by the legacy registration signature.</param>
    /// <returns>The generation-aware loader's task; path-only dispatch cannot admit source reads.</returns>
    internal Task LoadExploreFolderAsync(string path) => LoadExploreFolderAsync(path, null);

    /// <summary>Scans a folder while retaining the window's exact source generation.</summary>
    /// <param name="path">The folder represented by the supplied snapshot.</param>
    /// <param name="snapshot">The required window-owned snapshot, never a newly opened parallel source.</param>
    /// <returns>Completion after scan results are accepted or the source is canceled.</returns>
    /// <exception cref="ArgumentNullException">The caller did not supply the owning source snapshot.</exception>
    internal async Task LoadExploreFolderAsync(string path, BrowserSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await ResetExploreAsync();
        if (_disposed || snapshot.CancellationToken.IsCancellationRequested)
        {
            return;
        }
        _inputDir = path;
        InputPathText.Text = _inputDir;
        DefaultOutputToInput(path);
        var source = new ExploreSourceLifetime(snapshot);
        _source = source;
        _scanTask = RunScan(
            Path.GetFileName(path),
            (progress, token) => TextureTabFileScanner.ScanDirectory(path, source, progress, token),
            "Status.TextureScanFilesProbed", source);
        await _scanTask;
    }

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

    /// <summary>Loads the shared Explore source using the existing native scan and preview pipeline.</summary>
    /// <param name="path">The archive supplied by the legacy registration signature.</param>
    /// <returns>The generation-aware loader's task; path-only dispatch cannot admit source reads.</returns>
    internal Task LoadExploreArchiveAsync(string path) => LoadExploreArchiveAsync(path, null);

    /// <summary>Scans the already opened archive and retains nested owners through dependent work.</summary>
    /// <param name="path">The archive represented by the supplied snapshot.</param>
    /// <param name="snapshot">The matching window-owned source generation.</param>
    /// <returns>Completion after scan results are accepted or the source is canceled.</returns>
    /// <exception cref="ArgumentNullException">The caller did not supply the owning source snapshot.</exception>
    internal async Task LoadExploreArchiveAsync(string path, BrowserSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await ResetExploreAsync();
        if (_disposed || snapshot.CancellationToken.IsCancellationRequested)
        {
            return;
        }
        _inputDir = Path.GetDirectoryName(path) ?? "";
        InputPathText.Text = path;
        if (_inputDir.Length > 0)
        {
            DefaultOutputToInput(_inputDir);
        }

        var source = new ExploreSourceLifetime(snapshot);
        _source = source;
        _scanTask = RunScan(
            Path.GetFileName(path),
            (progress, token) => TextureTabFileScanner.ScanArchive(path, source, progress, token),
            "Status.TextureScanArchiveEntries", source);
        await _scanTask;
    }

    /// <summary>
    ///     Enumerates and probes off-thread, then publishes accepted results only to the current source generation.
    /// </summary>
    /// <param name="sourceName">The original source name retained as a localized scan-message argument.</param>
    /// <param name="scan">The format-aware scanner running under the retained source lifetime.</param>
    /// <param name="progressResourceKey">The complete folder or archive progress message accepting source name and count.</param>
    /// <param name="source">The generation retaining archive owners throughout scan and follow-up reads.</param>
    /// <returns>Completion after initial results are published or cancellation/failure is observed.</returns>
    private async Task RunScan(
        string sourceName,
        Func<IProgress<int>, CancellationToken, TextureTabFileScanner.ScanResult> scan,
        string progressResourceKey, ExploreSourceLifetime source)
    {
        // Keep failure reporting independent of worker cancellation; source identity rejects stale scans.
        var status = _status?.WithStatusAuthority(() => IsCurrent(source), token: CancellationToken.None);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(source.Snapshot.CancellationToken);
        _scanCts = cts;
        var token = cts.Token;

        _items.Clear();
        _parentFiles.Clear();
        UpdateUiState();
        SetScanIndicator(true, "Status.TextureScanStarted", status, sourceName);

        try
        {
            var progress = new Progress<int>(count =>
            {
                if (IsCurrent(source) && !token.IsCancellationRequested)
                {
                    SetScanIndicator(true, progressResourceKey, status, sourceName, count);
                }
            });

            var result = await Task.Run(() => scan(progress, token), token);
            if (!IsCurrent(source) || token.IsCancellationRequested)
            {
                return;
            }

            if (result.Unsupported.Count > 0)
            {
                var proceed = await ScanSummaryDialog.ShowIfNeeded(
                    XamlRoot, result.Supported.Count, result.Unsupported, token);
                if (!proceed || !IsCurrent(source) || token.IsCancellationRequested)
                {
                    return;
                }
            }

            source.CompleteScan();
            _sourceReady = true;
            foreach (var entry in result.Supported)
            {
                _parentFiles.Add(entry);
                _items.Add(entry);
            }
            await _browser.ReplaceItemsAsync(_parentFiles, source);
            if (!IsCurrent(source) || token.IsCancellationRequested)
            {
                return;
            }

            if (result.Supported.Count == 0)
            {
                status?.SetStatusResource("Status.TextureScanEmpty");
            }
            else
            {
                status?.SetStatusResource("Status.TextureScanCompleted", result.Supported.Count);
            }

            UpdateUiState();
            _countTask = RunCountEnumerationAsync(source, token);
            _ = PopulateAfterCountAsync(_countTask, source, token);
        }
        catch (Exception ex)
        {
            // Parallel workers have drained. Preserve marked input before cancellation or status normalization.
            var pending = TextureSourceDecoding.GetInputRetirement(ex);
            if (pending is not null)
            {
                source.RetainFailedInput(pending);
            }
            if ((ex is not OperationCanceledException || pending is not null) && IsCurrent(source))
            {
                status?.SetStatusResource("Status.TextureScanFailed", ex.Message);
            }
        }
        finally
        {
            if (IsCurrent(source))
            {
                SetScanIndicator(false);
            }

            // This cancellation owner also governs counting and preview work until source retirement.
        }
    }

    /// <summary>Updates scan presentation while reporting through the scan's captured authority.</summary>
    /// <param name="scanning">Whether the existing native scan indicator is active.</param>
    /// <param name="statusResourceKey">The complete localized scan-message key; omitted when clearing the indicator.</param>
    /// <param name="status">Captured scan authority; omitted when only clearing the indicator.</param>
    /// <param name="arguments">Original source name and optional count retained for live message formatting.</param>
    private void SetScanIndicator(bool scanning, string statusResourceKey = "",
        ScopedWindowWorkflowServices? status = null, params object?[] arguments)
    {
        ScanProgressRing.IsActive = scanning;
        ScanProgressRing.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        if (scanning && statusResourceKey.Length > 0)
        {
            status?.SetStatusResource(statusResourceKey, arguments);
        }
    }

    /// <summary>Rejects queued presentation from a replaced or closing source.</summary>
    /// <param name="source">The retained generation captured before the work was scheduled.</param>
    /// <returns>Whether that exact generation still owns this pane and has not been canceled.</returns>
    private bool IsCurrent(ExploreSourceLifetime source) => !_disposed && ReferenceEquals(_source, source) &&
        !source.Snapshot.CancellationToken.IsCancellationRequested;

    /// <summary>Counts off-thread while retaining the original source after any failed PVR cursor cleanup.</summary>
    /// <param name="source">The retained source whose entries and independent cleanup lease are captured at admission.</param>
    /// <param name="token">Cancels discovery when its source is retired.</param>
    /// <returns>The tracked completion after bounded workers finish; cancellation and marked cleanup remain observable.</returns>
    /// <remarks>Ordinary malformed files retain a zero count. No encoded PVR array is required; decoded surfaces remain allocated.</remarks>
    private Task RunCountEnumerationAsync(ExploreSourceLifetime source, CancellationToken token)
    {
        var entries = _parentFiles.ToList();
        var dispatcher = DispatcherQueue;
        return _countInputs.RunTrackedAsync(source.AcquireLease, () =>
        {
            var captureInputFailure = _countInputs.CaptureInputFailure();
            return Task.Run(() =>
            {
                // Counting parses every file, so it parallelizes; UI updates flush in
                // batches instead of one dispatcher hop per file.
                var pendingUpdates = new ConcurrentQueue<(PsxFileEntry Entry, int Count)>();

                // Queue the completed count batch only for the still-current source generation.
                void Flush()
                {
                    if (pendingUpdates.IsEmpty)
                    {
                        return;
                    }

                    var batch = new List<(PsxFileEntry Entry, int Count)>();
                    while (pendingUpdates.TryDequeue(out var update))
                    {
                        batch.Add(update);
                    }

                    dispatcher.TryEnqueue(() =>
                    {
                        if (!IsCurrent(source) || token.IsCancellationRequested)
                        {
                            return;
                        }
                        foreach (var (entry, count) in batch)
                        {
                            entry.TextureCount = count;
                            entry.HasTextures = count > 0;
                        }
                    });
                }

                var processed = 0;
                Parallel.ForEach(
                    entries,
                    new ParallelOptions { MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 4), CancellationToken = token },
                    entry =>
                    {
                        int count;
                        try
                        {
                            count = TextureTabTextureOperations.CountTextures(entry.Source, entry.Format, token);
                        }
                        catch (Exception error)
                        {
                            // Capture before Parallel cancellation normalization can replace the marked original exception.
                            captureInputFailure(error);
                            if (TextureSourceDecoding.GetInputRetirement(error) is not null)
                            {
                                // A marked cancellation must fault, preserving its cleanup cause rather than becoming a bare canceled task.
                                throw new AggregateException("Texture count input cleanup failed.", error);
                            }
                            if (error is OperationCanceledException)
                            {
                                throw;
                            }
                            count = 0;
                        }

                        token.ThrowIfCancellationRequested();
                        pendingUpdates.Enqueue((entry, count));
                        if (Interlocked.Increment(ref processed) % 64 == 0)
                        {
                            Flush();
                        }
                    });

                token.ThrowIfCancellationRequested();
                Flush();
            }, token);
        });
    }

    /// <summary>Observes expected source cancellation only at retirement, preserving every cleanup fault.</summary>
    /// <param name="task">The exact tracked count or its source-last reusable retirement attempt.</param>
    /// <param name="token">The original source cancellation token, captured before its owner is disposed.</param>
    /// <returns>Completion when the task succeeds or solely reports the expected canceled source.</returns>
    /// <remarks>Marked decoder cancellation is faulted with its original cause and therefore cannot enter this catch.</remarks>
    private static async Task ObserveCountCancellationAsync(Task task, CancellationToken token)
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException error) when (token.IsCancellationRequested && error.CancellationToken == token)
        {
            // Replacement requested this cancellation; the count owner has already retained any failed input cleanup.
        }
    }

    /// <summary>Updates extraction admission for typed or picked destinations without changing an active job.</summary>
    /// <param name="sender">The retained shared output control.</param>
    /// <param name="e">The shared notification for the current path value.</param>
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

    /// <summary>Uses Shared picker admission for an independent output, accepting source changes while the pane remains alive.</summary>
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
            var path = await TextureOutputFolder.PickAsync(() => status.PickFolderAsync(), () => !_disposed);
            if (path is null || _disposed)
            {
                return;
            }
            // Selecting the current automatic path is still an explicit destination choice.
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

    /// <summary>Uses the original automatic destination until the user edits or explicitly chooses an output.</summary>
    /// <param name="dir">The accepted input-derived default.</param>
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
            TextureOutputFolder.Path = dir;
        }
        finally
        {
            _settingDefaultOutput = previous;
        }
        UpdateUiState();
    }

    private void UpdateUiState()
    {
        var hasFiles = _parentFiles.Count > 0;
        var hasOutput = !string.IsNullOrWhiteSpace(TextureOutputFolder.Path);

        EmptyStatePanel.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;
        FileListCard.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        var busy = _extraction?.IsBusy == true;
        ExtractButton.IsEnabled = !_disposed && _sourceReady && hasFiles && hasOutput && !busy;
        ExtractCheckedButton.IsEnabled = !_disposed && _sourceReady && hasOutput && !busy && _browser.CheckedCount > 0;
        ExtractButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Toggles cached children or starts source-bound standard-image discovery without blocking the UI.</summary>
    /// <param name="sender">The expander retaining its original parent row.</param>
    /// <param name="e">The native click notification.</param>
    private void ExpandCollapse_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || !_sourceReady || sender is not Button { Tag: PsxFileEntry parent })
        {
            return;
        }

        if (!parent.IsExpandable)
        {
            return;
        }

        if (parent.IsExpanded)
        {
            CollapseEntry(parent);
        }
        else
        {
            ExpandEntry(parent);
        }
    }

    /// <summary>Discovers one standard image off the UI thread while retaining its exact original input.</summary>
    /// <param name="source">The active source captured before native row state can reenter.</param>
    /// <param name="parent">The original parent whose expanded state represents the current insertion request.</param>
    /// <param name="token">The captured source token; collapse changes presentation intent without aborting shared cleanup.</param>
    /// <returns>Completion after worker discovery and still-current cached-child publication.</returns>
    private async Task ExpandStandardImageAsync(ExploreSourceLifetime source, PsxFileEntry parent, CancellationToken token)
    {
        Exception? failure = null;
        try
        {
            parent.IsExpanded = true;
            await _expandInputs.RunAsync(source.AcquireLease, async () =>
            {
                var captureInputFailure = _expandInputs.CaptureInputFailure();
                await Task.Run(() => EnsureChildren(parent, captureInputFailure, token), token);
                if (!IsCurrent(source) || token.IsCancellationRequested || !parent.IsExpanded
                    || !_parentFiles.Contains(parent))
                {
                    return;
                }
                // Stop treating later clicks as pending before publishing these cached children exactly once.
                _expandingImageSource = null;
                _expandingImageParent = null;
                parent.IsExpanded = false;
                ExpandEntry(parent);
            });
        }
        catch (Exception error) { failure = error; }
        if (ReferenceEquals(_expandingImageSource, source) && ReferenceEquals(_expandingImageParent, parent))
        {
            // Clear borrowed identity before fallible native notifications or a reentrant replacement request.
            _expandingImageSource = null;
            _expandingImageParent = null;
            try
            {
                if (IsCurrent(source) && parent.CachedChildren is null && _parentFiles.Contains(parent))
                {
                    parent.IsExpanded = false;
                }
            }
            catch (Exception cleanup)
            {
                failure = failure is null ? cleanup : new AggregateException(failure, cleanup);
            }
        }
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
    }

    private void ExpandEntry(PsxFileEntry parent)
    {
        var parentIndex = _items.IndexOf(parent);
        if (parentIndex < 0 || parent.IsExpanded)
        {
            return;
        }

        if (parent.Format == TextureFileFormat.StandardImage && _source is { } currentSource
            && IsCurrent(currentSource) && ReferenceEquals(_expandingImageSource, currentSource)
            && ReferenceEquals(_expandingImageParent, parent))
        {
            // The worker may already have cached children; renew intent without publishing them a second time.
            parent.IsExpanded = true;
            return;
        }
        if (parent.Format == TextureFileFormat.StandardImage && parent.CachedChildren is null)
        {
            if (_source is not { } source || !IsCurrent(source) || !_parentFiles.Contains(parent)
                || _scanCts is not { } cancellation)
            {
                return;
            }
            if (_expandingImageParent is not null || !_expandTask.IsCompleted || _expandInputs.IsBusy)
            {
                return;
            }
            var token = cancellation.Token;
            _expandingImageSource = source;
            _expandingImageParent = parent;
            _expandTask = ExpandStandardImageAsync(source, parent, token);
            return;
        }

        EnsureChildren(parent, token: CancellationToken.None);
        if (parent.CachedChildren!.Count == 1)
        {
            // Single-texture file discovered on first expand (count enumeration
            // may not have landed yet): flatten it — the row previews directly —
            // instead of inserting a one-child sublist.
            parent.TextureCount = 1;
            return;
        }

        parent.IsExpanded = true;
        for (var i = 0; i < parent.CachedChildren.Count; i++)
        {
            _items.Insert(parentIndex + 1 + i, parent.CachedChildren[i]);
        }
        _browser.Refresh();
    }

    private void CollapseEntry(PsxFileEntry parent)
    {
        var parentIndex = _items.IndexOf(parent);
        if (parentIndex < 0 || !parent.IsExpanded)
        {
            return;
        }

        _expansionRevision++;
        parent.IsExpanded = false;
        var removeIndex = parentIndex + 1;
        while (removeIndex < _items.Count && _items[removeIndex].IsChildEntry)
        {
            _items.RemoveAt(removeIndex);
        }
        _browser.Refresh();
    }

    /// <summary>Retains lazy-child failure behavior while standard images and selected PVR reads use their admitted input owner.</summary>
    /// <param name="parent">The exact parent whose child cache is populated once.</param>
    /// <param name="captureInputFailure">The admitted preview or expansion callback, called before streamed errors become empty children.</param>
    /// <param name="token">The source or selected-preview token; other format expansion keeps its existing parser policy.</param>
    /// <exception cref="OperationCanceledException">Admitted streamed preparation is canceled; the original marked error remains captured.</exception>
    /// <remarks>Standard images always stream; ordinary PVR and other format parsing remain unchanged. Requested
    /// streamed cancellation leaves the cache unset so a later current request can retry without stale publication.</remarks>
    private static void EnsureChildren(PsxFileEntry parent, Action<Exception>? captureInputFailure = null,
        CancellationToken token = default)
    {
        if (parent.CachedChildren != null)
        {
            return;
        }

        try
        {
            var streamed = parent.Format == TextureFileFormat.StandardImage
                || parent.Format == TextureFileFormat.Pvr && captureInputFailure is not null;
            var children = streamed
                ? TextureTabTextureOperations.EnumerateSelectedChildren(parent, token)
                : TextureTabTextureOperations.EnumerateChildren(parent);
            if (parent.Format == TextureFileFormat.StandardImage)
            {
                token.ThrowIfCancellationRequested();
            }
            parent.CachedChildren = children;
        }
        catch (OperationCanceledException error) when ((parent.Format is TextureFileFormat.Pvr or TextureFileFormat.StandardImage)
            && captureInputFailure is not null && token.IsCancellationRequested)
        {
            captureInputFailure(error);
            throw;
        }
        catch (Exception error)
        {
            if (parent.Format is TextureFileFormat.Pvr or TextureFileFormat.StandardImage)
            {
                captureInputFailure?.Invoke(error);
            }
            parent.CachedChildren = [];
        }
    }

    /// <summary>Opens a container so the browser shows only its textures; the location bar returns to the source.</summary>
    /// <param name="sender">The texture browser.</param>
    /// <param name="parent">The container that was double-clicked or opened with Enter.</param>
    /// <remarks>A single picture and a container with one texture preview directly and have nothing to open.</remarks>
    private void Browser_ContainerActivated(object? sender, PsxFileEntry parent)
    {
        if (_disposed || !_sourceReady || !parent.IsExpandable || !_parentFiles.Contains(parent))
        {
            return;
        }
        if (parent.CachedChildren is null)
        {
            if (parent.Format == TextureFileFormat.StandardImage)
            {
                return;
            }
            EnsureChildren(parent, token: CancellationToken.None);
        }
        _browser.SetScope(parent);
    }

    /// <summary>Lists every container's textures once counting has finished, so no row needs a click to populate.</summary>
    /// <param name="count">The source's tracked count pass, whose outcome its own owner observes.</param>
    /// <param name="source">The generation that was counted.</param>
    /// <param name="token">That generation's cancellation token.</param>
    /// <returns>Completion after the retained expansion has been started, or skipped for a retired or busy source.</returns>
    /// <remarks>The count's last batch is queued to this thread before the count completes, so it lands first.</remarks>
    private async Task PopulateAfterCountAsync(Task count, ExploreSourceLifetime source, CancellationToken token)
    {
        try
        {
            await count;
        }
        catch (Exception)
        {
            // The count's owner reports its failure or cancellation at retirement.
            return;
        }
        if (!IsCurrent(source) || token.IsCancellationRequested || !_sourceReady || !_expandTask.IsCompleted
            || _expandInputs.IsBusy || _expandingImageParent is not null)
        {
            return;
        }
        _expandTask = ExpandAllAsync(source, token);
    }

    /// <summary>Starts one retained expansion operation for the active source.</summary>
    /// <param name="sender">The native expand-all command.</param>
    /// <param name="e">The routed command notification.</param>
    private void ExpandAll_Click(object sender, RoutedEventArgs e)
    {
        if (_source is not { } source || !IsCurrent(source) || !_sourceReady || !_expandTask.IsCompleted
            || _expandInputs.IsBusy || _expandingImageParent is not null)
        {
            return;
        }
        _expandTask = ExpandAllAsync(source, _scanCts!.Token);
    }

    /// <summary>Retains and drains lazy expansion before source retirement.</summary>
    /// <param name="source">The generation whose parent rows are expanded.</param>
    /// <param name="token">Cancels further parsing when that generation is replaced.</param>
    /// <returns>Completion after discovered children are published to the still-current source.</returns>
    private async Task ExpandAllAsync(ExploreSourceLifetime source, CancellationToken token)
    {
        var revision = ++_expansionRevision;
        var parents = _parentFiles.Where(p => p.HasTextures).ToList();
        var discoveryCompleted = false;
        try
        {
            await _expandInputs.RunAsync(source.AcquireLease, async () =>
            {
                var captureInputFailure = _expandInputs.CaptureInputFailure();
                await Task.Run(() =>
                {
                    foreach (var parent in parents)
                    {
                        token.ThrowIfCancellationRequested();
                        EnsureChildren(parent, parent.Format == TextureFileFormat.StandardImage ? captureInputFailure : null, token);
                    }
                }, token);
                discoveryCompleted = true;
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }

        if (!discoveryCompleted || !IsCurrent(source) || token.IsCancellationRequested || revision != _expansionRevision)
        {
            return;
        }
        _items.Clear();
        foreach (var parent in _parentFiles)
        {
            if (!IsCurrent(source) || token.IsCancellationRequested || revision != _expansionRevision)
            {
                return;
            }
            _items.Add(parent);
            if (!parent.HasTextures || parent.CachedChildren is not { Count: > 1 } children)
            {
                continue;
            }

            parent.IsExpanded = true;
            foreach (var child in children)
            {
                if (!IsCurrent(source) || token.IsCancellationRequested || revision != _expansionRevision)
                {
                    return;
                }
                _items.Add(child);
            }
        }
        _browser.Refresh();
    }

    private void CollapseAll_Click(object sender, RoutedEventArgs e)
    {
        if (_parentFiles.Count == 0)
        {
            return;
        }

        _expansionRevision++;
        foreach (var parent in _parentFiles)
        {
            parent.IsExpanded = false;
        }

        _items.Clear();
        foreach (var parent in _parentFiles)
        {
            _items.Add(parent);
        }
        _browser.Refresh();
    }

    /// <summary>Admits extraction through the retained coordinator, which observes failures and restores controls.</summary>
    /// <param name="sender">The native extraction command.</param>
    /// <param name="e">The routed command notification.</param>
    private async void ExtractButton_Click(object sender, RoutedEventArgs e) =>
        await RunExtractionAsync(false);

    /// <summary>Extracts only checked original containers; child focus is exclusively a preview choice.</summary>
    private async void ExtractChecked_Click(object sender, RoutedEventArgs e) =>
        await RunExtractionAsync(true);

    /// <summary>Captures one export's status before the existing coordinator admits asynchronous work.</summary>
    /// <param name="checkedOnly">Whether to export only checked original containers.</param>
    /// <returns>The existing complete export action, including its original failure callback.</returns>
    private Task RunExtractionAsync(bool checkedOnly)
    {
        if (_disposed || _extraction.IsBusy)
        {
            return Task.CompletedTask;
        }
        var revision = ++_extractionStatusRevision;
        // Accepted exports keep their original source lease after Explore replaces its browsing source.
        var status = _paneStatus?.WithStatusAuthority(() => !_disposed && revision == _extractionStatusRevision, token: CancellationToken.None);
        _extractionStatus = status;
        return _extraction.RunAsync(() => ExtractAsync(checkedOnly, status));
    }

    /// <summary>Captures export inputs once and drains every worker before releasing its source lease.</summary>
    /// <param name="checkedOnly">Uses the exact checked containers; false retains the legacy extract-all behavior.</param>
    /// <param name="status">The immutable status authority captured for this admitted export.</param>
    /// <returns>Completion after all admitted outputs settle, including partial failures or cancellation.</returns>
    private async Task ExtractAsync(bool checkedOnly, ScopedWindowWorkflowServices? status)
    {
        if (_disposed || _source is not { } source || !IsCurrent(source) || !_sourceReady || _parentFiles.Count == 0)
        {
            return;
        }
        if (!TextureOutputFolder.TryCapturePath(out var outputDir) || outputDir is null)
        {
            return;
        }

        var entries = checkedOnly ? _browser.CaptureChecked().ToList() : _parentFiles.ToList();
        if (entries.Count == 0)
        {
            return;
        }
        var createSubDirs = CreateSubDirsCheckbox.IsChecked == true;
        var writeDds = WriteDdsCheckbox.IsChecked == true;
        var writeMipAtlas = WriteMipAtlasCheckbox.IsChecked == true;
        await _exportInputs.RetryRetainedInputsAsync();
        if (!IsCurrent(source) || !_sourceReady)
        {
            return;
        }

        var imageOutputs = entries.Where(entry => entry.Format is TextureFileFormat.StandardImage
                or TextureFileFormat.InfospaceImages or TextureFileFormat.GbcImages or TextureFileFormat.Thps4J2MeSprites)
            .Select(entry => ImageOutputPath(entry, outputDir, createSubDirs));
        if (imageOutputs.GroupBy(path => path, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
        {
            status?.SetStatus(
                "Image output names overlap. Enable Create Subdirectories or select a narrower input folder.");
            return;
        }

        var exportStatus = _exportStatus
            ?? throw new InvalidOperationException("Configure texture window services before extraction.");
        var progressStatus = status
            ?? throw new InvalidOperationException("Configure texture window services before extraction.");
        var presentationRevision = _extractionStatusRevision;
        _presentedExtractionRevision = presentationRevision;
        using var cts = new CancellationTokenSource();
        foreach (var file in entries)
        {
            file.TextureCount = 0;
            file.ExtractedCount = 0;
            file.Status = ExtractionStatus.Pending;
        }

        ExtractButton.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Visible;

        using var scope = progressStatus.BeginProgressResource("Progress.TextureExtracting");

        var stopwatch = Stopwatch.StartNew();
        var filesProcessed = 0;
        var failures = 0;
        var totalFiles = entries.Count;
        var token = cts.Token;
        var dispatcher = DispatcherQueue;
        var requests = entries.Select(entry => new TextureExtractionRequest(
            entry.Source, entry.FileName, entry.RelativePath, entry.Format, outputDir,
            createSubDirs, writeDds, writeMipAtlas)).ToArray();
        IReadOnlyList<SequentialOperationItemResult<TextureExtractionRequest, TextureExtractionAttempt>> completed = [];
        Exception? operationFailure = null;
        List<Exception> presentationFailures = [];
        long nativeRevision = 0;
        var workerStarted = false;
        _reportedExportInputFailure = null;
        await _exportInputs.RunAsync(source.AcquireLease, async () =>
        {
            var captureInputFailure = _exportInputs.CaptureInputFailure();
            workerStarted = true;
            try
            {
                _cts = cts;
                nativeRevision = exportStatus.Begin(totalFiles, presentationFailures.Add);
                try
                {
                    if (CanPresentExport(source, presentationRevision))
                    {
                        ApplyExportPresentation(source, presentationRevision,
                            () => ExtractionStatusText.Visibility = Visibility.Visible);
                    }
                    else
                    {
                        // Source replacement may reenter native setup; the accepted export keeps its lease.
                        exportStatus.Clear();
                    }
                }
                catch (Exception error) { presentationFailures.Add(error); }
                var request = new ParallelOperationRequest<TextureExtractionRequest, TextureExtractionAttempt>(requests,
                    Math.Min(Environment.ProcessorCount, 4),
                    starting: (index, _) => dispatcher.TryEnqueue(() =>
                    {
                        if (IsCurrent(source) && ReferenceEquals(_cts, cts))
                        {
                            entries[index].Status = ExtractionStatus.Processing;
                        }
                    }),
                    completed: item =>
                    {
                        // Shared records this exact occurrence before logging or queued observers can fail.
                        var entry = entries[item.Index];
                        if (item.Result.Failure is { } itemFailure)
                        {
                            captureInputFailure(itemFailure);
                            Trace.TraceError("Texture export failed for {0}: {1}", entry.RelativePath, itemFailure);
                        }
                        dispatcher.TryEnqueue(() =>
                        {
                            if (IsCurrent(source) && ReferenceEquals(_cts, cts))
                            {
                                ApplyExtractionResult(entry, item.Result.Result);
                            }
                        });
                    },
                    progress: processed =>
                    {
                        scope.Report(processed, totalFiles);
                        exportStatus.Report(nativeRevision, processed);
                    });
                var result = await ApplicationOperations.Create()
                    .ExecuteAsync<ParallelOperationRequest<TextureExtractionRequest, TextureExtractionAttempt>,
                        ParallelOperationResult<TextureExtractionRequest, TextureExtractionAttempt>>(
                        TextureExtractionOperations.ParallelBatchId, request, token);
                completed = result.Results;
                filesProcessed = result.ProcessedCount;
                failures = completed.Count(item => !item.Result.Result.Success && !item.Result.Result.Skipped);
                if (result.ExecutionFailure is { } executionFailure)
                {
                    ExceptionDispatchInfo.Throw(executionFailure);
                }
            }
            catch (OperationCanceledException error) when (token.IsCancellationRequested)
            {
                captureInputFailure(error);
                // Completed outputs remain; the captured source lease is released after all workers stop.
            }
            catch (Exception error)
            {
                captureInputFailure(error);
                operationFailure = error;
            }
            finally
            {
                if (ReferenceEquals(_cts, cts))
                {
                    _cts = null;
                }
            }
        });
        var inputFailure = _reportedExportInputFailure;
        _reportedExportInputFailure = null;
        if (!workerStarted)
        {
            // Original acquisition failure precedes native job and terminal presentation admission.
            if (inputFailure is not null)
            {
                ExceptionDispatchInfo.Throw(inputFailure);
            }
            return;
        }
        if (inputFailure is not null)
        {
            operationFailure = operationFailure is null
                ? inputFailure
                : new AggregateException("Texture extraction and input cleanup failed.", operationFailure, inputFailure);
        }
        if (IsCurrent(source))
        {
            var currentRows = new HashSet<PsxFileEntry>(_parentFiles, ReferenceEqualityComparer.Instance);
            foreach (var terminal in completed)
            {
                if (!IsCurrent(source))
                {
                    break;
                }
                var entry = entries[terminal.Index];
                if (!currentRows.Contains(entry))
                {
                    continue;
                }
                try
                {
                    // The Shared terminal receipt includes returns before observer failure or cancellation.
                    // Source cleanup does not invalidate already confirmed original occurrences.
                    ApplyExtractionResult(entry, terminal.Result.Result);
                }
                catch (Exception error)
                {
                    operationFailure = operationFailure is null
                        ? error
                        : new AggregateException("Texture extraction and result presentation failed.", operationFailure, error);
                }
            }
        }
        var terminalPercent = 0.0;
        if (CanPresentExport(source, presentationRevision))
        {
            try
            {
                terminalPercent = 100.0 * ExtractionProgress.Value / ExtractionProgress.Maximum;
            }
            catch (Exception error) { presentationFailures.Add(error); }
        }
        var outcome = OperationJobOutcome.Completed;
        if (operationFailure is not null || presentationFailures.Count > 0)
        {
            outcome = OperationJobOutcome.Faulted;
        }
        else if (token.IsCancellationRequested)
        {
            outcome = OperationJobOutcome.Canceled;
        }
        try
        {
            // Recorded occurrences remain authoritative even if logging failed before progress advanced.
            exportStatus.Complete(nativeRevision, completed.Count,
                completed.Count(item => item.Result.Result is { Success: true, Skipped: false }), outcome,
                operationFailure?.Message ?? presentationFailures.FirstOrDefault()?.Message);
        }
        catch (Exception error) { presentationFailures.Add(error); }
        try
        {
            // Shared uses item counts and hides terminal progress. Preserve Texture's visible percentage.
            var normalCompletion = operationFailure is null && presentationFailures.Count == 0 && !token.IsCancellationRequested;
            ApplyExportPresentation(source, presentationRevision, () => ExtractionProgress.Maximum = 100);
            ApplyExportPresentation(source, presentationRevision,
                () => ExtractionProgress.Value = normalCompletion ? 100 : terminalPercent);
            ApplyExportPresentation(source, presentationRevision, () => ExtractionProgress.Visibility = Visibility.Visible);
        }
        catch (Exception error) { presentationFailures.Add(error); }
        if (presentationFailures.Count > 0)
        {
            if (operationFailure is not null)
            {
                presentationFailures.Insert(0, operationFailure);
            }
            operationFailure = presentationFailures.Count == 1 ? presentationFailures[0]
                : new AggregateException("Texture export presentation failed.", presentationFailures);
        }
        if (operationFailure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(operationFailure);
        }
        stopwatch.Stop();
        if (token.IsCancellationRequested)
        {
            status?.SetStatusResource("Status.TextureExtractionCancelled");
        }
        else
        {
            status?.SetStatusResource("Status.TextureExtractionCompleted",
                filesProcessed, failures, stopwatch.Elapsed.TotalSeconds);
        }
    }

    /// <summary>Clears obsolete native progress without canceling the independently leased texture workers.</summary>
    private void ClearExportPresentation()
    {
        _presentedExtractionRevision = null;
        List<Exception> failures = [];
        try { _exportStatus?.Clear(); }
        catch (Exception error) { failures.Add(error); }
        if (!_disposed && _presentedExtractionRevision is null)
        {
            try { ExtractionStatusText.Visibility = Visibility.Collapsed; }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Texture export presentation could not be cleared.", failures);
        }
    }

    /// <summary>Checks original source and display admission before touching borrowed native controls.</summary>
    /// <param name="source">The original source captured by the accepted parallel export.</param>
    /// <param name="revision">The app admission whose inline progress is still displayed.</param>
    /// <returns>Whether this export still owns the displayed progress and caption.</returns>
    private bool CanPresentExport(ExploreSourceLifetime source, long revision) =>
        IsCurrent(source) && _presentedExtractionRevision == revision;

    /// <summary>Rejects source reset or shutdown between individual native property writes.</summary>
    /// <param name="source">The original source retained by the independent export lease.</param>
    /// <param name="revision">The app admission that requested the native update.</param>
    /// <param name="mutation">One property update whose callbacks may reenter source replacement.</param>
    private void ApplyExportPresentation(ExploreSourceLifetime source, long revision, Action mutation)
    {
        if (CanPresentExport(source, revision))
        {
            mutation();
        }
    }

    /// <summary>Publishes one recorded result onto its exact original row without changing checks or preview focus.</summary>
    /// <param name="entry">The exact original occurrence; the caller validates source and action authority.</param>
    /// <param name="result">The unchanged terminal texture counts and flags.</param>
    private static void ApplyExtractionResult(PsxFileEntry entry, TextureExtractionResult result)
    {
        entry.TextureCount = result.TotalTextures;
        entry.ExtractedCount = result.TexturesWritten;
        entry.Status = (result.Skipped, result.Success) switch
        {
            (true, _) => ExtractionStatus.Skipped,
            (_, true) => ExtractionStatus.Done,
            _ => ExtractionStatus.Error
        };
    }

    /// <summary>Requests cancellation while the export coordinator continues to retain and drain its inputs.</summary>
    /// <param name="sender">The native cancel command.</param>
    /// <param name="e">The routed command notification.</param>
    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        var status = _extractionStatus;
        _cts?.Cancel();
        status?.SetStatusResource("Status.TextureExtractionCancelling");
    }

    /// <summary>Starts preview preparation for the focused entry without changing export selection.</summary>
    /// <param name="sender">The retained texture list.</param>
    /// <param name="selected">The original row whose preview focus changed.</param>
    private void Browser_PreviewRequested(object? sender, IListEntry selected)
    {
        if (_source is not { } source || !IsCurrent(source) || !_sourceReady)
        {
            return;
        }
        switch (selected)
        {
            case PsxTextureEntry texture:
                StartTexturePreview(source, texture.Parent, texture);
                return;

            case PsxFileEntry { HasTextures: true } parent:
                // One click on a file: expand it (multi-texture only) and preview
                // its first texture WITHOUT moving the ListView selection —
                // reassigning SelectedItem onto a just-inserted, not-yet-realized
                // container forces a visible re-realize pass over the panel (the
                // whole list flashes) and re-enters this handler. Deferred past
                // this handler: mutating the bound collection while the ListView
                // is still dispatching SelectionChanged makes it regenerate every
                // container; after it unwinds the inserts apply incrementally,
                // same as the chevron path.
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (IsCurrent(source) && _browser.IsFocused(parent))
                    {
                        StartTexturePreview(source, parent, null);
                    }
                });
                return;

            default:
                ClearPreview();
                return;
        }
    }

    /// <summary>Captures the original input before Shared admits one serial, source-bound preview action.</summary>
    /// <param name="source">The current retained source.</param>
    /// <param name="parent">The selected texture container.</param>
    /// <param name="texture">The selected child, or null to discover and preview the first child.</param>
    private void StartTexturePreview(ExploreSourceLifetime source, PsxFileEntry parent, PsxTextureEntry? texture)
    {
        IListEntry selected = texture is null ? parent : texture;
        if (_scanCts is not { } scan || !IsCurrent(source) || !_sourceReady
            || !_parentFiles.Contains(parent) || !_browser.IsFocused(selected))
        {
            return;
        }
        var sourceLifetime = scan.Token;
        var revision = checked(++_previewRevision);
        _previewJobs.Cancel();
        ClearPreviewImages(revision);
        if (!IsCurrentTexturePreview(source, parent, selected, revision, sourceLifetime))
        {
            return;
        }
        MediaInputLease inputLease;
        try { inputLease = source.AcquireLease(); }
        catch (InvalidOperationException) when (!IsCurrent(source) || !_sourceReady)
        {
            return;
        }
        catch (OperationCanceledException) when (source.Snapshot.CancellationToken.IsCancellationRequested)
        {
            return;
        }
        _ = RunTexturePreviewAsync(source, parent, texture, selected, revision, inputLease, sourceLifetime);
    }

    /// <summary>Transfers the captured lease before preparation and observes failures without publishing after its drain.</summary>
    /// <param name="source">The original retained source, captured before admission.</param>
    /// <param name="parent">The original container whose child discovery may still be needed.</param>
    /// <param name="texture">The exact child, or null for first-child discovery.</param>
    /// <param name="selected">The original focused parent or child, independent of discovered children.</param>
    /// <param name="revision">The selection revision captured before native controls can reenter.</param>
    /// <param name="inputLease">The original lease retained by the ordered preview-input adapter through admission or rejected cleanup.</param>
    /// <param name="sourceLifetime">The original scan lifetime, also governing never-started queued work.</param>
    /// <returns>Completion after accepted work and initial input cleanup, or rejected input retirement.</returns>
    private async Task RunTexturePreviewAsync(ExploreSourceLifetime source, PsxFileEntry parent,
        PsxTextureEntry? texture, IListEntry selected, long revision, MediaInputLease inputLease,
        CancellationToken sourceLifetime)
    {
        var inputOwner = new PvrPreviewInput(inputLease);
        try
        {
            await _previewJobs.RunOwnedRetainedOnContextAsync(
                token => LoadTexturePreviewAsync(source, parent, texture, selected, revision, inputOwner.CaptureFailure, token),
                inputOwner, sourceLifetime);
        }
        catch (Exception error)
        {
            // Accepted action errors are projected inside the serial slot; cleanup and scheduler faults stay observable.
            Trace.TraceError("Texture preview preparation or input retirement failed: {0}", error);
        }
    }

    /// <summary>Decodes and publishes one current preview while Shared retains its input and serial worker slot.</summary>
    /// <param name="source">The retained source generation.</param>
    /// <param name="parent">The selected container.</param>
    /// <param name="texture">An explicit child or null for first-child discovery.</param>
    /// <param name="selected">The exact parent or child that originally owned preview focus.</param>
    /// <param name="revision">The selection revision used to reject reentrant or superseded publication.</param>
    /// <param name="token">Shared's source-linked selection token.</param>
    /// <param name="captureInputFailure">Retains original marked cursor/snapshot failures before cancellation or display normalization.</param>
    /// <returns>Completion after discovery, decoding, publication and accepted channel conversion settle.</returns>
    private async Task LoadTexturePreviewAsync(ExploreSourceLifetime source, PsxFileEntry parent,
        PsxTextureEntry? texture, IListEntry selected, long revision, Action<Exception> captureInputFailure,
        CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (!IsCurrentTexturePreview(source, parent, selected, revision, token))
            {
                return;
            }
            TexturePreview.SetLoading(true);
            if (!IsCurrentTexturePreview(source, parent, selected, revision, token))
            {
                return;
            }
            LiveText.SetValue(PreviewInfoText, TextBlock.TextProperty, "");
            if (!IsCurrentTexturePreview(source, parent, selected, revision, token))
            {
                return;
            }
            if (texture is null)
            {
                await Task.Run(() => EnsureChildren(parent, captureInputFailure, token), token);
                if (!IsCurrentTexturePreview(source, parent, selected, revision, token))
                {
                    return;
                }
                ExpandEntry(parent);
                if (!IsCurrentTexturePreview(source, parent, selected, revision, token))
                {
                    return;
                }
                if (parent.Format == TextureFileFormat.Thps4J2MeSprites)
                {
                    var sheet = await Task.Run(() => Thps4J2MeTextureSet.Open(parent.Source, token), token);
                    if (!IsCurrentTexturePreview(source, parent, selected, revision, token))
                    {
                        return;
                    }
                    if (sheet.Sequences.Count > 0)
                    {
                        _handsetSequences.Show(sheet, source.Snapshot.CancellationToken);
                        return;
                    }
                }
                else if (parent.Format == TextureFileFormat.GbcImages)
                {
                    var clips = await Task.Run(() => GbcThps3SpriteStepSequence.LoadPreviews(parent.Source, token), token);
                    if (!IsCurrentTexturePreview(source, parent, selected, revision, token))
                    {
                        return;
                    }
                    if (clips.Count > 0)
                    {
                        _gbcSequences.Show(parent.Source, clips, source.Snapshot.CancellationToken);
                        return;
                    }
                }
                texture = parent.CachedChildren?.FirstOrDefault();
                if (texture is null)
                {
                    ClearTexturePreviewPresentation(revision);
                    return;
                }
            }
            var paletteLocation = parent.Format is TextureFileFormat.NdsTextureBank or TextureFileFormat.Psx
                ? CreatePaletteLocation(source, parent, texture.Index)
                : null;
            var result = await Task.Run(
                () => TextureTabTextureOperations.GetPreviewImages(
                    parent.Source, texture.Index, parent.Format, paletteLocation, token), token);

            if (!IsCurrentTexturePreview(source, parent, selected, revision, token))
            {
                return;
            }

            if (result is { } preview && preview.Images.Count > 0)
            {
                _previewImages = preview.Images;
                _previewPalette = preview.Palette;
                _previewImagesSource = source;
                TexturePreview.SetSource(preview.Images[0]);
                if (!IsCurrentTexturePreview(source, parent, selected, revision, token))
                {
                    return;
                }
                TexturePreview.SetPalette(preview.Palette);
                if (!IsCurrentTexturePreview(source, parent, selected, revision, token))
                {
                    return;
                }
                TexturePreview.SetMipLevels(preview.Images.Select((image, level) =>
                    new ImageMipOption(level, image.Width, image.Height)));
                if (IsCurrentTexturePreview(source, parent, selected, revision, token))
                {
                    LiveText.SetValue(PreviewInfoText, TextBlock.TextProperty,
                        $"{texture.PaletteType}\n{texture.NameDisplay}"
                        + (texture.AnchorDisplay is { } anchor ? $"\n{anchor}" : ""));
                }
            }
            else
            {
                ClearTexturePreviewPresentation(revision);
                if (IsCurrentTexturePreview(source, parent, selected, revision, token))
                {
                    LiveText.Bind(PreviewInfoText, TextBlock.TextProperty, "Status.TexturePreviewUnavailable");
                }
            }
        }
        catch (OperationCanceledException error) when (token.IsCancellationRequested)
        {
            captureInputFailure(error);
            // The next selection or source owns presentation.
        }
        catch (Exception error)
        {
            captureInputFailure(error);
            if (IsCurrentTexturePreview(source, parent, selected, revision, token))
            {
                ClearTexturePreviewPresentation(revision);
                if (IsCurrentTexturePreview(source, parent, selected, revision, token))
                {
                    LiveText.Bind(PreviewInfoText, TextBlock.TextProperty, "Status.TexturePreviewFailed", error.Message);
                }
            }
        }
        finally
        {
            try
            {
                await TexturePreview.ChannelUpdate;
            }
            finally
            {
                if (IsCurrentTexturePreview(source, parent, selected, revision, token))
                {
                    TexturePreview.SetLoading(false);
                }
            }
        }
    }

    /// <summary>Checks source, original row and selection authority before touching retained preview controls.</summary>
    /// <param name="source">The exact source owner captured before admission.</param>
    /// <param name="parent">The original container that must still belong to this source.</param>
    /// <param name="selected">The parent or child whose retained preview focus admitted the action.</param>
    /// <param name="revision">The generation captured before native presentation can reenter.</param>
    /// <param name="token">The original source token before admission, or Shared selection token afterward.</param>
    /// <returns>Whether all original source and selection authority remains current.</returns>
    private bool IsCurrentTexturePreview(ExploreSourceLifetime source, PsxFileEntry parent, IListEntry selected,
        long revision, CancellationToken token) => revision == _previewRevision && !token.IsCancellationRequested
        && _sourceReady && IsCurrent(source) && _parentFiles.Contains(parent) && _browser.IsFocused(selected);

    /// <summary>Drains preview work and channels, then explicitly retries retained inputs during reset or shutdown.</summary>
    /// <param name="shutdown">Whether Shared permanently closes admission rather than permitting another source.</param>
    /// <returns>Completion after every current cleanup owner is visited, preserving distinct original failures.</returns>
    /// <remarks>Shared's historical shutdown fault is observed once; later attempts freshly drain rejected-input cleanup before explicit retry.</remarks>
    private async Task DrainTexturePreviewsAsync(bool shutdown)
    {
        List<Exception> failures = [];
        try
        {
            if (shutdown && !_previewShutdownObserved)
            {
                await _previewJobs.DisposeAsync();
            }
            else
            {
                // Fresh drainage includes owning rejection cleanup admitted after the original shutdown snapshot.
                await _previewJobs.CancelAndDrainAsync();
            }
        }
        catch (Exception error) { failures.Add(error); }
        finally
        {
            if (shutdown) { _previewShutdownObserved = true; }
        }
        // Mip/channel choices can start work outside preparation; Clear cancels but does not await that worker.
        try { await TexturePreview.ChannelUpdate; }
        catch (Exception error)
        {
            if (!failures.Contains(error, ReferenceEqualityComparer.Instance)) { failures.Add(error); }
        }
        try { await _previewJobs.RetryRetainedInputCleanupAsync(); }
        catch (Exception error)
        {
            if (!failures.Contains(error, ReferenceEqualityComparer.Instance)) { failures.Add(error); }
        }
        if (failures.Count == 0 && _previewJobs.HasRetainedInputs)
        {
            failures.Add(new InvalidOperationException("Texture preview inputs still retain source cleanup."));
        }
        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }
        if (failures.Count > 1)
        {
            throw new AggregateException("Texture preview retirement failed.", failures);
        }
    }

    /// <summary>Retains the actual bank occurrence and source generation without inventing a palette byte extent.</summary>
    /// <param name="source">The still-current source owner used by the same preview continuation.</param>
    /// <param name="parent">The original bank file, including its nested archive ancestry when applicable.</param>
    /// <param name="textureIndex">The original zero-based physical texture record ordinal, independent of name/hash lookup, sorting or filtering.</param>
    /// <returns>Immutable source provenance without retaining a parser, archive handle or additional lease.</returns>
    /// <exception cref="InvalidOperationException">The bank does not belong to an implemented source kind.</exception>
    private static SceneSourceLocation CreatePaletteLocation(ExploreSourceLifetime source, PsxFileEntry parent,
        int textureIndex)
    {
        AssetReference reference;
        if (parent.Source is ArchiveAssetSource archived)
        {
            reference = source.GetReference(archived);
        }
        else if (source.Snapshot.Source is FolderAssetSource folder && parent.Source is FileSystemAssetSource file)
        {
            var path = Path.GetRelativePath(new Uri(folder.Id).LocalPath, file.FileSystemPath);
            reference = new AssetReference(folder.Id, AssetPath.Normalize(path));
        }
        else
        {
            throw new InvalidOperationException("The palette bank has no retained asset occurrence.");
        }
        return new SceneSourceLocation(
            string.Create(CultureInfo.InvariantCulture, $"{source.Snapshot.Generation}:{reference.SourceId}"),
            string.Create(CultureInfo.InvariantCulture, $"texture:{textureIndex}"), assetReference: reference);
    }

    /// <summary>Shows an already decoded authored level while retaining channel, zoom, and pan preferences.</summary>
    /// <param name="sender">The retained shared image control.</param>
    /// <param name="level">The canonical zero-based level selected through the shared control.</param>
    private void TexturePreview_MipLevelChanged(object? sender, int level)
    {
        if (_previewImagesSource is not { } source || !IsCurrent(source) || !_sourceReady ||
            (uint)level >= (uint)_previewImages.Count)
        {
            return;
        }

        TexturePreview.SetSource(_previewImages[level], preserveViewport: true);
        TexturePreview.SetPalette(_previewPalette);
    }

    /// <summary>Releases decoder arrays and authored-level choices without clearing a reentrant newer selection.</summary>
    /// <param name="revision">The selection revision that still owns the immediate clear.</param>
    private void ClearPreviewImages(long revision)
    {
        if (revision != _previewRevision)
        {
            return;
        }
        _previewImages = [];
        _previewPalette = null;
        _previewImagesSource = null;
        _handsetSequences.Clear();
        _gbcSequences.Clear();
        TexturePreview.SetPalette(null);
        if (revision == _previewRevision)
        {
            TexturePreview.SetMipLevels([]);
        }
    }

    /// <summary>Clears one current image and its details without canceling its own accepted preparation.</summary>
    /// <param name="revision">The source-and-selection revision that owns the clear.</param>
    private void ClearTexturePreviewPresentation(long revision)
    {
        ClearPreviewImages(revision);
        if (revision != _previewRevision)
        {
            return;
        }
        TexturePreview.Clear();
        if (revision == _previewRevision)
        {
            LiveText.SetValue(PreviewInfoText, TextBlock.TextProperty, "");
        }
    }

    /// <summary>Cancels outstanding preview preparation and clears its presentation without retiring its source early.</summary>
    private void ClearPreview()
    {
        var revision = checked(++_previewRevision);
        _previewJobs.Cancel();
        ClearTexturePreviewPresentation(revision);
    }

    private void TextureTab_Unloaded(object sender, RoutedEventArgs e)
    {
        Dispose();
    }

    /// <summary>
    ///     Where one image entry's output lands. Each family owns its own naming, and
    ///     an entry with no relative path is named by its file name alone.
    /// </summary>
    /// <param name="entry">The captured input entry with its original relative path.</param>
    /// <param name="outputDir">The destination captured when the user started export.</param>
    /// <param name="subDirectories">The captured directory-layout option.</param>
    /// <returns>The format-specific output name used to detect collisions before starting workers.</returns>
    private static string ImageOutputPath(PsxFileEntry entry, string outputDir, bool subDirectories)
    {
        var relative = string.IsNullOrEmpty(entry.RelativePath) ? entry.FileName : entry.RelativePath;
        if (entry.Format == TextureFileFormat.GbcImages)
        {
            return Core.Formats.Gbc.GbcTextureOutput.GetOutputDirectory(
                outputDir, relative, subDirectories, Core.Formats.Gbc.GbcTextureSourceCache.Get(entry.Source));
        }

        if (entry.Format is TextureFileFormat.InfospaceImages or TextureFileFormat.Thps4J2MeSprites)
        {
            return StandardImagePaths.GetBankDirectory(
                outputDir, relative, subDirectories);
        }

        return Core.Formats.Texture.StandardImagePaths.GetOutputPath(outputDir, relative, subDirectories);
    }

}
