using System.Collections.ObjectModel;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Concurrency;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Inspection;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.WinUI.Layout;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Operations;
using Slfx77.Multitool.WinUI.Workflows;
using Slfx77.Multitool.WinUI.Workspaces;
using SharedTable = Slfx77.Multitool.WinUI.Tables.FileTableBehavior;

namespace NeversoftMultitool;

public sealed partial class ScriptDecompilerTab : UserControl, IDisposable, IAsyncDisposable
{
    private static readonly string[] ScriptPickerExtensions =
    [
        ".trg", ".qb", ".sqb", ".gbc",
        ".ps2", ".wpc", ".ngc", ".xbx", ".xen", ".n64"
    ];

    private readonly PresentationActivity _presentationActivity;
    private ScriptDocumentAdapter? _documentAdapter;
    private readonly ScriptDecompilerTabExporter _exporter;
    private NativeExportJobStatus? _exportPresentation;
    private ExploreSourceLifetime? _exportPresentationSource;
    private readonly RetainedAsyncDisposal _retiredSources = new();
    private readonly List<ExploreSourceLifetime> _pendingSourceRetirements = [];
    private ExploreSourceLifetime? _source;
    private LatestOnlyJob? _details;
    private Task _scanTask = Task.CompletedTask;
    private readonly LatestOnlyJob _contents = new(1);
    private bool _contentShutdownObserved;
    private readonly List<IAsyncDisposable> _retiredContentOwners = [];
    private ScriptFileEntry? _contentFile;
    private long _contentRevision;
    private bool _contentsInitialized;
    private bool _contentsDisposalStarted;
    private IAsyncDisposable? _contentFallbackOwner;
    private Exception? _contentTransitionFailure;
    private Task? _resetTask;
    private bool _sourceReady;
    private readonly BrowserFilterController<IListEntry> _fileFilter = new(FileSearchFields);
    private readonly BrowserFilterController<IListEntry> _nodeFilter = new(NodeSearchFields);
    private readonly ObservableCollection<IListEntry> _nodeItems = [];
    private ScriptFileEntry? _focusedFile;
    private IListEntry? _focusedNode;
    private LocalizationController? _searchLocalization;
    private bool _restoringFileSelection;
    private bool _restoringNodeSelection;
    private bool _fileFilterDisposed;
    private bool _nodeFilterDisposed;
    private long _navigationRevision;
    private readonly List<IListEntry> _parentFiles = [];
    private bool _disposed;
    private bool _workspaceDisposalAttempted;
    private Exception? _workspaceDisposalFailure;
    private CancellationTokenSource? _loadCts;
    private int _nodeListRequestId;
    private bool _outputManuallySet;
    private bool _settingDefaultOutput;
    private Task? _disposeTask;
    private ScopedWindowWorkflowServices? _status;
    private ScopedWindowWorkflowServices? _paneStatus;
    private IExploreSourceActions? _sourceActions;
    private ScopedWindowWorkflowServices? _exportStatus;
    private long _exportStatusRevision;
    private long _openFileStatusRevision;
    private ScriptWorkspace? _page;

