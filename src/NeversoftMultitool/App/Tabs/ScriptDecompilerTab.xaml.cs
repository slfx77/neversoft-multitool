using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Concurrency;

namespace NeversoftMultitool;

public sealed partial class ScriptDecompilerTab : UserControl, IDisposable, IAsyncDisposable
{
    private static readonly string[] ScriptPickerExtensions =
    [
        ".trg", ".qb", ".sqb",
        ".ps2", ".wpc", ".ngc", ".xbx", ".xen", ".n64"
    ];

    private readonly ScriptDecompilerDetailPresenter _detailPresenter;
    private readonly ScriptDecompilerTabExporter _exporter;
    private readonly List<ExploreSourceLifetime> _retiredSources = [];
    private ExploreSourceLifetime? _source;
    private LatestOnlyJob? _details;
    private Task _scanTask = Task.CompletedTask;
    private Task? _resetTask;
    private bool _sourceReady;
    private readonly ObservableCollection<IListEntry> _items = [];
    private readonly ObservableCollection<IListEntry> _nodeItems = [];
    private readonly List<IListEntry> _parentFiles = [];
    private bool _disposed;
    private CancellationTokenSource? _loadCts;
    private int _nodeListRequestId;
    private string _outputDir = string.Empty;
    private bool _outputManuallySet;
    private Task? _disposeTask;

    public ScriptDecompilerTab()
    {
        InitializeComponent();
        _exporter = new ScriptDecompilerTabExporter(UpdateUiState,
            (key, arguments) => MainWindow.Instance?.SetLocalizedStatus(key, arguments),
            progress =>
            {
                ExportProgress.Visibility = Visibility.Visible;
                ExportProgress.Value = progress;
            });
        FilesListView.ItemsSource = _items;
        NodesListView.ItemsSource = _nodeItems;
        _detailPresenter = new ScriptDecompilerDetailPresenter(new ScriptDecompilerDetailView(
            DetailPlaceholderText,
            DetailTypeBadge,
            DetailTypeText,
            DetailIndexText,
            PropertiesSection,
            PropertiesGrid,
            PositionSection,
            DetailPositionText,
            AnglesSection,
            DetailAnglesText,
            LinksSection,
            DetailLinksText,
            CommandsSection,
            CommandsHeaderText,
            CommandsRepeater,
            ScriptSection,
            ScriptHeaderText,
            ScriptRepeater,
            RawHexSection,
            DetailRawHexText,
            SourceSection,
            SourceHeaderText,
            DetailSourceText));
    }

    /// <summary>Shares one retirement across overlapping source replacement requests.</summary>
    internal Task ResetExploreAsync()
    {
        if (_resetTask is not { IsCompleted: false })
        {
            _resetTask = ResetSourceAsync();
        }
        return _resetTask;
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
            _retiredSources.Add(source);
        }
        _source = null;
        _sourceReady = false;
        _nodeListRequestId++;
        List<Exception> failures = [];
        try
        {
            if (cancellation is not null)
            {
                await cancellation.CancelAsync();
            }
        }
        catch (Exception error) { failures.Add(error); }
        var detailDrain = details?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        ClearDetail();
        _items.Clear();
        _parentFiles.Clear();
        ExportProgress.Visibility = Visibility.Collapsed;
        UpdateUiState();
        try { await Task.WhenAll(_scanTask, detailDrain); }
        catch (Exception error) { failures.Add(error); }
        finally
        {
            cancellation?.Dispose();
            _scanTask = Task.CompletedTask;
        }
        foreach (var owner in _retiredSources.ToArray())
        {
            try { await owner.DisposeAsync(); _retiredSources.Remove(owner); }
            catch (Exception error) { failures.Add(error); }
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
        var exportDrain = _exporter.DisposeAsync();
        List<Exception> failures = [];
        try { await ResetExploreAsync(); }
        catch (Exception error) { failures.Add(error); }
        try { await exportDrain; }
        catch (Exception error) { failures.Add(error); }
        if (failures.Count == 0)
        {
            completion.TrySetResult();
        }
        else
        {
            completion.TrySetException(new AggregateException("Script pane retirement failed.", failures));
        }
    }

