using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Concurrency;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Workflows;
using SharedTable = Slfx77.Multitool.WinUI.Tables.FileTableBehavior;

namespace NeversoftMultitool;

public sealed partial class UnpackTab : UserControl, IDisposable, IAsyncDisposable
{
    private readonly ObservableCollection<UnpackArchiveEntry> _archives = [];
    private readonly BrowserFilterController<UnpackArchiveEntry> _filter = new(SearchFields);
    private bool _filterDisposed;
    private bool _projectionDirty;
    private bool _projectionRefreshQueued;
    private readonly LatestOnlyJob _scans = new(1);
    private readonly OperationCoordinator _operations = new();
    private readonly ExclusiveWorkflowOperation _unpacking;
    private readonly HashSet<Task> _requests = [];
    private ScopedWindowWorkflowServices? _window;
    private ScopedWindowWorkflowServices? _unpackStatus;
    private long _unpackStatusRevision;
    private LocalizationController? _localization;
    private IStringCatalog _catalog = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));
    private IGlobalProgressScope? _activeProgress;
    private Task _unpackTask = Task.CompletedTask;
    private Task? _disposal;
    private long _inputRevision;
    private long _generation;
    private bool _scanning;
    private bool _disposed;
    private string _rootDir = "";

    public UnpackTab()
    {
        InitializeComponent();
        _unpacking = new ExclusiveWorkflowOperation(UpdateUiState, UpdateUiState,
            error => ReportFailure(_unpackStatus, error));
        SharedTable.SetHeader(ArchiveTableHost, ArchiveColumnHeader);
        SharedTable.SetItemsView(ArchiveTableHost, ArchivesListView);
        SharedTable.SetSource(ArchiveTableHost, _filter.VisibleItems);
        UnpackSearchToolbar.SearchChanged += UnpackSearchChanged;
    }

    /// <summary>Searches stable archive paths and type identifiers without consulting extraction status.</summary>
    /// <param name="row">An original archive row whose object identity and job membership remain unchanged.</param>
    /// <returns>The existing finite path and type fields; no archive or filesystem content is read.</returns>
    private static string?[] SearchFields(UnpackArchiveEntry row)
    {
        return [row.FilePath, row.RelativePath, row.ArchiveType];
    }

    /// <summary>Changes displayed membership without changing the complete unpack input or its statistics.</summary>
    /// <param name="sender">The retained shared search toolbar.</param>
    /// <param name="args">The query-change notification.</param>
    private void UnpackSearchChanged(object? sender, EventArgs args)
    {
        if (!_disposed)
        {
            FlushArchiveProjection();
            _filter.SetFilter(UnpackSearchToolbar.Query);
        }
    }

    /// <summary>Coalesces newly discovered rows into one pending low-priority UI projection refresh.</summary>
    /// <remarks>
    /// Repeated discoveries before dispatcher admission only mark the projection dirty. Status updates do not
    /// rebuild search membership. The current source generation fences deferred work after replacement or shutdown.
    /// </remarks>
    private void QueueArchiveProjectionRefresh()
    {
        _projectionDirty = true;
        if (_projectionRefreshQueued || _disposed || _filterDisposed)
        {
            return;
        }

        var generation = _generation;
        var status = WindowServices.WithStatusAuthority(() => IsCurrentGeneration(generation),
            token: CancellationToken.None);
        _projectionRefreshQueued = true;
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!IsCurrentGeneration(generation))
            {
                return;
            }

            _projectionRefreshQueued = false;
            try
            {
                FlushArchiveProjection();
            }
            catch (Exception error)
            {
                ReportFailure(status, error);
            }
        }))
        {
            _projectionRefreshQueued = false;
            FlushArchiveProjection();
        }
    }

    /// <summary>Publishes all current original rows once while retaining the existing query and sorted table.</summary>
    /// <remarks>
    /// Initial scans and terminal replay flush explicitly; a queued refresh then becomes a no-op unless more
    /// archives have appeared. Evaluation copies original row references but never changes extraction order.
    /// </remarks>
    private void FlushArchiveProjection()
    {
        if (_disposed || _filterDisposed || !_projectionDirty)
        {
            return;
        }

        _filter.ReplaceItems(_archives);
        _projectionDirty = false;
    }

    /// <summary>Notifies the window status controller after an existing input or request authority changes.</summary>
    internal Action? StatusAuthorityChanged { get; set; }

    /// <summary>Borrows the existing window's picker, status and language services before admitting unpack requests.</summary>
    /// <param name="window">The owning window's services; this pane never disposes them.</param>
    /// <exception cref="ArgumentNullException">The supplied services are null.</exception>
    /// <exception cref="ObjectDisposedException">Pane retirement has already begun.</exception>
    /// <exception cref="InvalidOperationException">A different window has already configured this pane.</exception>
    /// <remarks>Repeating configuration with the same service instance retains the existing owner and pane state.</remarks>
    internal void ConfigureWindow(ScopedWindowWorkflowServices window)
    {
        ArgumentNullException.ThrowIfNull(window);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (ReferenceEquals(_window, window))
        {
            return;
        }
        if (_window is not null)
        {
            throw new InvalidOperationException("The unpack pane already belongs to another window.");
        }

        _window = window;
        _localization = window.Localization;
        UnpackSearchToolbar.InitializeSearch(_localization);
        _localization.Language.Changed += OnLanguageChanged;
        RefreshLanguage();
    }

    /// <summary>Gets the borrowed services required by this live pane's picker and status callbacks.</summary>
    /// <exception cref="ObjectDisposedException">Pane retirement has begun.</exception>
    /// <exception cref="InvalidOperationException">The owning window has not configured this pane.</exception>
    private ScopedWindowWorkflowServices WindowServices
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _window ?? throw new InvalidOperationException("The unpack pane has no configured window services.");
        }
    }

    /// <summary>Refreshes retained captions when the existing window changes its display language.</summary>
    /// <param name="sender">The borrowed language service.</param>
    /// <param name="args">The synchronous language-change notification.</param>
    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        RefreshLanguage();
    }

    /// <summary>Updates the same rows, numeric statistics and active label without replacing input or unpack work.</summary>
    private void RefreshLanguage()
    {
        if (_disposed || _localization is not { } localization)
        {
            return;
        }

        _catalog = localization.Language.Catalog;
        foreach (var row in _archives)
        {
            row.RefreshLanguage(_catalog);
        }
        UpdateStats();
        _activeProgress?.SetLabel(_catalog.GetString("UnpackBrowser.Progress"));
    }

    /// <summary>Starts shutdown without blocking the UI context needed by pending picker and worker continuations.</summary>
    public void Dispose() => _ = ObserveDisposalAsync();

    /// <summary>Closes admission and drains every picker, scan and complete unpack action.</summary>
    /// <returns>The shared shutdown task, including cancellation or cleanup failures.</returns>
    public ValueTask DisposeAsync()
    {
        if (_disposal is not null)
        {
            return new ValueTask(_disposal);
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _disposal = completion.Task;
        _disposed = true;
        _projectionDirty = false;
        _projectionRefreshQueued = false;
        UnpackSearchToolbar.SearchChanged -= UnpackSearchChanged;
        if (_localization is { } localization)
        {
            localization.Language.Changed -= OnLanguageChanged;
            _localization = null;
        }
        _activeProgress = null;
        _inputRevision++;
        _generation++;
        StatusAuthorityChanged?.Invoke();
        _ = CompleteDisposalAsync(completion);
        return new ValueTask(_disposal);
    }

    /// <summary>Observes the synchronous compatibility API's asynchronous retirement.</summary>
    private async Task ObserveDisposalAsync()
    {
        try { await DisposeAsync(); }
        catch (Exception error) { Trace.TraceError("Unpack pane retirement failed: {0}", error); }
    }

    /// <summary>Attempts all independent drains before reporting retained shutdown failures.</summary>
    /// <param name="completion">The shutdown marker published before callbacks can reenter.</param>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        List<Exception> failures = [];
        var unpackDrain = _unpacking.DisposeAsync().AsTask();
        var scanDrain = _scans.DisposeAsync().AsTask();
        try { _operations.Dispose(); }
        catch (Exception error) { failures.Add(error); }
        var pending = Task.WhenAll(unpackDrain, scanDrain, _unpackTask, Task.WhenAll(_requests.ToArray()));
        try { await pending; }
        catch (Exception error)
        {
            if (pending.Exception is { } aggregate) { failures.AddRange(aggregate.InnerExceptions); }
            else { failures.Add(error); }
        }
        // Release borrowed rows after the existing actions drain, visiting both added owners independently.
        try
        {
            if (!_filterDisposed)
            {
                _filter.ReplaceItems([]);
            }
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        try
        {
            _archives.Clear();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        try
        {
            await UnpackSearchToolbar.DisposeAsync();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        try
        {
            if (!_filterDisposed)
            {
                if (_filter.IsUpdating)
                {
                    throw new InvalidOperationException("The unpack search filter is still updating.");
                }

                // The controller commits disposal before native collection observers can report a failure.
                _filterDisposed = true;
                _filter.Dispose();
            }
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        if (failures.Count > 0)
        {
            completion.TrySetException(new AggregateException("Unpack pane retirement failed.", failures));
        }
        else
        {
            completion.TrySetResult();
        }
    }

    /// <summary>Tracks picker completion and scans only the latest accepted independent input.</summary>
    private async void InputBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }
        var revision = ++_inputRevision;
        // Retained error and cancellation messages use identity, not an operation cancellation token.
        var status = WindowServices.WithStatusAuthority(() => IsCurrentInput(revision), token: CancellationToken.None);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _requests.Add(completion.Task);
        long? acceptedGeneration = null;
        try
        {
            StatusAuthorityChanged?.Invoke();
            var path = await status.PickFolderAsync();
            if (path is null || !IsCurrentInput(revision))
            {
                return;
            }
            var generation = ++_generation;
            // An accepted replacement invalidates old deferred work even if draining that input later fails.
            _projectionRefreshQueued = false;
            acceptedGeneration = generation;
            status = WindowServices.WithStatusAuthority(() => IsCurrentGeneration(generation), token: CancellationToken.None);
            StatusAuthorityChanged?.Invoke();
            _scanning = true;
            UpdateUiState();
            var scanDrain = _scans.CancelAndDrainAsync();
            await Task.WhenAll(scanDrain, CancelAndDrainUnpackAsync());
            if (!IsCurrentGeneration(generation))
            {
                return;
            }
            _rootDir = path;
            InputPathText.Text = path;
            _projectionDirty = false;
            _projectionRefreshQueued = false;
            _filter.ReplaceItems([]);
            _archives.Clear();
            UpdateStats();
            await _scans.RunAsync(token =>
                {
                    token.ThrowIfCancellationRequested();
                    var discovered = RecursiveUnpacker.Scan(path);
                    token.ThrowIfCancellationRequested();
                    return discovered;
                }, discovered =>
                {
                    if (!IsCurrentGeneration(generation))
                    {
                        return;
                    }
                    foreach (var info in discovered)
                    {
                        var entry = FindOrAddEntry(info, path);
                        entry.Status = info.AlreadyExtracted ? ExtractionStatus.Skipped : ExtractionStatus.Pending;
                    }
                    FlushArchiveProjection();
                    UpdateStats();
                    EmptyStatePanel.Visibility = Visibility.Collapsed;
                    FileListCard.Visibility = Visibility.Visible;
                    StatsCard.Visibility = Visibility.Visible;
                });
        }
        catch (Exception error)
        {
            if (acceptedGeneration is { } generation
                    ? IsCurrentGeneration(generation)
                    : IsCurrentInput(revision))
            {
                ReportFailure(status, error);
            }
        }
        finally
        {
            try
            {
                if (acceptedGeneration is { } generation && IsCurrentGeneration(generation))
                {
                    _scanning = false;
                    UpdateUiState();
                }
            }
            finally
            {
                _requests.Remove(completion.Task);
                completion.TrySetResult();
            }
        }
    }

    /// <summary>Rejects picker results from a replaced request or retired pane without invalidating accepted scans.</summary>
    /// <param name="revision">The input request captured before opening its picker.</param>
    private bool IsCurrentInput(long revision) => !_disposed && revision == _inputRevision;

    /// <summary>Formats existing archive counts using the selected display culture without changing any row state.</summary>
    private void UpdateStats()
    {
        TotalArchivesText.Text = _archives.Count.ToString(_catalog.Culture);
        PendingArchivesText.Text = _archives.Count(a => a.Status == ExtractionStatus.Pending).ToString(_catalog.Culture);
        SkippedArchivesText.Text = _archives.Count(a => a.Status == ExtractionStatus.Skipped).ToString(_catalog.Culture);
    }

    private void UpdateUiState()
    {
        if (_disposed)
        {
            return;
        }
        var busy = _unpacking.IsBusy;
        UnpackButton.IsEnabled = !busy && !_scanning && _archives.Any(a => a.Status == ExtractionStatus.Pending);
        UnpackButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = busy;
    }

    /// <summary>Admits one complete extraction action using the current independent input.</summary>
    private async void UnpackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || _scanning || _unpacking.IsBusy || !_unpackTask.IsCompleted
            || _archives.Count == 0 || string.IsNullOrEmpty(_rootDir))
        {
            return;
        }
        var rootDir = _rootDir;
        var generation = _generation;
        var statusRevision = ++_unpackStatusRevision;
        var status = WindowServices.WithStatusAuthority(() => IsCurrentGeneration(generation) &&
            statusRevision == _unpackStatusRevision, token: CancellationToken.None);
        _unpackStatus = status;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _unpackTask = completion.Task;
        try
        {
            StatusAuthorityChanged?.Invoke();
            await _unpacking.RunAsync(() => RunUnpackAsync(rootDir, generation, status));
        }
        finally { completion.TrySetResult(); }
    }

    /// <summary>Runs the unchanged recursive algorithm while fencing callbacks to its exact pane generation.</summary>
    /// <param name="rootDir">The input captured before processing starts.</param>
    /// <param name="generation">The generation permitted to publish rows and terminal status.</param>
    /// <param name="status">Immutable input and request authority, retained after successful job cleanup.</param>
    private async Task RunUnpackAsync(string rootDir, long generation, ScopedWindowWorkflowServices status)
    {
        var operation = _operations.Begin();
        var token = operation.Token;
        var dispatcher = DispatcherQueue;
        var stopwatch = Stopwatch.StartNew();
        // Callback delivery can lag behind worker completion. Replay terminal results before closing
        // the operation, then reject every queued callback rather than depending on dispatcher order.
        List<RecursiveUnpacker.ArchiveInfo> discovered = [];
        List<RecursiveUnpacker.ArchiveInfo> completed = [];
        IGlobalProgressScope? scope = null;
        try
        {
            var progress = GlobalProgress.Begin(_catalog.GetString("UnpackBrowser.Progress"));
            scope = progress;
            _activeProgress = progress;
            UnpackProgress.Visibility = Visibility.Visible;
            UnpackProgress.Value = 0;
            await Task.Run(() =>
            {
                RecursiveUnpacker.ExtractAll(
                    rootDir,
                    archive =>
                    {
                        dispatcher.TryEnqueue(() => operation.TryApplyUnlessCancellationRequested(() =>
                        {
                            if (!IsCurrentGeneration(generation)) { return; }
                            var entry = FindOrAddEntry(archive, rootDir);
                            entry.Status = ExtractionStatus.Processing;
                        }));
                    },
                    archive =>
                    {
                        completed.Add(archive);
                        dispatcher.TryEnqueue(() => operation.TryApplyUnlessCancellationRequested(() =>
                        {
                            if (!IsCurrentGeneration(generation)) { return; }
                            ApplyCompletedArchive(archive, rootDir);
                            UpdateProgress(progress);
                            UpdateStats();
                        }));
                    },
                    (_, newArchives) =>
                    {
                        discovered.AddRange(newArchives);
                        dispatcher.TryEnqueue(() => operation.TryApplyUnlessCancellationRequested(() =>
                        {
                            if (!IsCurrentGeneration(generation)) { return; }
                            foreach (var info in newArchives)
                            {
                                FindOrAddEntry(info, rootDir);
                            }

                            UpdateStats();
                        }));
                    },
                    token);
            }, token);
            // A final synchronous scan can return no archives after cancellation without throwing.
            token.ThrowIfCancellationRequested();
            stopwatch.Stop();
            operation.TryApplyUnlessCancellationRequested(() =>
            {
                if (!IsCurrentGeneration(generation)) { return; }
                foreach (var archive in completed) { ApplyCompletedArchive(archive, rootDir); }
                UnpackProgress.Value = 100;
                var doneCount = _archives.Count(a => a.Status == ExtractionStatus.Done);
                var errorCount = _archives.Count(a => a.Status == ExtractionStatus.Error);
                if (errorCount > 0)
                {
                    status.SetStatusResource("Status.UnpackCompletedWithErrors", doneCount, errorCount,
                        stopwatch.Elapsed.TotalSeconds);
                }
                else
                {
                    status.SetStatusResource("Status.UnpackCompleted", doneCount, stopwatch.Elapsed.TotalSeconds);
                }
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            operation.TryApply(() =>
            {
                if (IsCurrentGeneration(generation))
                {
                    status.SetStatusResource("Status.UnpackCancelled");
                }
            });
        }
        catch (Exception error)
        {
            if (!operation.TryApply(() =>
            {
                if (IsCurrentGeneration(generation)) { ReportFailure(status, error); }
            }))
            {
                throw;
            }
        }
        finally
        {
            try
            {
                operation.Complete(() =>
                {
                    if (!IsCurrentGeneration(generation)) { return; }
                    foreach (var archive in discovered) { FindOrAddEntry(archive, rootDir); }
                    foreach (var archive in completed) { ApplyCompletedArchive(archive, rootDir); }
                    foreach (var entry in _archives.Where(entry => entry.Status == ExtractionStatus.Processing))
                    {
                        entry.Status = ExtractionStatus.Pending;
                    }
                    FlushArchiveProjection();
                    UpdateStats();
                });
            }
            finally
            {
                _activeProgress = null;
                scope?.Dispose();
            }
        }
    }

    /// <summary>Rejects queued rows and terminal status after input replacement or shutdown.</summary>
    /// <param name="generation">The generation captured by the unpack action.</param>
    private bool IsCurrentGeneration(long generation) => !_disposed && generation == _generation;

    /// <summary>Publishes a real completed archive without losing results whose progress callback was still queued.</summary>
    /// <param name="archive">The unchanged recursive algorithm's completed archive result.</param>
    /// <param name="rootDir">The original input used to display relative paths.</param>
    private void ApplyCompletedArchive(RecursiveUnpacker.ArchiveInfo archive, string rootDir)
    {
        var entry = FindOrAddEntry(archive, rootDir);
        entry.Status = archive.Error is not null ? ExtractionStatus.Error : ExtractionStatus.Done;
        entry.ErrorMessage = archive.Error;
    }

    private UnpackArchiveEntry? FindEntry(string filePath)
    {
        return _archives.FirstOrDefault(a =>
            a.FilePath.Equals(filePath, StringComparison.OrdinalIgnoreCase));
    }

    private UnpackArchiveEntry FindOrAddEntry(RecursiveUnpacker.ArchiveInfo info, string rootDir)
    {
        var existing = FindEntry(info.FilePath);
        if (existing != null)
        {
            return existing;
        }

        var entry = new UnpackArchiveEntry(_catalog)
        {
            FilePath = info.FilePath,
            RelativePath = Path.GetRelativePath(rootDir, info.FilePath),
            ArchiveType = info.ArchiveType,
            Pass = info.Pass
        };
        _archives.Add(entry);
        QueueArchiveProjectionRefresh();
        return entry;
    }

    private void UpdateProgress(IGlobalProgressScope scope)
    {
        var total = _archives.Count(a => a.Status != ExtractionStatus.Skipped);
        var done = _archives.Count(a =>
            a.Status is ExtractionStatus.Done or ExtractionStatus.Error);
        scope.Report(done, total);
        UnpackProgress.Value = total > 0 ? (double)done / total * 100 : 0;
    }

    private async void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }
        var generation = _generation;
        var status = _unpackStatus;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _requests.Add(completion.Task);
        try
        {
            CancelButton.IsEnabled = false;
            await CancelAndDrainUnpackAsync();
        }
        catch (Exception error)
        {
            if (IsCurrentGeneration(generation)) { ReportFailure(status, error); }
        }
        finally
        {
            _requests.Remove(completion.Task);
            completion.TrySetResult();
        }
    }

    /// <summary>Cancels only the captured unpack action and waits for worker, reporting and cleanup completion.</summary>
    private async Task CancelAndDrainUnpackAsync()
    {
        var pending = _unpackTask;
        try { _operations.CancelCurrent(); }
        finally { await pending; }
    }

    /// <summary>Reports live failures while keeping shutdown diagnostics independent of window controls.</summary>
    /// <param name="status">The authority captured before the failed request began.</param>
    /// <param name="error">The original scan, extraction or callback failure.</param>
    private void ReportFailure(ScopedWindowWorkflowServices? status, Exception error)
    {
        Trace.TraceError("Unpack pane failed: {0}", error);
        if (!_disposed)
        {
            status?.SetStatusResource("Status.UnpackOperationFailed", error.Message);
        }
    }
}
