using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Concurrency;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Operations;
using Slfx77.Multitool.WinUI.Workflows;
using Slfx77.Multitool.WinUI.Workspaces;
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
    private NativeExportJobStatus? _exportPresentation;
    private ToolWorkspace? _page;
    private IStringCatalog _catalog = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));
    private Task? _disposal;
    private RecursiveUnpackRetirement? _unpackRetirement;
    private Exception? _independentDisposalFailure;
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

        var localization = window.Localization;
        var presentation = new NativeExportJobStatus(UnpackProgress, UnpackStatusText, localization);
        _window = window;
        _localization = localization;
        _exportPresentation = presentation;
        UnpackSearchToolbar.InitializeSearch(_localization);
        ComposePage(localization);
        _localization.Language.Changed += OnLanguageChanged;
        RefreshLanguage();
    }

    /// <summary>Moves the parts into the shared tool page: the root at the top, the search and counts over the table.</summary>
    /// <param name="localization">The window's display language.</param>
    private void ComposePage(LocalizationController localization)
    {
        PartsHolder.Children.Clear();
        var page = _page = new ToolWorkspace(localization, "Unpack", hasOptions: false);
        page.AddField("Root", catalog => catalog.GetString("Unpack.Field.Root"), InputPathText, InputBrowseButton);
        page.Bar.Add(UnpackSearchToolbar, stretches: true);
        page.Body = ArchiveTableHost;
        foreach (var command in RunCommands.Children.ToArray())
        {
            RunCommands.Children.Remove(command);
            page.Actions.Children.Add(command);
        }
        Content = page;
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
    }

    /// <summary>Starts shutdown without blocking the UI context needed by pending picker and worker continuations.</summary>
    public void Dispose() => _ = ObserveDisposalAsync();

    /// <summary>Closes admission and drains every picker, scan and complete unpack action.</summary>
    /// <returns>The shared shutdown task, including cancellation or cleanup failures.</returns>
    public ValueTask DisposeAsync()
    {
        if (_disposal is not null)
        {
            if ((_disposal.IsFaulted || _disposal.IsCanceled) && _unpackRetirement?.HasPending == true)
            {
                _disposal = RetryUnpackDisposalAsync();
            }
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
        _inputRevision++;
        _generation++;
        List<Exception> failures = [];
        try
        {
            _exportPresentation?.Clear();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        StatusAuthorityChanged?.Invoke();
        _ = CompleteDisposalAsync(completion, failures);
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
    /// <param name="failures">Any native display-clear failures retained after synchronous admission closure.</param>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion, List<Exception> failures)
    {
        var unpackDrain = _unpacking.DisposeAsync().AsTask();
        var scanDrain = _scans.DisposeAsync().AsTask();
        try { _operations.Dispose(); }
        catch (Exception error) { failures.Add(error); }
        var pending = Task.WhenAll(unpackDrain, scanDrain, Task.WhenAll(_requests.ToArray()));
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
        // Original picker, scan and complete unpack actions have drained before borrowed display retirement.
        if (_exportPresentation is { } presentation)
        {
            var cleared = false;
            var retired = false;
            try
            {
                presentation.Clear();
                cleared = true;
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
            try
            {
                presentation.Dispose();
                retired = true;
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
            if (cleared && retired)
            {
                _exportPresentation = null;
            }
        }
        if (failures.Count > 0)
        {
            _independentDisposalFailure = new AggregateException("Unpack pane retirement failed.", failures);
        }
        try { await RetireUnpackInputAsync(); }
        catch (Exception error) { failures.Add(error); }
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
        List<Exception> presentationFailures = [];
        Exception? processingError = null;
        try
        {
            StatusAuthorityChanged?.Invoke();
            var path = await status.PickFolderAsync();
            if (path is null || !IsCurrentInput(revision))
            {
                return;
            }
            var generation = ++_generation;
            presentationFailures.AddRange(ClearUnpackPresentation(generation));
            if (!IsCurrentGeneration(generation))
            {
                return;
            }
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
            await RetireUnpackInputAsync();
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
                });
        }
        catch (Exception error)
        {
            processingError = error;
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
                try
                {
                    if (presentationFailures.Count > 0)
                    {
                        if (processingError is not null)
                        {
                            presentationFailures.Insert(0, processingError);
                        }
                        var error = presentationFailures.Count == 1 ? presentationFailures[0]
                            : new AggregateException("Unpack source presentation failed.", presentationFailures);
                        ReportFailure(status, error);
                    }
                }
                finally
                {
                    _requests.Remove(completion.Task);
                    completion.TrySetResult();
                }
            }
        }
    }

    /// <summary>Rejects picker results from a replaced request or retired pane without invalidating accepted scans.</summary>
    /// <param name="revision">The input request captured before opening its picker.</param>
    private bool IsCurrentInput(long revision) => !_disposed && revision == _inputRevision;

    /// <summary>Formats existing archive counts using the selected display culture without changing any row state.</summary>
    private void UpdateStats()
    {
        if (_page is null)
        {
            return;
        }
        _page.Bar.Count.Text = _archives.Count == 0 ? string.Empty : string.Format(_catalog.Culture, _catalog.GetString(_archives.Count == 1 ? "Unpack.Counts.One" : "Unpack.Counts"),
            _archives.Count, _archives.Count(a => a.Status == ExtractionStatus.Pending), _archives.Count(a => a.Status == ExtractionStatus.Skipped));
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
    /// <param name="sender">The existing unpack command button.</param>
    /// <param name="e">The native click notification.</param>
    private async void UnpackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || _scanning || _unpacking.IsBusy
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
        await _unpacking.RunAsync(() =>
        {
            StatusAuthorityChanged?.Invoke();
            return RunUnpackAsync(rootDir, generation, status);
        });
    }

    /// <summary>Runs the unchanged recursive algorithm while fencing callbacks to its exact pane generation.</summary>
    /// <param name="rootDir">The input captured before processing starts.</param>
    /// <param name="generation">The generation permitted to publish rows and terminal status.</param>
    /// <param name="status">Immutable input and request authority, retained after successful job cleanup.</param>
    private async Task RunUnpackAsync(string rootDir, long generation, ScopedWindowWorkflowServices status)
    {
        var retirement = new RecursiveUnpackRetirement();
        var operation = _operations.Begin();
        var token = operation.Token;
        var dispatcher = DispatcherQueue;
        var stopwatch = Stopwatch.StartNew();
        // Callback delivery can lag behind worker completion. Replay terminal results before closing
        // the operation, then reject every queued callback rather than depending on dispatcher order.
        List<RecursiveUnpacker.ArchiveInfo> discovered = [];
        List<RecursiveUnpacker.ArchiveInfo> completed = [];
        WindowProgressScope? scope = null;
        var presentation = _exportPresentation;
        long? displayRevision = null;
        var lastPercentage = 0.0;
        var outcome = OperationJobOutcome.Completed;
        DocumentText? terminal = null;
        Exception? processingError = null;
        Exception? escapedError = null;
        Exception? terminalObserverError = null;
        List<Exception> presentationFailures = [];

        // The existing UI callback records the historical value, then delegates only borrowed presentation.
        Action<int, int, double> publishProgress = (done, total, percentage) =>
        {
            if (!IsCurrentGeneration(generation))
            {
                return;
            }
            lastPercentage = percentage;
            if (displayRevision is { } revision)
            {
                try
                {
                    presentation!.Report(revision, plannedCount: total, confirmedCount: done,
                        progressValue: percentage);
                }
                catch (Exception error)
                {
                    presentationFailures.Add(error);
                }
            }
            else
            {
                UnpackProgress.Value = percentage;
            }
        };

        try
        {
            try
            {
                await RetireUnpackInputAsync();
                token.ThrowIfCancellationRequested();
                if (!IsCurrentGeneration(generation))
                {
                    return;
                }
                _unpackRetirement = retirement;
                var progress = status.BeginProgressResource("UnpackBrowser.Progress");
                scope = progress;
                if (presentation is not null && IsCurrentGeneration(generation))
                {
                    try
                    {
                        displayRevision = presentation.Begin(
                            _archives.Count(entry => entry.Status != ExtractionStatus.Skipped),
                            presentationFailures.Add, 100,
                            static _ => DocumentText.Resource("UnpackBrowser.Progress"),
                            static _ => DocumentText.Resource("UnpackBrowser.Progress"),
                            static text => (catalog, _) => text.Resolve(catalog));
                        if (IsCurrentGeneration(generation))
                        {
                            UnpackStatusText.Visibility = Visibility.Visible;
                        }
                    }
                    catch (Exception error)
                    {
                        presentationFailures.Add(error);
                    }
                }
                else if (IsCurrentGeneration(generation))
                {
                    UnpackProgress.Visibility = Visibility.Visible;
                    if (IsCurrentGeneration(generation))
                    {
                        UnpackProgress.Value = 0;
                    }
                }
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
                                UpdateProgress(progress, publishProgress);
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
                        retirement, token);
                }, token);
                // A final synchronous scan can return no archives after cancellation without throwing.
                token.ThrowIfCancellationRequested();
                stopwatch.Stop();
                operation.TryApplyUnlessCancellationRequested(() =>
                {
                    if (!IsCurrentGeneration(generation)) { return; }
                    foreach (var archive in completed) { ApplyCompletedArchive(archive, rootDir); }
                    lastPercentage = 100;
                    UnpackProgress.Value = 100;
                    var doneCount = _archives.Count(a => a.Status == ExtractionStatus.Done);
                    var errorCount = _archives.Count(a => a.Status == ExtractionStatus.Error);
                    if (errorCount > 0)
                    {
                        status.SetStatusResource("Status.UnpackCompletedWithErrors", doneCount, errorCount,
                            stopwatch.Elapsed.TotalSeconds);
                        terminal = DocumentText.Resource("Status.UnpackCompletedWithErrors", doneCount, errorCount,
                            stopwatch.Elapsed.TotalSeconds);
                    }
                    else
                    {
                        status.SetStatusResource("Status.UnpackCompleted", doneCount, stopwatch.Elapsed.TotalSeconds);
                        terminal = DocumentText.Resource("Status.UnpackCompleted", doneCount, stopwatch.Elapsed.TotalSeconds);
                    }
                });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                outcome = OperationJobOutcome.Canceled;
                var cleanupPending = retirement.HasPending || _unpackRetirement?.HasPending == true;
                terminal = cleanupPending
                    ? DocumentText.Resource("Status.UnpackCleanupPending", DocumentText.Resource("Status.UnpackCancelled"))
                    : DocumentText.Resource("Status.UnpackCancelled");
                operation.TryApply(() =>
                {
                    if (IsCurrentGeneration(generation))
                    {
                        if (cleanupPending)
                        {
                            status.SetStatusResource("Status.UnpackCleanupPending", new ResourceArgument("Status.UnpackCancelled"));
                        }
                        else
                        {
                            status.SetStatusResource("Status.UnpackCancelled");
                        }
                    }
                });
            }
            catch (Exception error)
            {
                outcome = OperationJobOutcome.Faulted;
                processingError = error;
                var cleanupPending = retirement.HasPending || _unpackRetirement?.HasPending == true;
                terminal = DocumentText.Resource(cleanupPending ? "Status.UnpackCleanupPending" : "Status.UnpackOperationFailed", error.Message);
                if (!operation.TryApply(() =>
                {
                    if (IsCurrentGeneration(generation))
                    {
                        ReportFailure(status, error);
                        if (cleanupPending)
                        {
                            status.SetStatusResource("Status.UnpackCleanupPending", error.Message);
                        }
                    }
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
                catch (Exception error)
                {
                    terminalObserverError = error;
                }
                finally
                {
                    try
                    {
                        if (displayRevision is { } revision && IsCurrentGeneration(generation))
                        {
                            try
                            {
                                var total = _archives.Count(entry => entry.Status != ExtractionStatus.Skipped);
                                var done = _archives.Count(entry => entry.Status is ExtractionStatus.Done or ExtractionStatus.Error);
                                // A rejected original success callback retains its original neutral progress caption.
                                var caption = terminal ?? DocumentText.Resource("UnpackBrowser.Progress");
                                try
                                {
                                    presentation!.Complete(revision, done, outcome, caption, plannedCount: total);
                                }
                                catch (Exception error)
                                {
                                    presentationFailures.Add(error);
                                }
                                try
                                {
                                    RestoreUnpackPercentage(generation, lastPercentage);
                                }
                                catch (Exception error)
                                {
                                    presentationFailures.Add(error);
                                }
                            }
                            catch (Exception error)
                            {
                                presentationFailures.Add(error);
                            }
                        }
                    }
                    finally
                    {
                        scope?.Dispose();
                    }
                }
            }
        }
        catch (Exception error)
        {
            escapedError = error;
        }
        if (ReferenceEquals(_unpackRetirement, retirement) && !retirement.HasPending)
        {
            _unpackRetirement = null;
        }
        if (terminalObserverError is not null)
        {
            escapedError = escapedError is null ? terminalObserverError
                : new AggregateException("Unpack terminal presentation and progress retirement failed.",
                    terminalObserverError, escapedError);
        }
        if (presentationFailures.Count > 0)
        {
            if (escapedError is not null)
            {
                presentationFailures.Insert(0, escapedError);
            }
            if (processingError is not null && !ReferenceEquals(processingError, escapedError))
            {
                presentationFailures.Insert(0, processingError);
            }
            var error = presentationFailures.Count == 1 ? presentationFailures[0]
                : new AggregateException("Unpack native presentation failed.", presentationFailures);
            ExceptionDispatchInfo.Capture(error).Throw();
        }
        if (escapedError is not null)
        {
            ExceptionDispatchInfo.Capture(escapedError).Throw();
        }
    }

    /// <summary>Restores the original terminal percentage without recomputing canceled or failed row counts.</summary>
    /// <param name="generation">The original input generation, checked before every native property write.</param>
    /// <param name="percentage">The last historical displayed value, or 100 after the original successful terminal callback.</param>
    private void RestoreUnpackPercentage(long generation, double percentage)
    {
        if (!IsCurrentGeneration(generation)) { return; }
        UnpackProgress.Maximum = 100;
        if (!IsCurrentGeneration(generation)) { return; }
        UnpackProgress.Value = percentage;
        if (IsCurrentGeneration(generation))
        {
            UnpackProgress.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Invalidates the old display immediately when an input replacement is accepted, before its original drain.</summary>
    /// <param name="generation">The newly accepted source generation.</param>
    /// <returns>Every native clear error, reported after the existing cancellation and scan workflow drains.</returns>
    private List<Exception> ClearUnpackPresentation(long generation)
    {
        List<Exception> failures = [];
        try
        {
            _exportPresentation?.Clear();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        if (IsCurrentGeneration(generation))
        {
            try
            {
                UnpackStatusText.Visibility = Visibility.Collapsed;
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }
        if (IsCurrentGeneration(generation))
        {
            try
            {
                UnpackProgress.Maximum = 100;
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }
        return failures;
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

    /// <summary>Reports the unchanged current archive totals globally, then delegates only native percentage presentation.</summary>
    /// <param name="scope">The original independent global-progress owner.</param>
    /// <param name="publishProgress">The current job's source-fenced presentation callback; no worker or output ownership transfers.</param>
    private void UpdateProgress(WindowProgressScope scope, Action<int, int, double> publishProgress)
    {
        var total = _archives.Count(a => a.Status != ExtractionStatus.Skipped);
        var done = _archives.Count(a =>
            a.Status is ExtractionStatus.Done or ExtractionStatus.Error);
        scope.Report(done, total);
        publishProgress(done, total, total > 0 ? (double)done / total * 100 : 0);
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

    /// <summary>Cancels the original operation and drains its admitted Shared action; pending cleanup stays with the pane.</summary>
    /// <returns>The retained drain of the complete worker, reporting and presentation callbacks.</returns>
    private Task CancelAndDrainUnpackAsync()
        => _unpacking.DrainAsync(() => _operations.CancelCurrent());

    /// <summary>Retries the one drained archive before another job, input replacement or final pane release.</summary>
    /// <returns>Completion only after Shared has retired every prerequisite; failure preserves the same field.</returns>
    private async Task RetireUnpackInputAsync()
    {
        if (_unpackRetirement is not { } retirement)
        {
            return;
        }
        await retirement.DisposeAsync();
        if (ReferenceEquals(_unpackRetirement, retirement))
        {
            _unpackRetirement = null;
        }
    }

    /// <summary>Retries only unfinished archive retirement after shutdown's independent owners have drained.</summary>
    /// <returns>The fresh shutdown attempt, retaining any unrelated original shutdown failure.</returns>
    private async Task RetryUnpackDisposalAsync()
    {
        await RetireUnpackInputAsync();
        if (_independentDisposalFailure is { } failure)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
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