    /// <summary>Initializes retained native controls and borrows the shared export display after status configuration.</summary>
    public ScriptDecompilerTab()
    {
        InitializeComponent();
        _exporter = new ScriptDecompilerTabExporter(UpdateUiState,
            (key, arguments) => _exportStatus?.SetStatusResource(key, arguments), ApplyExportProgress);
        SharedTable.SetHeader(FileTableHost, FileColumnHeader);
        SharedTable.SetItemsView(FileTableHost, FilesListView);
        SharedTable.SetSource(FileTableHost, _fileFilter.VisibleItems);
        SharedTable.SetProjectionChangedHandler(FileTableHost, RestoreFileFocus);
        SharedTable.SetHeader(NodeTableHost, NodeColumnHeader);
        SharedTable.SetItemsView(NodeTableHost, NodesListView);
        SharedTable.SetSource(NodeTableHost, _nodeFilter.VisibleItems);
        SharedTable.SetProjectionChangedHandler(NodeTableHost, RestoreNodeFocus);
        ScriptOutputFolder.PathChanged += OutputPathChanged;
        ScriptOutputFolder.BrowseRequested += OutputBrowseRequested;
        DetailsPane.SetPresentationActive(false);
        ContentsPane.SetPresentationActive(false);
        ContentsPane.Failed += ContentsPane_Failed;
        _presentationActivity = new PresentationActivity(this,
            UpdateScriptPresentationActivity, UpdateScriptPresentationActivity);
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
            throw new InvalidOperationException("The script pane cannot change its window source owner.");
        }
        _sourceActions = sourceActions;
    }

    /// <summary>Captures the supplied pane or source status without changing accepted export callbacks.</summary>
    /// <param name="status">The immutable scope supplied by the owning Explore view.</param>
    internal void ConfigureStatus(ScopedWindowWorkflowServices status)
    {
        ArgumentNullException.ThrowIfNull(status);
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Status follows identity and lifetime so canceled work can still report its terminal result.
        _status = status.WithStatusAuthority(() => !_disposed, token: CancellationToken.None);
        _paneStatus ??= _status;
        ConfigureSearch(status.Localization);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _exportPresentation ??= new NativeExportJobStatus(ExportProgress, ExportStatusText, _paneStatus.Localization);
    }

    /// <summary>Initializes retained shared layout and search controls using the existing window language owner.</summary>
    /// <param name="localization">The borrowed controller already supplied with the pane's status scope.</param>
    /// <exception cref="InvalidOperationException">Another window attempts to rebind the search controls.</exception>
    private void ConfigureSearch(LocalizationController localization)
    {
        if (_searchLocalization is not null)
        {
            if (!ReferenceEquals(_searchLocalization, localization))
            {
                throw new InvalidOperationException("The script searches already belong to another window.");
            }
            return;
        }
        ScriptOutputFolder.Initialize(localization, "Scripts.Output");
        ContentsPane.Initialize(localization, "Scripts.Contents");
        Slfx77.Multitool.WinUI.Localization.Localization.SetContext(ContentsPane, localization);
        ComposePage(localization);
        _contentsInitialized = true;
        _searchLocalization = localization;
        UpdateContentsAvailability();
        UpdateScriptPresentationActivity();
    }

    /// <summary>Disables unavailable original byte contents without changing a retained mode during transient source clearing.</summary>
    /// <remarks>Only an actual focused row can change availability. Unknown or invalid extents expose localized
    /// help on both the disabled item and enabled selector; known rows remove that binding. Node and language
    /// changes do not replace the reader or reset the native mode.</remarks>
    private void UpdateContentsAvailability()
    {
        if (!_contentsInitialized || _focusedFile is not { } file || _searchLocalization is not { } localization)
        {
            return;
        }
        var available = file.ByteLength is >= 0;
        if (!available && IsContentsSelected)
        {
            _page?.Pages.Select(DetailsPage);
        }
        // Contents needs the file's length; without it the page is left out for that file.
        _page?.Pages.ShowOnly(available ? [DetailsPage, ContentsPage] : [DetailsPage]);
        _ = localization;
    }

    /// <summary>Uses the stable page id rather than translated presentation captions.</summary>
    private bool IsContentsSelected => _page?.Pages.SelectedId == ContentsPage;

    private const string DetailsPage = "details";
    private const string ContentsPage = "contents";

    /// <summary>Moves the parts into Shared's script page: files, nodes, then Details and Contents, with the output line under them.</summary>
    /// <param name="localization">The window's display language.</param>
    private void ComposePage(LocalizationController localization)
    {
        PartsHolder.Children.Clear();
        ContentsPane.Visibility = Visibility.Visible;
        var page = _page = new ScriptWorkspace(localization, new ScriptWorkspaceParts
        {
            Files = FilesHost,
            Nodes = NodeTableHost,
            Pages =
            [
                new WorkspacePage(DetailsPage, "Script.Presentation.Details", ScriptDetailsHost),
                new WorkspacePage(ContentsPage, "Script.Presentation.Contents", ContentsPane)
            ]
        });
        page.Output.Show(localization, catalog => catalog.GetString("Scripts.Field.Output"), ScriptOutputFolder,
            ExportStatusText, ExportProgress, CancelButton, ExportButton);
        page.FileSearch.TextChanged += (_, _) => FilesSearchChanged();
        page.NodeSearch.TextChanged += (_, _) => NodesSearchChanged();
        page.Pages.SelectionChanged += (_, _) => PresentationPageChanged();
        Content = page;
    }

    /// <summary>Writes the counts under the files and the nodes.</summary>
    private void ShowCounts()
    {
        if (_page is null || _searchLocalization is null)
        {
            return;
        }
        var catalog = _searchLocalization.Language.Catalog;
        var culture = _searchLocalization.Language.Culture;
        _page.FileCount = _parentFiles.Count == 0 ? string.Empty
            : string.Format(culture, catalog.GetString(_parentFiles.Count == 1 ? "Scripts.FileCount.One" : "Scripts.FileCount"), _parentFiles.Count);
        _page.NodeCount = _nodeItems.Count == 0 ? string.Empty
            : string.Format(culture, catalog.GetString(_nodeItems.Count == 1 ? "Scripts.NodeCount.One" : "Scripts.NodeCount"), _nodeItems.Count);
    }

    /// <summary>Coordinates the retained native details and content controls when their tab enters or leaves presentation.</summary>
    private void UpdateScriptPresentationActivity()
    {
        if (!_contentsInitialized || _disposed)
        {
            return;
        }
        var active = _presentationActivity.IsActive;
        DetailsPane.SetPresentationActive(active && !IsContentsSelected);
        ContentsPane.SetPresentationActive(active && IsContentsSelected);
        if (active && IsContentsSelected)
        {
            RequestScriptContents();
        }
    }

    /// <summary>Switches native presentation without replacing same-file content state or parsed node rows.</summary>
    /// <param name="sender">The retained native presentation selector.</param>
    /// <param name="args">The native selected-mode notification.</param>
    private void PresentationPageChanged()
    {
        if (!_contentsInitialized || _disposed)
        {
            return;
        }
        UpdateScriptPresentationActivity();
    }

    /// <summary>Admits one serial lazy binding for the exact original focused file and its captured extent.</summary>
    private void RequestScriptContents()
    {
        if (_disposed || !_contentsInitialized || !_sourceReady || !IsContentsSelected || !_presentationActivity.IsActive
            || _source is not { } source || !IsCurrent(source) || _focusedFile is not { ByteLength: >= 0 } file
            || !_parentFiles.Any(candidate => ReferenceEquals(candidate, file)) || ReferenceEquals(_contentFile, file))
        {
            return;
        }
        _contentFile = file;
        var revision = ++_contentRevision;
        _ = RunScriptContentBindingAsync(file, source, revision);
    }

    /// <summary>Uses Shared admission and observes terminal faults without changing accepted presentation after its drain.</summary>
    /// <param name="file">The original focused row captured before admission.</param>
    /// <param name="source">The exact source retained until browsing preparation drains.</param>
    /// <param name="revision">The admitted file or source binding generation.</param>
    /// <returns>Completion after accepted binding and stale-reader cleanup, or an observed admission failure.</returns>
    private async Task RunScriptContentBindingAsync(ScriptFileEntry file, ExploreSourceLifetime source, long revision)
    {
        var admitted = false;
        var sourceLifetime = source.Snapshot.CancellationToken;
        try
        {
            var preparation = _contents.RunRetainedOnContextAsync(
                token => BindScriptContentsAsync(file, source, revision, token), sourceLifetime: sourceLifetime);
            admitted = true;
            await preparation;
        }
        catch (Exception error)
        {
            if (!admitted && IsCurrentContentBinding(file, source, revision, sourceLifetime))
            {
                _contentTransitionFailure = error;
                _contentFile = null;
            }
            System.Diagnostics.Trace.TraceError("Script contents transition failed: {0}", error);
        }
    }

    /// <summary>Admits a factory result only for the exact original file and current source, independently of node selection.</summary>
    /// <param name="file">The source-qualified row captured before factory admission.</param>
    /// <param name="source">The original source lifetime retained by the reader.</param>
    /// <param name="revision">The file or source binding generation.</param>
    /// <param name="token">The original source token before admission, or Shared's retained selection token afterward.</param>
    /// <returns>Whether the current pane still owns this exact content binding.</returns>
    private bool IsCurrentContentBinding(ScriptFileEntry file, ExploreSourceLifetime source, long revision,
        CancellationToken token) => !token.IsCancellationRequested
        && !_disposed && _sourceReady && revision == _contentRevision && IsCurrent(source)
        && ReferenceEquals(_focusedFile, file) && ReferenceEquals(_contentFile, file);

    /// <summary>Creates one native reader in Shared's serial slot and retires any stale untransferred result.</summary>
    /// <param name="file">The exact focused row, including its captured occurrence and extent.</param>
    /// <param name="source">The existing source owner; no second browser session is created.</param>
    /// <param name="revision">The admitted file-binding generation.</param>
    /// <param name="token">Shared's source-linked token, canceled by replacement, clearance or shutdown.</param>
    /// <returns>Observed completion, with failed input retirement retained for source reset.</returns>
    private async Task BindScriptContentsAsync(ScriptFileEntry file, ExploreSourceLifetime source,
        long revision, CancellationToken token)
    {
        AssetContentReader? reader = null;
        var submitted = false;
        try
        {
            if (!IsCurrentContentBinding(file, source, revision, token))
            {
                return;
            }
            await ContentsPane.ClearAsync();
            if (!IsCurrentContentBinding(file, source, revision, token) || file.ByteLength is not { } length)
            {
                return;
            }
            reader = await ScriptContentReaderFactory.CreateAsync(file.Source, file.Reference, length, source);
            if (!IsCurrentContentBinding(file, source, revision, token))
            {
                return;
            }
            var transferred = reader;
            reader = null; // Shared owns the incoming reader immediately, including failed or rejected replacement.
            submitted = true;
            await ContentsPane.SetReaderAsync(transferred);
            if (IsCurrentContentBinding(file, source, revision, token))
            {
                _contentTransitionFailure = null;
            }
        }
        catch (Exception error)
        {
            _contentTransitionFailure = error;
            if (!submitted && revision == _contentRevision && ReferenceEquals(_contentFile, file))
            {
                _contentFile = null;
            }
            if (ScriptContentReaderFactory.GetRetirement(error) is { } retirement)
            {
                await RetainContentOwnerAsync(retirement, error);
            }
            System.Diagnostics.Trace.TraceError("Script contents preparation failed: {0}", error);
        }
        finally
        {
            if (reader is not null)
            {
                try { await RetireContentOwnerAsync(reader); }
                catch (Exception error) { await RetainContentOwnerAsync(reader, error); }
            }
        }
    }

    /// <summary>Invalidates only the current file's contents and immediately clears native work while preparation drains.</summary>
    /// <param name="file">The exact newly focused original file.</param>
    /// <param name="source">The source that owned the selection before native availability updates could reenter.</param>
    private void ClearScriptContentsForFileChange(ScriptFileEntry file, ExploreSourceLifetime source)
    {
        if (!_sourceReady || !IsCurrent(source) || !ReferenceEquals(_focusedFile, file))
        {
            return;
        }
        var revision = ++_contentRevision;
        _contentFile = null;
        var preparation = _contents.CancelAndDrainAsync();
        var clearance = _contentsInitialized && !_contentsDisposalStarted
            ? DrainScriptContentsAsync() : Task.CompletedTask;
        _ = ObserveContentClearAsync(preparation, clearance, revision);
    }

    /// <summary>Observes Shared preparation and the native control's independently retained immediate clear transition.</summary>
    /// <param name="preparation">The Shared drain of content work admitted before this file change.</param>
    /// <param name="clearance">The Shared control's immediate cancel-and-clear transition.</param>
    /// <param name="revision">The file/source generation that owns this clearance's diagnostic state.</param>
    /// <returns>Completion after both tasks, with any retained control-owned reader available for a later retry.</returns>
    private async Task ObserveContentClearAsync(Task preparation, Task clearance, long revision)
    {
        try
        {
            await Task.WhenAll(preparation, clearance);
            if (revision == _contentRevision)
            {
                _contentTransitionFailure = null;
            }
        }
        catch (Exception error)
        {
            if (revision == _contentRevision)
            {
                _contentTransitionFailure = error;
            }
            System.Diagnostics.Trace.TraceError("Script contents clearance failed: {0}", error);
        }
    }

    /// <summary>Retains a failed unbound reader or constructor input without losing ownership if list insertion fails.</summary>
    /// <param name="owner">The exact retryable input, including its original source lease.</param>
    /// <param name="failure">The original preparation or retirement failure.</param>
    /// <returns>Completion after retention or an immediate fallback cleanup attempt.</returns>
    private async Task RetainContentOwnerAsync(IAsyncDisposable owner, Exception failure)
    {
        failure.Data["ScriptContents.RetainedInput"] = owner;
        if (_retiredContentOwners.Any(retained => ReferenceEquals(retained, owner)))
        {
            return;
        }
        try
        {
            _retiredContentOwners.Add(owner);
        }
        catch (Exception registration)
        {
            failure.Data["ScriptContents.RegistrationFailure"] = registration;
            _contentFallbackOwner = _contentFallbackOwner is { } earlier
                ? new MediaInputOwner(earlier, owner)
                : owner;
            try
            {
                await RetireContentOwnerAsync(_contentFallbackOwner);
                _contentFallbackOwner = null;
            }
            catch (Exception cleanup)
            {
                failure.Data["ScriptContents.CleanupFailure"] = cleanup;
            }
        }
        _contentTransitionFailure = failure;
    }

    /// <summary>Consumes one fresh disposal wrapper for one explicit reader or prerequisite retirement attempt.</summary>
    /// <param name="owner">The existing retryable owner whose current work has drained.</param>
    /// <returns>The task for this one retirement attempt.</returns>
    private static Task RetireContentOwnerAsync(IAsyncDisposable owner) => owner.DisposeAsync().AsTask();

    /// <summary>Drains reusable contents or retries final disposal after that control's admission has permanently closed.</summary>
    /// <returns>The existing Shared cancel-and-clear or disposal attempt.</returns>
    private Task DrainScriptContentsAsync()
    {
        try
        {
            return _contentsDisposalStarted ? RetireContentOwnerAsync(ContentsPane) : ContentsPane.ClearAsync();
        }
        catch (Exception error)
        {
            // A synchronous native notification failure must remain part of the tracked drain as well.
            return Task.FromException(error);
        }
    }

    /// <summary>Observes native read diagnostics while the Shared control retains its reader and original input lease.</summary>
    /// <param name="sender">The retained native contents control.</param>
    /// <param name="error">The exact source or decoding failure displayed by Shared.</param>
    private void ContentsPane_Failed(object? sender, Exception error)
    {
        System.Diagnostics.Trace.TraceError("Script contents read failed: {0}", error);
    }

    /// <summary>Provides cached file-table metadata without parsing source bytes or altering export membership.</summary>
    /// <param name="entry">An original source-qualified file row.</param>
    /// <returns>The current finite searchable display fields, including the full source path.</returns>
    private static string?[] FileSearchFields(IListEntry entry)
    {
        return entry switch
        {
            TrgFileEntry trg => [trg.FileName, trg.FilePath, trg.VersionDisplay, trg.NodeCountDisplay],
            QbFileEntry qb => [qb.FileName, qb.FilePath, qb.VersionDisplay, qb.NodeCountDisplay],
            GbcThps1ScriptFileEntry gbc => [gbc.FileName, gbc.FilePath, gbc.VersionDisplay, gbc.NodeCountDisplay],
            GbcThps2ScriptFileEntry gbc => [gbc.FileName, gbc.FilePath, gbc.VersionDisplay, gbc.NodeCountDisplay],
            _ => Array.Empty<string?>()
        };
    }

    /// <summary>Provides original node indices, kinds, and summaries without decompiling documents.</summary>
    /// <param name="entry">An original node row in parser occurrence order.</param>
    /// <returns>The existing finite display fields, preserving their original identifiers.</returns>
    private static string?[] NodeSearchFields(IListEntry entry)
    {
        return entry switch
        {
            TrgNodeEntry trg => [trg.IndexDisplay, trg.TypeDisplay, trg.SummaryDisplay],
            QbItemEntry qb => [qb.IndexDisplay, qb.TypeDisplay, qb.SummaryDisplay],
            GbcThps1ScriptProgramEntry gbc => [gbc.IndexDisplay, gbc.TypeDisplay, gbc.SummaryDisplay],
            GbcThps2ScriptProgramEntry gbc => [gbc.IndexDisplay, gbc.TypeDisplay, gbc.SummaryDisplay],
            _ => Array.Empty<string?>()
        };
    }

    /// <summary>Changes file visibility without clearing an independently retained detail or export input.</summary>
    private void FilesSearchChanged()
    {
        if (!_disposed)
        {
            _fileFilter.SetFilter(FileQuery);
        }
    }

    /// <summary>The text in the file search, or nothing before the page is made.</summary>
    private string FileQuery => _page?.FileSearch.Text.Trim() ?? string.Empty;

    /// <summary>Changes node visibility without changing original node indices or the displayed detail.</summary>
    private void NodesSearchChanged()
    {
        if (!_disposed)
        {
            _nodeFilter.SetFilter(_page?.NodeSearch.Text.Trim() ?? string.Empty);
        }
    }

    /// <summary>Restores a visible original file focus after shared sorting or filtering without decoding it again.</summary>
    private void RestoreFileFocus()
    {
        if (_disposed || _source is not { } source || !IsCurrent(source) || _focusedFile is not IListEntry row ||
            !_fileFilter.VisibleItems.Contains(row) || !FilesListView.Items.Contains(row))
        {
            return;
        }
        _restoringFileSelection = true;
        try
        {
            FilesListView.SelectedItem = row;
        }
        finally
        {
            _restoringFileSelection = false;
        }
    }

    /// <summary>Restores a visible original node focus after projection without replaying its detail preparation.</summary>
    private void RestoreNodeFocus()
    {
        if (_disposed || _source is not { } source || !IsCurrent(source) || _focusedNode is not { } row ||
            !_nodeFilter.VisibleItems.Contains(row) || !NodesListView.Items.Contains(row))
        {
            return;
        }
        _restoringNodeSelection = true;
        try
        {
            NodesListView.SelectedItem = row;
        }
        finally
        {
            _restoringNodeSelection = false;
        }
    }

    /// <summary>Shares one retirement across overlapping source replacement requests.</summary>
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

    /// <summary>Completes the reset marker published before any browsing or native callback can reenter.</summary>
    /// <param name="completion">The task completion already shared by overlapping source changes.</param>
    /// <returns>Completion after reset and its independent cleanup attempts settle.</returns>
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

    /// <summary>Drains browsing work before retiring original archive tables; admitted exports keep independent leases.</summary>
    /// <returns>Completion after all old browsing owners are visited, with failed cleanup retained for retry.</returns>
    private async Task ResetSourceAsync()
    {
        var cancellation = _loadCts;
        _loadCts = null;
        var details = _details;
        _details = null;
        if (_source is { } source)
        {
            _pendingSourceRetirements.Add(source);
        }
        _source = null;
        _sourceReady = false;
        _nodeListRequestId++;
        _navigationRevision++;
        _contentRevision++;
        _contentFile = null;
        var contentWorkDrain = _contents.CancelAndDrainAsync();
        List<Exception> failures = [];
        try { ContentsPane.SetPresentationActive(false); }
        catch (Exception error) { failures.Add(error); }
        var contentDrain = _contentsInitialized ? DrainScriptContentsAsync() : Task.CompletedTask;
        // Invalidate queued shared display updates before cancellation callbacks or awaits can reenter.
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
        var detailDrain = details?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        // Invalidate logical focus before collection resets raise native selection notifications.
        _focusedFile = null;
        _focusedNode = null;
        try { ClearDetail(); }
        catch (Exception error) { failures.Add(error); }
        _parentFiles.Clear();
        try
        {
            if (!_fileFilterDisposed)
            {
                _fileFilter.ReplaceItems([]);
            }
        }
        catch (Exception error) { failures.Add(error); }
        UpdateUiState();
        try { await Task.WhenAll(_scanTask, detailDrain, contentWorkDrain, contentDrain); }
        catch (Exception error) { failures.Add(error); }
        finally
        {
            cancellation?.Dispose();
            _scanTask = Task.CompletedTask;
        }
        foreach (var owner in _retiredContentOwners.ToArray())
        {
            try
            {
                await RetireContentOwnerAsync(owner);
                _retiredContentOwners.Remove(owner);
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }
        if (_contentFallbackOwner is { } fallback)
        {
            try
            {
                await RetireContentOwnerAsync(fallback);
                _contentFallbackOwner = null;
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }
        var contentsCleared = contentDrain.IsCompletedSuccessfully && _retiredContentOwners.Count == 0
            && _contentFallbackOwner is null;
        if (!contentsCleared && _contentTransitionFailure is { } contentFailure)
        {
            failures.Add(contentFailure);
        }
        if (contentsCleared)
        {
            _contentTransitionFailure = null;
        }
        // Failed projection clearance keeps source owners reachable until a later retirement attempt.
        if (contentsCleared && (_fileFilterDisposed || _fileFilter.SourceCount == 0) &&
            (_nodeFilterDisposed || _nodeFilter.SourceCount == 0))
        {
            // Transfer only after the existing reader and native projection barriers have cleared.
            // A failed earlier callback leaves each original root reachable in the raw queue.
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
            // Capture older failures before fresh cleanup; new failures wait for a later explicit reset.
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
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Script source retirement failed.", failures);
        }
    }

    /// <summary>Starts observed asynchronous retirement for legacy synchronous callers.</summary>
    public void Dispose() => _ = ObserveDisposalAsync();

    /// <summary>Observes cleanup failures without discarding the retryable owner.</summary>
    private async Task ObserveDisposalAsync()
    {
        try { await DisposeAsync(); }
        catch (Exception error) { System.Diagnostics.Trace.TraceError("Script pane retirement failed: {0}", error); }
    }

    /// <summary>Stops admission and retains a retryable shutdown task.</summary>
    /// <returns>Completion after both browsing and independent export ownership drain.</returns>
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

    /// <summary>Visits every cleanup owner before completing the already published shutdown marker.</summary>
    /// <param name="completion">The single current retirement marker.</param>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        _disposed = true;
        List<Exception> failures = [];
        // Clear attempts every native property/binding before the pinned Dispose can stop on its first failure.
        try { ClearExportPresentation(); }
        catch (Exception error) { failures.Add(error); }
        try { _exportPresentation?.Dispose(); }
        catch (Exception error) { failures.Add(error); }
        ScriptOutputFolder.PathChanged -= OutputPathChanged;
        ScriptOutputFolder.BrowseRequested -= OutputBrowseRequested;
        ContentsPane.Failed -= ContentsPane_Failed;
        SharedTable.SetProjectionChangedHandler(FileTableHost, null);
        SharedTable.SetProjectionChangedHandler(NodeTableHost, null);
        var exportDrain = _exporter.DisposeAsync();
        try { await ResetExploreAsync(); }
        catch (Exception error) { failures.Add(error); }
        // Close admission even when disposal joined a source reset that started before shutdown.
        if (!_contentShutdownObserved)
        {
            try { await RetireContentOwnerAsync(_contents); }
            catch (Exception error) { failures.Add(error); }
            finally { _contentShutdownObserved = true; }
        }
        try { await exportDrain; }
        catch (Exception error) { failures.Add(error); }
        _contentsDisposalStarted = true;
        try { await RetireContentOwnerAsync(ContentsPane); }
        catch (Exception error) { failures.Add(error); }
        try { _presentationActivity.Dispose(); DetailsPane.Dispose(); }
        catch (Exception error) { failures.Add(error); }
        // Shared closes layout admission before fallible cleanup; retain its first failure on retries.
        if (!_workspaceDisposalAttempted)
        {
            _workspaceDisposalAttempted = true;
            try { _page?.Dispose(); }
            catch (Exception error) { _workspaceDisposalFailure = error; }
        }
        if (_workspaceDisposalFailure is { } workspaceFailure)
        {
            failures.Add(workspaceFailure);
        }
        try
        {
            if (!_fileFilterDisposed)
            {
                if (_fileFilter.IsUpdating)
                {
                    throw new InvalidOperationException("The script file filter is still updating.");
                }
                // Dispose commits before collection notifications, which may independently fail.
                _fileFilterDisposed = true;
                _fileFilter.Dispose();
            }
        }
        catch (Exception error) { failures.Add(error); }
        try
        {
            if (!_nodeFilterDisposed)
            {
                if (_nodeFilter.IsUpdating)
                {
                    throw new InvalidOperationException("The script node filter is still updating.");
                }
                _nodeFilterDisposed = true;
                _nodeFilter.Dispose();
            }
        }
        catch (Exception error) { failures.Add(error); }
        _searchLocalization = null;
        if (failures.Count == 0)
        {
            completion.TrySetResult();
        }
        else
        {
            completion.TrySetException(new AggregateException("Script pane retirement failed.", failures));
        }
    }

    /// <summary>Fences one admitted file action against retirement and subsequent accepted requests.</summary>
    /// <param name="revision">The request revision captured inside source admission.</param>
    /// <returns>True while this pane and that request remain current.</returns>
    private bool IsCurrentOpenFileAction(long revision) => !_disposed && revision == _openFileStatusRevision;

    /// <summary>Opens a loose script through the shared folder owner, preserving the existing single-file action.</summary>
    private async void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || _sourceActions is not { } commands || _paneStatus is not { } paneStatus)
        {
            return;
        }
        long revision = 0;
        string? pickedPath = null;
        ScopedWindowWorkflowServices? status = null;
        await commands.RunAsync(async () =>
        {
            if (_disposed) { return null; }
            revision = ++_openFileStatusRevision;
            status = paneStatus.WithStatusAuthority(() => IsCurrentOpenFileAction(revision), token: CancellationToken.None);
            var path = await paneStatus.PickFileAsync(ScriptPickerExtensions);
            if (path is null || !IsCurrentOpenFileAction(revision))
            {
                return null;
            }
            if (!ScriptAssetParser.IsCandidateLooseFileName(Path.GetFileName(path)))
            {
                status.SetStatusResource("Status.ScriptUnsupportedSuffix", Path.GetFileName(path));
                return null;
            }
            pickedPath = path;
            return new ExploreSourceRequest(Path.GetDirectoryName(path)!, false);
        }, async snapshot =>
        {
            if (!IsCurrentOpenFileAction(revision) || pickedPath is not { } path || snapshot.CancellationToken.IsCancellationRequested)
            {
                return;
            }
            status = status?.WithStatusAuthority(() => IsCurrentOpenFileAction(revision) &&
                ReferenceEquals(_source?.Snapshot, snapshot) && !snapshot.CancellationToken.IsCancellationRequested, token: CancellationToken.None);
            await LoadSourceAsync(Path.GetDirectoryName(path)!, snapshot, true, path);
            if (!IsCurrentOpenFileAction(revision) || _source is not { } selectedSource || !IsCurrent(selectedSource) || !_sourceReady
                || !ReferenceEquals(selectedSource.Snapshot, snapshot))
            {
                return;
            }
            var entry = _parentFiles.OfType<ScriptFileEntry>().FirstOrDefault(candidate =>
                string.Equals(candidate.Source.FileSystemPath, path, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                status?.SetStatusResource("Status.ScriptFileUnavailable", Path.GetFileName(path));
                return;
            }
            await SelectScriptFileAsync(entry);
            if (IsCurrentOpenFileAction(revision) && IsCurrent(selectedSource) && _sourceReady)
            {
                status?.SetStatusResource("Status.ScriptFileLoaded", Path.GetFileName(path));
            }
        }, error =>
        {
            if (IsCurrentOpenFileAction(revision))
            {
                status?.SetStatusResource("Status.ScriptScanFailed", error.Message);
            }
        });
    }

    /// <summary>Opens a folder through the window's shared Explore session.</summary>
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

    /// <summary>Opens every archive family already supported by the script catalog.</summary>
    private async void SelectArchive_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || _sourceActions is not { } commands || _paneStatus is not { } status)
        {
            return;
        }
        await commands.RunAsync(async () =>
        {
            if (_disposed) { return null; }
            var path = await status.PickFileAsync(ScriptArchiveCatalog.PickerExtensions);
            return _disposed || path is null ? null : new ExploreSourceRequest(path, true);
        });
    }

    /// <summary>Rejects path-only dispatch that cannot retain the window's source.</summary>
    internal Task LoadExploreFolderAsync(string path) => LoadExploreFolderAsync(path, null);

    /// <summary>Scans the exact current folder generation.</summary>
    internal Task LoadExploreFolderAsync(string path, BrowserSnapshot? snapshot) => LoadSourceAsync(path, snapshot, true);

    /// <summary>Rejects path-only dispatch that would reopen the original archive.</summary>
    internal Task LoadExploreArchiveAsync(string path) => LoadExploreArchiveAsync(path, null);

    /// <summary>Borrows the original full archive filesystem, including nonlegacy formats.</summary>
    internal Task LoadExploreArchiveAsync(string path, BrowserSnapshot? snapshot) => LoadSourceAsync(path, snapshot, false);

    /// <summary>Retires old browsing and acquires the new generation before scanning begins.</summary>
    /// <param name="path">The exact source path supplied by Explore.</param>
    /// <param name="snapshot">The window-owned source generation.</param>
    /// <param name="directory">Whether this source is a loose folder.</param>
    /// <param name="selectedFile">An optional single file to parse without enumerating its folder.</param>
    private async Task LoadSourceAsync(string path, BrowserSnapshot? snapshot, bool directory, string? selectedFile = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await ResetExploreAsync();
        if (_disposed || snapshot.CancellationToken.IsCancellationRequested)
        {
            return;
        }
        var source = new ExploreSourceLifetime(snapshot);
        _source = source;
        _details = new LatestOnlyJob(1);
        _loadCts = CancellationTokenSource.CreateLinkedTokenSource(snapshot.CancellationToken);
        InputPathText.Text = path;
        var output = directory ? path : Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(output))
        {
            DefaultOutputToInput(output);
        }
        _scanTask = ScanAsync(path, directory, source, selectedFile, _loadCts.Token);
        await _scanTask;
    }

    /// <summary>Parses metadata directly from retained entries without buffering every encoded script.</summary>
    /// <param name="path">The exact source path.</param>
    /// <param name="directory">Selects loose or archive discovery.</param>
    /// <param name="source">Retains all root and nested readers before publication.</param>
    /// <param name="selectedFile">A single selected input, or null to enumerate the complete source.</param>
    /// <param name="token">Cancels the scan on replacement or shutdown.</param>
    private async Task ScanAsync(string path, bool directory, ExploreSourceLifetime source, string? selectedFile,
        CancellationToken token)
    {
        // Keep failure reporting independent of worker cancellation; source identity rejects stale scans.
        var status = _status?.WithStatusAuthority(() => IsCurrent(source), token: CancellationToken.None);
        try
        {
            var entries = await Task.Run(() =>
            {
                if (selectedFile is not null)
                {
                    var entry = CreateUnparsedEntry(ScriptSourceScanner.ScanFile(selectedFile, source, token));
                    PopulateMetadata(entry, token);
                    token.ThrowIfCancellationRequested();
                    return new List<IListEntry> { entry };
                }
                var assets = directory ? ScriptSourceScanner.ScanDirectory(path, source, token)
                    : ScriptSourceScanner.ScanArchive(path, source, token);
                var loaded = new List<IListEntry>(assets.Count);
                foreach (var asset in assets)
                {
                    token.ThrowIfCancellationRequested();
                    var entry = CreateEntryWithMetadata(asset, token);
                    if (entry is not (GbcThps1ScriptFileEntry { CachedParsedFile: null }
                        or GbcThps2ScriptFileEntry { CachedParsedFile: null }))
                    {
                        loaded.Add(entry);
                    }
                }
                token.ThrowIfCancellationRequested();
                return loaded;
            }, token);
            if (!IsCurrent(source) || token.IsCancellationRequested)
            {
                return;
            }
            source.CompleteScan();
            _sourceReady = true;
            PublishEntries(entries);
            status?.SetStatusResource("Status.ScriptsFound", entries.Count, Path.GetFileName(path));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { /* Replacement is expected. */ }
        catch (Exception error)
        {
            if (IsCurrent(source))
            {
                status?.SetStatusResource("Status.ScriptScanFailed", error.Message);
            }
        }
        finally
        {
            if (IsCurrent(source))
            {
                UpdateUiState();
            }
        }
    }

    /// <summary>Checks both pane ownership and the real window source cancellation.</summary>
    private bool IsCurrent(ExploreSourceLifetime source) => !_disposed && ReferenceEquals(_source, source)
        && !source.Snapshot.CancellationToken.IsCancellationRequested;

    private void PublishEntries(IEnumerable<IListEntry> entries)
    {
        foreach (var entry in entries)
        {
            _parentFiles.Add(entry);
        }

        _fileFilter.ReplaceItems(_parentFiles);
        UpdateUiState();
        // The first file opens, as every list in Explore opens its first entry.
        if (_focusedFile is null && _parentFiles.OfType<ScriptFileEntry>().FirstOrDefault() is { } first)
        {
            _ = SelectScriptFileAsync(first);
        }
    }

    /// <summary>Parses an original row while retaining ordinary per-item diagnostics and propagating cancellation.</summary>
    /// <param name="asset">The exact source occurrence admitted by the current scan.</param>
    /// <param name="cancellationToken">The existing source scan's cancellation token.</param>
    /// <returns>The original row with cached metadata or its ordinary parse failure.</returns>
    private static IListEntry CreateEntryWithMetadata(ScriptScanAsset asset, CancellationToken cancellationToken)
    {
        var entry = CreateUnparsedEntry(asset);
        try
        {
            PopulateMetadata(entry, cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var script = (ScriptFileEntry)entry;
            script.Status = ExtractionStatus.Error;
            script.ExportError = error.Message;
        }

        return entry;
    }

    /// <summary>Creates a row retaining the exact source occurrence independently of display order.</summary>
    private static IListEntry CreateUnparsedEntry(ScriptScanAsset asset) => asset.Kind switch
    {
        ScriptAssetKind.Qb => new QbFileEntry
        {
            FileName = asset.Source.EntryName, FilePath = asset.Source.DisplayName,
            Source = asset.Source, Reference = asset.Reference, ByteLength = asset.ByteLength
        },
        ScriptAssetKind.Trg => new TrgFileEntry
        {
            FileName = asset.Source.EntryName, FilePath = asset.Source.DisplayName,
            Source = asset.Source, Reference = asset.Reference, ByteLength = asset.ByteLength
        },
        ScriptAssetKind.GbcThps1 => new GbcThps1ScriptFileEntry
        {
            FileName = asset.Source.EntryName,
            FilePath = asset.Source.DisplayName,
            Source = asset.Source,
            Reference = asset.Reference,
            ByteLength = asset.ByteLength
        },
        ScriptAssetKind.GbcThps2 => new GbcThps2ScriptFileEntry
        {
            FileName = asset.Source.EntryName,
            FilePath = asset.Source.DisplayName,
            Source = asset.Source,
            Reference = asset.Reference,
            ByteLength = asset.ByteLength
        },
        _ => throw new ArgumentOutOfRangeException(nameof(asset), asset.Kind, "Unknown script asset kind.")
    };

    /// <summary>Populates cached parser metadata on the existing worker, retaining each format's decoding rules.</summary>
    /// <param name="entry">The original script row whose cached parse is updated after successful parsing.</param>
    /// <param name="cancellationToken">Cancels script input admission, bounded forward staging and classic QB token reads.</param>
    private static void PopulateMetadata(IListEntry entry, CancellationToken cancellationToken)
    {
        switch (entry)
        {
            case TrgFileEntry trgEntry:
                var trg = ScriptAssetParser.ParseTrg(trgEntry.Source, cancellationToken);
                trgEntry.CachedParsedFile = trg;
                trgEntry.NodeCount = trg.NodeCount;
                trgEntry.VersionDisplay = $"{trg.VersionMajor}.{trg.VersionMinor}";
                break;
            case QbFileEntry qbEntry:
                var qb = ScriptAssetParser.ParseQb(qbEntry.Source, cancellationToken);
                qbEntry.CachedParsedFile = qb;
                qbEntry.NodeCount = qb.Items.Count;
                qbEntry.VersionDisplay = "QB";
                break;
            case GbcThps1ScriptFileEntry gbcEntry:
                gbcEntry.ReadCatalog(cancellationToken);
                break;
            case GbcThps2ScriptFileEntry frameEntry:
                frameEntry.ReadCatalog(cancellationToken);
                break;
        }
    }

    /// <summary>Updates export admission immediately after typed or picked output changes without changing an active job.</summary>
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

    /// <summary>Uses Shared picker admission for the independent output, accepting source changes while the pane remains alive.</summary>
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
            var path = await ScriptOutputFolder.PickAsync(() => status.PickFolderAsync(), () => !_disposed);
            if (path is null || _disposed)
            {
                return;
            }
            // Choosing the same automatic path still pins an explicit output choice for later source changes.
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

    /// <summary>Follows the original input default until the user types or explicitly chooses an independent output.</summary>
    /// <param name="dir">The unchanged automatic destination derived from the accepted source.</param>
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
            ScriptOutputFolder.Path = dir;
        }
        finally
        {
            _settingDefaultOutput = previous;
        }
        UpdateUiState();
    }

    /// <summary>Reflects current browsing and independent export admission without changing the captured job.</summary>
    private void UpdateUiState()
    {
        var hasFiles = _parentFiles.Count > 0;
        var hasOutput = !string.IsNullOrWhiteSpace(ScriptOutputFolder.Path);

        EmptyStatePanel.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;
        FileListCard.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        ShowCounts();
        ExportButton.IsEnabled = !_disposed && _sourceReady && !_exporter.IsBusy && hasFiles && hasOutput;
        ExportButton.Visibility = _exporter.IsBusy ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = _exporter.IsBusy ? Visibility.Visible : Visibility.Collapsed;
    }

    // File selection populates the node list; node selection populates details.

    /// <summary>Admits an actual user-selected file while ignoring shared projection and selection restoration.</summary>
    /// <param name="sender">The retained native file view.</param>
    /// <param name="e">The native selection notification.</param>
    private async void FilesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_disposed || _restoringFileSelection || _fileFilter.IsUpdating || SharedTable.GetIsUpdating(FileTableHost) ||
            FilesListView.SelectedItem is not ScriptFileEntry selected || ReferenceEquals(_focusedFile, selected))
        {
            return;
        }
        await SelectScriptFileAsync(selected);
    }

    /// <summary>Focuses an original file, including an explicitly opened hidden row, without rewriting the query.</summary>
    /// <param name="selected">The original file belonging to the current source, independent of visible sorting.</param>
    /// <returns>Completion after current file rows and details are prepared or the existing request becomes obsolete.</returns>
    /// <remarks>Refocusing the same file restores native selection only when visible; it never replays detail decoding.</remarks>
    private async Task SelectScriptFileAsync(ScriptFileEntry selected)
    {
        if (_source is not { } source || !IsCurrent(source) || _details is not { } details ||
            !_parentFiles.Any(candidate => ReferenceEquals(candidate, selected)))
        {
            return;
        }
        _navigationRevision++;
        if (ReferenceEquals(_focusedFile, selected))
        {
            RestoreFileFocus();
            return;
        }
        _focusedFile = selected;
        UpdateContentsAvailability();
        ClearScriptContentsForFileChange(selected, source);
        RequestScriptContents();
        _focusedNode = null;
        RestoreFileFocus();
        _documentAdapter = null;
        var requestId = ++_nodeListRequestId;
        var status = _status?.WithStatusAuthority(() => IsCurrent(source) && requestId == _nodeListRequestId, token: CancellationToken.None);
        _nodeItems.Clear();
        _nodeFilter.ReplaceItems([]);
        ShowCounts();
        LiveText.Bind(NodesPlaceholderText, TextBlock.TextProperty, "Script.Detail.SelectFile");
        NodesPlaceholderText.Visibility = Visibility.Visible;
        if (selected is not (TrgFileEntry or QbFileEntry or GbcThps1ScriptFileEntry or GbcThps2ScriptFileEntry))
        {
            details.Cancel();
            ShowDetailStatus("UI.ClickOnAnEntryToPreview");
            return;
        }
        ShowDetailStatus("Script.Detail.Loading");
        try
        {
            await details.RunAsync(token => PrepareFileRows(selected, source.Snapshot, token), result =>
            {
                if (!IsCurrent(source) || requestId != _nodeListRequestId ||
                    !ReferenceEquals(_focusedFile, selected))
                {
                    return;
                }
                if (selected is TrgFileEntry trg)
                {
                    RefreshTrgDisplay(trg);
                }
                else if (selected is QbFileEntry qb)
                {
                    RefreshQbDisplay(qb);
                }
                _fileFilter.SetFilter(FileQuery);
                foreach (var child in result.Children)
                {
                    _nodeItems.Add(child);
                }
                _nodeFilter.ReplaceItems(_nodeItems);
                ShowCounts();
                _documentAdapter = result.Adapter;
                LiveText.Bind(NodesPlaceholderText, TextBlock.TextProperty,
                    result.Children.Count > 0 ? "Script.Detail.SelectFile" : "Script.Detail.EmptyNodes");
                NodesPlaceholderText.Visibility = result.Children.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            }, source.Snapshot.CancellationToken);
            if (!IsCurrent(source) || requestId != _nodeListRequestId ||
                !ReferenceEquals(_focusedFile, selected) || _documentAdapter is not { } adapter)
            {
                return;
            }
            // Publish parsed rows first: a full-file decompilation failure must not hide inspectable items.
            await details.RunAsync(token => adapter.CreateFileDocument(selected.FileName, token), document =>
            {
                if (IsCurrent(source) && requestId == _nodeListRequestId &&
                    ReferenceEquals(_documentAdapter, adapter) && ReferenceEquals(_focusedFile, selected))
                {
                    ShowDetailDocument(document, source);
                }
            }, source.Snapshot.CancellationToken);
        }
        catch (Exception error)
        {
            if (IsCurrent(source) && requestId == _nodeListRequestId)
            {
                ShowDetailStatus("Script.Detail.Failed", error.Message);
                status?.SetStatusResource("Status.ScriptScanFailed", error.Message);
            }
        }
    }

    /// <summary>Prepares the selected original node occurrence on the shared bounded worker.</summary>
    private async void NodesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_source is not { } source || !IsCurrent(source) || _details is not { } details ||
            _documentAdapter is not { } adapter || _restoringNodeSelection || _nodeFilter.IsUpdating ||
            SharedTable.GetIsUpdating(NodeTableHost) || NodesListView.SelectedItem is not IListEntry selected ||
            !_nodeItems.Contains(selected))
        {
            return;
        }
        var index = selected switch
        {
            TrgNodeEntry trg => trg.NodeIndex,
            QbItemEntry qb => qb.ItemIndex,
            GbcThps1ScriptProgramEntry gbc => gbc.ItemIndex,
            GbcThps2ScriptProgramEntry gbc => gbc.ItemIndex,
            _ => -1
        };
        if (index < 0)
        {
            return;
        }
        _navigationRevision++;
        if (ReferenceEquals(_focusedNode, selected))
        {
            return;
        }
        _focusedNode = selected;
        var requestId = ++_nodeListRequestId;
        ShowDetailStatus("Script.Detail.Loading");
        try
        {
            await details.RunAsync(token => adapter.CreateItemDocument(index, token), document =>
            {
                if (IsCurrent(source) && requestId == _nodeListRequestId &&
                    ReferenceEquals(_documentAdapter, adapter) && ReferenceEquals(_focusedNode, selected))
                {
                    ShowDetailDocument(document, source);
                }
            }, source.Snapshot.CancellationToken);
        }
        catch (Exception error)
        {
            if (IsCurrent(source) && requestId == _nodeListRequestId)
            {
                ShowDetailStatus("Script.Detail.Failed", error.Message);
            }
        }
    }

    /// <summary>Copies node rows and their detail mapping from the exact parsed source, outside the UI thread.</summary>
    /// <param name="file">The original selected file, including its archive occurrence.</param>
    /// <param name="snapshot">The retained source generation enclosing the worker.</param>
    /// <param name="cancellationToken">Cancels obsolete preparation before publication.</param>
    /// <returns>Original node rows and their matching document adapter, before decompiling the full file.</returns>
    private static (List<IListEntry> Children, ScriptDocumentAdapter Adapter)
        PrepareFileRows(ScriptFileEntry file, BrowserSnapshot snapshot, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        List<IListEntry> children;
        ScriptDocumentAdapter adapter;
        switch (file)
        {
            case TrgFileEntry trg:
                children = GetTrgChildren(trg, cancellationToken);
                adapter = new ScriptDocumentAdapter(snapshot, snapshot.Generation, file.Reference,
                    trg.CachedParsedFile!, cancellationToken);
                break;
            case QbFileEntry qb:
                children = GetQbChildren(qb, cancellationToken);
                adapter = new ScriptDocumentAdapter(snapshot, snapshot.Generation, file.Reference,
                    qb.CachedParsedFile!, cancellationToken);
                break;
            case GbcThps1ScriptFileEntry gbc:
                var catalog = gbc.ReadCatalog(cancellationToken);
                children = catalog.Programs.Select(program => (IListEntry)new GbcThps1ScriptProgramEntry { Program = program }).ToList();
                adapter = new ScriptDocumentAdapter(snapshot, snapshot.Generation, file.Reference, catalog, cancellationToken);
                break;
            case GbcThps2ScriptFileEntry thps2:
                var framePrograms = thps2.ReadCatalog(cancellationToken);
                children = framePrograms.Programs
                    .Select(static program => (IListEntry)new GbcThps2ScriptProgramEntry { Program = program }).ToList();
                adapter = new ScriptDocumentAdapter(snapshot, snapshot.Generation, file.Reference, framePrograms,
                    cancellationToken);
                break;
            default:
                throw new ArgumentException("Unsupported script row.", nameof(file));
        }
        return (children, adapter);
    }

    /// <summary>Publishes copied details while keeping source ownership in the existing pane session.</summary>
    /// <param name="document">A complete document for the current original file or node.</param>
    /// <param name="source">The retained source validated by the requesting worker.</param>
    private void ShowDetailDocument(StructuredDocument document, ExploreSourceLifetime source)
    {
        DetailsPane.SetDocument(document, NavigateToScriptItem, source.Snapshot.CancellationToken);
        DetailsPane.Visibility = Visibility.Visible;
        DetailPlaceholderText.Visibility = Visibility.Collapsed;
    }

    /// <summary>Revokes old links before showing a live-localized loading, error or empty message.</summary>
    /// <param name="key">The application catalog key.</param>
    /// <param name="arguments">Copied immutable display arguments.</param>
    private void ShowDetailStatus(string key, params object?[] arguments)
    {
        DetailsPane.Clear();
        DetailsPane.Visibility = Visibility.Collapsed;
        LiveText.Bind(DetailPlaceholderText, TextBlock.TextProperty, key, arguments);
        DetailPlaceholderText.Visibility = Visibility.Visible;
    }

    /// <summary>Resolves a shared link to the original node row without using display names or sort order.</summary>
    /// <param name="target">The exact domain and occurrence captured by the clicked reference.</param>
    private void NavigateToScriptItem(InspectionTarget target)
    {
        if (!_presentationActivity.IsActive || _source is not { } source || !IsCurrent(source) ||
            _documentAdapter is not { } adapter || !adapter.TryGetItemIndex(target, out var index) ||
            (uint)index >= (uint)_nodeItems.Count)
        {
            return;
        }
        var row = _nodeItems[index];
        var revision = ++_navigationRevision;
        if (!_nodeFilter.VisibleItems.Contains(row))
        {
            // Reference navigation reveals the original occurrence, never a projected row index.
            _page?.NodeSearch.Text = string.Empty;
            DispatcherQueue.TryEnqueue(() => CompleteScriptNavigation(row, source, adapter, revision));
            return;
        }
        CompleteScriptNavigation(row, source, adapter, revision);
    }

    /// <summary>Selects a revealed original row only while its source and adapter still belong to this pane.</summary>
    /// <param name="row">The original node row, independent of filtered or sorted display order.</param>
    /// <param name="source">The exact owner captured by the validated navigation request.</param>
    /// <param name="adapter">The original detail binding that resolved the target.</param>
    /// <param name="revision">The admitted navigation request, invalidated by newer file or node gestures.</param>
    private void CompleteScriptNavigation(IListEntry row, ExploreSourceLifetime source, ScriptDocumentAdapter adapter,
        long revision)
    {
        if (revision != _navigationRevision || !_presentationActivity.IsActive || !IsCurrent(source) ||
            !ReferenceEquals(_documentAdapter, adapter) ||
            !_nodeFilter.VisibleItems.Contains(row) || !NodesListView.Items.Contains(row))
        {
            return;
        }
        NodesListView.SelectedItem = row;
        NodesListView.ScrollIntoView(row);
        NodesListView.Focus(FocusState.Programmatic);
    }

    /// <summary>Retains parsed TRG rows in original occurrence order; parser failures remain visible to the caller.</summary>
    /// <param name="parent">The retained original TRG file.</param>
    /// <param name="cancellationToken">The existing detail job token, used when its parse is not cached.</param>
    /// <returns>Rows borrowing the parsed node objects.</returns>
    private static List<IListEntry> GetTrgChildren(TrgFileEntry parent, CancellationToken cancellationToken)
    {
        if (parent.CachedChildren == null)
        {
            if (parent.CachedParsedFile == null)
            {
                parent.CachedParsedFile = ScriptAssetParser.ParseTrg(parent.Source, cancellationToken);
            }

            parent.CachedChildren = parent.CachedParsedFile.Nodes
                .Select((node, index) => new TrgNodeEntry
                {
                    ParentFileName = parent.FileName,
                    NodeIndex = index,
                    Node = node
                }).ToList();
        }

        return [.. parent.CachedChildren];
    }

    /// <summary>Retains parsed QB rows in original occurrence order; parser failures remain visible to the caller.</summary>
    /// <param name="parent">The retained original QB file.</param>
    /// <param name="cancellationToken">The existing detail job token, used when its parse is not cached.</param>
    /// <returns>Rows borrowing the parsed item objects.</returns>
    private static List<IListEntry> GetQbChildren(QbFileEntry parent, CancellationToken cancellationToken)
    {
        if (parent.CachedChildren == null)
        {
            if (parent.CachedParsedFile == null)
            {
                parent.CachedParsedFile = ScriptAssetParser.ParseQb(parent.Source, cancellationToken);
            }

            parent.CachedChildren = parent.CachedParsedFile.Items
                .Select((item, index) => new QbItemEntry
                {
                    ParentFileName = parent.FileName,
                    ItemIndex = index,
                    Item = item,
                    QbFile = parent.CachedParsedFile
                }).ToList();
        }

        return [.. parent.CachedChildren];
    }

    private static void RefreshTrgDisplay(TrgFileEntry entry)
    {
        if (entry.CachedParsedFile is not { } trg)
        {
            return;
        }

        entry.NodeCount = trg.NodeCount;
        entry.VersionDisplay = $"{trg.VersionMajor}.{trg.VersionMinor}";
    }

    private static void RefreshQbDisplay(QbFileEntry entry)
    {
        if (entry.CachedParsedFile is not { } qb)
        {
            return;
        }

        entry.NodeCount = qb.Items.Count;
        entry.VersionDisplay = "QB";
    }

    private void ClearDetail()
    {
        _nodeListRequestId++;
        _documentAdapter = null;
        _focusedNode = null;
        _nodeItems.Clear();
        if (!_nodeFilterDisposed)
        {
            _nodeFilter.ReplaceItems([]);
        }
        ShowCounts();
        LiveText.Bind(NodesPlaceholderText, TextBlock.TextProperty, "Script.Detail.SelectFile");
        NodesPlaceholderText.Visibility = Visibility.Visible;
        ShowDetailStatus("UI.ClickOnAnEntryToPreview");
    }

    /// <summary>Exports every original source row through the retained owner, independent of visibility filters.</summary>
    /// <param name="sender">The existing export command.</param>
    /// <param name="e">The native click notification.</param>
    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || _source is not { } source || !IsCurrent(source) || !_sourceReady || _exporter.IsBusy)
        {
            return;
        }
        if (!ScriptOutputFolder.TryCapturePath(out var outputDirectory) || outputDirectory is null)
        {
            return;
        }
        var progressLabel = DocumentText.Resource("Script.Exporting");
        var revision = ++_exportStatusRevision;
        // The exporter retains this admitted source independently of later Explore navigation.
        var status = _paneStatus?.WithStatusAuthority(() => !_disposed && revision == _exportStatusRevision, token: CancellationToken.None);
        _exportStatus = status;
        await _exporter.ExportAsync(
            _parentFiles,
            outputDirectory,
            DispatcherQueue,
            source,
            () => IsCurrent(source),
            progressLabel,
            _exportPresentation, status);
    }

    /// <summary>Preserves the original visible starting or terminal percentage for the exact retained source.</summary>
    /// <param name="source">The admitted source; a replacement never inherits this display.</param>
    /// <param name="progress">The original percentage, including partial cancellation or failure.</param>
    private void ApplyExportProgress(ExploreSourceLifetime source, double progress)
    {
        if (!IsCurrent(source)) { return; }
        _exportPresentationSource = source;
        ExportProgress.Maximum = 100;
        if (!CanPresentExport(source)) { return; }
        ExportProgress.Visibility = Visibility.Visible;
        if (!CanPresentExport(source)) { return; }
        ExportProgress.Value = progress;
        if (!CanPresentExport(source)) { return; }
        ExportStatusText.Visibility = _exportPresentation is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Rejects native writes after synchronous source reset, retirement or reentrant replacement.</summary>
    /// <param name="source">The exact source captured by the original export callback.</param>
    /// <returns>Whether the original source still owns this pane's export presentation.</returns>
    private bool CanPresentExport(ExploreSourceLifetime source) =>
        ReferenceEquals(_exportPresentationSource, source) && IsCurrent(source);

    /// <summary>Invalidates local display identity and queued captions without canceling the independent export.</summary>
    /// <exception cref="AggregateException">Multiple native properties or the shared clear failed.</exception>
    private void ClearExportPresentation()
    {
        var presentation = _exportPresentation;
        _exportPresentationSource = null;
        List<Exception> failures = [];
        try { presentation?.Clear(); }
        catch (Exception error) { failures.Add(error); }
        if (_exportPresentationSource is null && ReferenceEquals(_exportPresentation, presentation))
        {
            try { ExportStatusText.Visibility = Visibility.Collapsed; }
            catch (Exception error) { failures.Add(error); }
        }
        if (presentation is null && _exportPresentationSource is null)
        {
            try { ExportProgress.Visibility = Visibility.Collapsed; }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0)
        {
            var error = failures.Count == 1 ? failures[0]
                : new AggregateException("Script export presentation could not be cleared.", failures);
            ExceptionDispatchInfo.Capture(error).Throw();
        }
    }

    /// <summary>Cancels the accepted job while retaining its source until the worker exits.</summary>
    private void CancelButton_Click(object sender, RoutedEventArgs e) => _exporter.Cancel();

}