    /// <summary>Opens a loose script through the shared folder owner, preserving the existing single-file action.</summary>
    private async void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = await FilePickerHelper.PickFileAsync(ScriptPickerExtensions);
            if (path is null || _disposed || MainWindow.Instance is not { } window)
            {
                return;
            }
            if (ScriptAssetParser.ClassifyEntryName(Path.GetFileName(path)) is null)
            {
                window.SetLocalizedStatus("Status.ScriptUnsupportedSuffix", Path.GetFileName(path));
                return;
            }
            var directory = Path.GetDirectoryName(path)!;
            await window.OpenExploreSourceAsync(directory, false);
            if (_source is not { } source || !IsCurrent(source))
            {
                return;
            }
            await LoadSourceAsync(directory, source.Snapshot, true, path);
            if (_source is not { } selectedSource || !IsCurrent(selectedSource) || !_sourceReady
                || !ReferenceEquals(selectedSource.Snapshot, source.Snapshot))
            {
                return;
            }
            var entry = _parentFiles.OfType<ScriptFileEntry>().FirstOrDefault(candidate =>
                string.Equals(candidate.Source.FileSystemPath, path, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                window.SetLocalizedStatus("Status.ScriptFileUnavailable", Path.GetFileName(path));
                return;
            }
            FilesListView.SelectedItem = entry;
            window.SetLocalizedStatus("Status.ScriptFileLoaded", Path.GetFileName(path));
        }
        catch (Exception error)
        {
            if (!_disposed)
            {
                MainWindow.Instance?.SetLocalizedStatus("Status.ScriptScanFailed", error.Message);
            }
        }
    }

    /// <summary>Opens a folder through the window's shared Explore session.</summary>
    private async void InputBrowse_Click(object sender, RoutedEventArgs e)
    {
        var path = await FolderPickerHelper.PickFolderAsync();
        if (!_disposed && path is not null && MainWindow.Instance is { } window)
        {
            await window.OpenExploreSourceAsync(path, false);
        }
    }

    /// <summary>Opens every archive family already supported by the script catalog.</summary>
    private async void SelectArchive_Click(object sender, RoutedEventArgs e)
    {
        var path = await FilePickerHelper.PickFileAsync(ScriptArchiveCatalog.PickerExtensions);
        if (!_disposed && path is not null && MainWindow.Instance is { } window)
        {
            await window.OpenExploreSourceAsync(path, true);
        }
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
        try
        {
            var entries = await Task.Run(() =>
            {
                if (selectedFile is not null)
                {
                    var entry = CreateUnparsedEntry(ScriptSourceScanner.ScanFile(selectedFile, source, token));
                    PopulateMetadata(entry);
                    token.ThrowIfCancellationRequested();
                    return new List<IListEntry> { entry };
                }
                var assets = directory ? ScriptSourceScanner.ScanDirectory(path, source, token)
                    : ScriptSourceScanner.ScanArchive(path, source, token);
                var loaded = new List<IListEntry>(assets.Count);
                foreach (var asset in assets)
                {
                    token.ThrowIfCancellationRequested();
                    loaded.Add(CreateEntryWithMetadata(asset));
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
            MainWindow.Instance?.SetLocalizedStatus("Status.ScriptsFound", entries.Count, Path.GetFileName(path));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { /* Replacement is expected. */ }
        catch (Exception error)
        {
            if (IsCurrent(source))
            {
                MainWindow.Instance?.SetLocalizedStatus("Status.ScriptScanFailed", error.Message);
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
            _items.Add(entry);
        }

        UpdateUiState();
    }

    private static IListEntry CreateEntryWithMetadata(ScriptScanAsset asset)
    {
        var entry = CreateUnparsedEntry(asset);
        try
        {
            PopulateMetadata(entry);
        }
        catch (Exception error)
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
            Source = asset.Source, Reference = asset.Reference
        },
        ScriptAssetKind.Trg => new TrgFileEntry
        {
            FileName = asset.Source.EntryName, FilePath = asset.Source.DisplayName,
            Source = asset.Source, Reference = asset.Reference
        },
        _ => throw new ArgumentOutOfRangeException(nameof(asset), asset.Kind, "Unknown script asset kind.")
    };

    private static void PopulateMetadata(IListEntry entry)
    {
        switch (entry)
        {
            case TrgFileEntry trgEntry:
                var trg = ScriptAssetParser.ParseTrg(trgEntry.Source);
                trgEntry.CachedParsedFile = trg;
                trgEntry.NodeCount = trg.NodeCount;
                trgEntry.VersionDisplay = $"{trg.VersionMajor}.{trg.VersionMinor}";
                break;
            case QbFileEntry qbEntry:
                var qb = ScriptAssetParser.ParseQb(qbEntry.Source);
                qbEntry.CachedParsedFile = qb;
                qbEntry.NodeCount = qb.Items.Count;
                qbEntry.VersionDisplay = "QB";
                break;
        }
    }

    private async void OutputBrowse_Click(object sender, RoutedEventArgs e)
    {
        var path = await FolderPickerHelper.PickFolderAsync();
        if (path == null || _disposed)
        {
            return;
        }

        _outputDir = path;
        _outputManuallySet = true;
        OutputPathText.Text = _outputDir;
        UpdateUiState();
    }

    private void DefaultOutputToInput(string dir)
    {
        if (_outputManuallySet)
        {
            return;
        }

        _outputDir = dir;
        OutputPathText.Text = dir;
        UpdateUiState();
    }

    /// <summary>Reflects current browsing and independent export admission without changing the captured job.</summary>
    private void UpdateUiState()
    {
        var hasFiles = _parentFiles.Count > 0;
        var hasOutput = !string.IsNullOrEmpty(_outputDir);

        EmptyStatePanel.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;
        FileListCard.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        ExportButton.IsEnabled = !_disposed && _sourceReady && !_exporter.IsBusy && hasFiles && hasOutput;
        ExportButton.Visibility = _exporter.IsBusy ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = _exporter.IsBusy ? Visibility.Visible : Visibility.Collapsed;
    }

    // File selection populates the node list; node selection populates details.

    /// <summary>Prepares one file's child list at a time and rejects obsolete selections and sources.</summary>
    private async void FilesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_source is not { } source || !IsCurrent(source) || _details is not { } details)
        {
            return;
        }
        var selected = FilesListView.SelectedItem;
        _detailPresenter.ShowSelection(selected);
        var requestId = ++_nodeListRequestId;
        _nodeItems.Clear();
        NodesPlaceholderText.Text = "Select a file to list its nodes.";
        NodesPlaceholderText.Visibility = Visibility.Visible;
        if (selected is not (TrgFileEntry or QbFileEntry))
        {
            details.Cancel();
            return;
        }
        try
        {
            await details.RunAsync(_ => selected switch
            {
                TrgFileEntry trg => GetTrgChildren(trg),
                QbFileEntry qb => GetQbChildren(qb),
                _ => []
            }, children =>
            {
                if (!IsCurrent(source) || requestId != _nodeListRequestId)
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
                foreach (var child in children)
                {
                    _nodeItems.Add(child);
                }
                NodesPlaceholderText.Text = children.Count > 0 ? "Select a file to list its nodes." : "No nodes in this file.";
                NodesPlaceholderText.Visibility = children.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
                _detailPresenter.ShowSelection(selected);
            }, source.Snapshot.CancellationToken);
        }
        catch (Exception error)
        {
            if (IsCurrent(source) && requestId == _nodeListRequestId)
            {
                MainWindow.Instance?.SetLocalizedStatus("Status.ScriptScanFailed", error.Message);
            }
        }
    }

    private void NodesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NodesListView.SelectedItem is { } node)
        {
            _detailPresenter.ShowSelection(node);
        }
    }

    private static List<IListEntry> GetTrgChildren(TrgFileEntry parent)
    {
        if (parent.CachedChildren == null)
        {
            if (parent.CachedParsedFile == null)
            {
                try
                {
                    parent.CachedParsedFile = ScriptAssetParser.ParseTrg(parent.Source);
                }
                catch
                {
                    parent.CachedChildren = [];
                    return [];
                }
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

    private static List<IListEntry> GetQbChildren(QbFileEntry parent)
    {
        if (parent.CachedChildren == null)
        {
            if (parent.CachedParsedFile == null)
            {
                try
                {
                    parent.CachedParsedFile = ScriptAssetParser.ParseQb(parent.Source);
                }
                catch
                {
                    parent.CachedChildren = [];
                    return [];
                }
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
        _nodeItems.Clear();
        NodesPlaceholderText.Text = "Select a file to list its nodes.";
        NodesPlaceholderText.Visibility = Visibility.Visible;
        _detailPresenter.Clear();
    }

    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_source is not { } source || !IsCurrent(source) || !_sourceReady)
        {
            return;
        }
        await _exporter.ExportAsync(
            _parentFiles,
            _outputDir,
            DispatcherQueue,
            source,
            () => IsCurrent(source),
            MainWindow.Instance?.Localization.Language.Catalog.GetString("Script.Exporting") ?? "Exporting scripts");
    }

    /// <summary>Cancels the accepted job while retaining its source until the worker exits.</summary>
    private void CancelButton_Click(object sender, RoutedEventArgs e) => _exporter.Cancel();

}
