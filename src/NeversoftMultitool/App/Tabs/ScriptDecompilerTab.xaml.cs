using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Script;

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
    private readonly Dictionary<CancellationTokenSource, TaskCompletionSource> _loadDrains = [];
    private readonly HashSet<Task> _detailTasks = [];
    private readonly ObservableCollection<IListEntry> _items = [];
    private readonly ObservableCollection<IListEntry> _nodeItems = [];
    private readonly List<IListEntry> _parentFiles = [];
    private bool _disposed;
    private CancellationTokenSource? _loadCts;
    private int _nodeListRequestId;
    private string _outputDir = string.Empty;
    private bool _outputManuallySet;
    private long _sourceGeneration;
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

    /// <summary>Clears stale browsing previews when the window publishes another source.</summary>
    internal Task ResetExploreAsync()
    {
        _sourceGeneration++;
        _loadCts?.Cancel();
        _nodeListRequestId++;
        ClearDetail();
        _items.Clear();
        _parentFiles.Clear();
        ExportProgress.Visibility = Visibility.Collapsed;
        UpdateUiState();
        return Task.CompletedTask;
    }

    /// <summary>Starts retirement for callers that cannot await; the window uses the retained asynchronous drain.</summary>
    public void Dispose() => _ = ObserveDisposalAsync();

    /// <summary>Observes synchronous callers' asynchronous cleanup without dropping failures.</summary>
    /// <returns>Completion after the retained shutdown task has been observed.</returns>
    private async Task ObserveDisposalAsync()
    {
        try
        {
            await DisposeAsync();
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError("Script pane retirement failed: {0}", error);
        }
    }

    /// <summary>Stops new pane work and drains every accepted export, scan and detail parse.</summary>
    /// <returns>The retained shutdown task, including failures from any outstanding operation.</returns>
    public ValueTask DisposeAsync()
    {
        if (_disposeTask is not null)
        {
            return new ValueTask(_disposeTask);
        }
        _disposed = true;
        _sourceGeneration++;
        _loadCts?.Cancel();
        _nodeListRequestId++;
        _disposeTask = Task.WhenAll(_loadDrains.Values.Select(completion => completion.Task)
            .Concat(_detailTasks).Append(_exporter.DisposeAsync().AsTask()));
        return new ValueTask(_disposeTask);
    }

    private async void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        CancellationTokenSource? cts = null;
        try
        {
            var path = await FilePickerHelper.PickFileAsync(ScriptPickerExtensions);
            if (path == null || _disposed)
            {
                return;
            }

            var directory = Path.GetDirectoryName(path)!;
            if (MainWindow.Instance is { } window)
            {
                await window.OpenExploreSourceAsync(directory, false);
            }

            var loadCts = cts = BeginLoad(directory, directory);
            var kind = ScriptAssetParser.ClassifyEntryName(Path.GetFileName(path));
            if (kind == null)
            {
                throw new InvalidDataException(
                    $"'{Path.GetFileName(path)}' does not have a supported script suffix.");
            }

            var entry = await Task.Run(() =>
            {
                loadCts.Token.ThrowIfCancellationRequested();
                return CreateParsedEntry(new FileSystemAssetSource(path), kind.Value);
            }, loadCts.Token);

            if (!IsCurrentLoad(cts))
            {
                return;
            }

            PublishEntries([entry]);
            MainWindow.Instance?.SetStatus($"Loaded {Path.GetFileName(path)}.");
        }
        catch (OperationCanceledException)
        {
            // Cancellation is the expected outcome of a superseded request.
        }
        catch (Exception ex)
        {
            if (!_disposed && (cts == null || IsCurrentLoad(cts)))
            {
                MainWindow.Instance?.SetStatus($"Failed to parse: {ex.Message}");
            }
        }
        finally
        {
            ReleaseLoad(cts);
        }
    }

    /// <summary>Opens a source through the window's shared Explore session.</summary>
    private async void InputBrowse_Click(object sender, RoutedEventArgs e)
    {
        var path = await FolderPickerHelper.PickFolderAsync();
        if (!_disposed && path is not null && MainWindow.Instance is { } window)
        {
            await window.OpenExploreSourceAsync(path, false);
        }
    }

    /// <summary>Loads the shared Explore source using the existing native scan and preview pipeline.</summary>
    internal async Task LoadExploreFolderAsync(string path)
    {
        if (_disposed)
        {
            return;
        }
        CancellationTokenSource? cts = null;
        try
        {
            var loadCts = cts = BeginLoad(path, path);
            var entries = await Task.Run(() =>
            {
                var loaded = new List<IListEntry>();
                // Recursive to match the texture and mesh scanners, so one Explore source feeds every
                // destination. Without it a build folder shows meshes and images but no scripts, because
                // they sit a directory deeper; the full-path tie-breaker below already assumes the
                // duplicate file names only a recursive walk can produce.
                var scripts = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                    .Select(filePath => (
                        FilePath: filePath,
                        Kind: ScriptAssetParser.ClassifyEntryName(Path.GetFileName(filePath))))
                    .Where(static candidate => candidate.Kind != null)
                    .OrderBy(static candidate => Path.GetFileName(candidate.FilePath),
                        StringComparer.OrdinalIgnoreCase)
                    .ThenBy(static candidate => candidate.FilePath, StringComparer.Ordinal)
                    .ToArray();

                foreach (var (filePath, kind) in scripts)
                {
                    loadCts.Token.ThrowIfCancellationRequested();
                    loaded.Add(CreateEntryWithMetadata(
                        new FileSystemAssetSource(filePath), kind!.Value));
                }

                return loaded;
            }, loadCts.Token);

            if (!IsCurrentLoad(cts))
            {
                return;
            }

            PublishEntries(entries);
            MainWindow.Instance?.SetStatus(entries.Count == 0
                ? $"{Path.GetFileName(path)}: no script files found."
                : $"Found {entries.Count} script file(s) in {Path.GetFileName(path)}.");
        }
        catch (OperationCanceledException)
        {
            // Cancellation is the expected outcome of a superseded request.
        }
        catch (Exception ex)
        {
            if (!_disposed && (cts == null || IsCurrentLoad(cts)))
            {
                MainWindow.Instance?.SetStatus($"Failed to scan folder: {ex.Message}");
            }
        }
        finally
        {
            ReleaseLoad(cts);
        }
    }

    /// <summary>Opens a source through the window's shared Explore session.</summary>
    private async void SelectArchive_Click(object sender, RoutedEventArgs e)
    {
        var path = await FilePickerHelper.PickFileAsync(ScriptArchiveCatalog.PickerExtensions);
        if (!_disposed && path is not null && MainWindow.Instance is { } window)
        {
            await window.OpenExploreSourceAsync(path, true);
        }
    }

    /// <summary>Loads the shared Explore source using the existing native scan and preview pipeline.</summary>
    internal async Task LoadExploreArchiveAsync(string path)
    {
        if (_disposed)
        {
            return;
        }
        CancellationTokenSource? cts = null;
        try
        {
            var loadCts = cts = BeginLoad(path, Path.GetDirectoryName(path));
            var result = await Task.Run(() =>
            {
                using var catalog = ScriptArchiveCatalog.Open(path, loadCts.Token);
                var loaded = new List<IListEntry>(catalog.Candidates.Count);
                var unreadable = 0;

                foreach (var candidate in catalog.Candidates)
                {
                    loadCts.Token.ThrowIfCancellationRequested();
                    try
                    {
                        // Archive sources are lazy. Buffer each script before the
                        // catalog is disposed so preview/export never depends on a
                        // live archive handle after this load operation completes.
                        var source = ScriptAssetParser.Materialize(candidate.Source);
                        loaded.Add(CreateEntryWithMetadata(source, candidate.Kind));
                    }
                    catch (Exception ex) when (ex is InvalidDataException or IOException
                                                   or EndOfStreamException or ArgumentException
                                                   or OverflowException)
                    {
                        unreadable++;
                    }
                }

                return new ArchiveLoadResult(loaded, unreadable);
            }, loadCts.Token);

            if (!IsCurrentLoad(cts))
            {
                return;
            }

            PublishEntries(result.Entries);
            var archiveName = Path.GetFileName(path);
            var failureSuffix = result.UnreadableCount switch
            {
                0 => string.Empty,
                1 => " (1 unreadable entry)",
                _ => $" ({result.UnreadableCount} unreadable entries)"
            };
            MainWindow.Instance?.SetStatus(result.Entries.Count == 0
                ? $"{archiveName}: no script files found{failureSuffix}."
                : $"Found {result.Entries.Count} script file(s) in {archiveName}{failureSuffix}.");
        }
        catch (OperationCanceledException)
        {
            // Cancellation is the expected outcome of a superseded request.
        }
        catch (Exception ex)
        {
            if (!_disposed && (cts == null || IsCurrentLoad(cts)))
            {
                MainWindow.Instance?.SetStatus($"Failed to scan archive: {ex.Message}");
            }
        }
        finally
        {
            ReleaseLoad(cts);
        }
    }

    /// <summary>Supersedes prior presentation while tracking this scan through its final UI continuation.</summary>
    /// <param name="inputPath">The source path displayed for the new scan.</param>
    /// <param name="defaultOutputDirectory">The default destination when the user has not chosen one.</param>
    /// <returns>The cancellation owner released by the scan's finally block.</returns>
    private CancellationTokenSource BeginLoad(string inputPath, string? defaultOutputDirectory)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _sourceGeneration++;
        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadDrains.Add(cts, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        _loadCts = cts;
        try
        {
            ExportProgress.Visibility = Visibility.Collapsed;
            InputPathText.Text = inputPath;
            if (!string.IsNullOrEmpty(defaultOutputDirectory))
            {
                DefaultOutputToInput(defaultOutputDirectory);
            }

            ClearDetail();
            _items.Clear();
            _parentFiles.Clear();
            UpdateUiState();
            return cts;
        }
        catch
        {
            ReleaseLoad(cts);
            throw;
        }
    }

    private bool IsCurrentLoad(CancellationTokenSource cts) =>
        !_disposed && !cts.IsCancellationRequested && ReferenceEquals(_loadCts, cts);

    /// <summary>Releases a completed scan and signals any window retirement waiting for its continuation.</summary>
    /// <param name="cts">The completed scan owner, or null if no scan was admitted.</param>
    private void ReleaseLoad(CancellationTokenSource? cts)
    {
        if (cts == null)
        {
            return;
        }

        if (ReferenceEquals(_loadCts, cts))
        {
            _loadCts = null;
        }

        cts.Dispose();
        if (_loadDrains.Remove(cts, out var completion))
        {
            completion.TrySetResult();
        }
    }

    private void PublishEntries(IEnumerable<IListEntry> entries)
    {
        foreach (var entry in entries)
        {
            _parentFiles.Add(entry);
            _items.Add(entry);
        }

        UpdateUiState();
    }

    private static IListEntry CreateEntryWithMetadata(AssetSource source, ScriptAssetKind kind)
    {
        var entry = CreateUnparsedEntry(source, kind);
        try
        {
            PopulateMetadata(entry);
        }
        catch
        {
            ((BaseFileEntry)entry).Status = ExtractionStatus.Error;
        }

        return entry;
    }

    private static IListEntry CreateParsedEntry(AssetSource source, ScriptAssetKind kind)
    {
        var entry = CreateUnparsedEntry(source, kind);
        PopulateMetadata(entry);
        return entry;
    }

    private static IListEntry CreateUnparsedEntry(AssetSource source, ScriptAssetKind kind) => kind switch
    {
        ScriptAssetKind.Qb => new QbFileEntry
        {
            FileName = source.EntryName,
            FilePath = source.DisplayName,
            Source = source
        },
        ScriptAssetKind.Trg => new TrgFileEntry
        {
            FileName = source.EntryName,
            FilePath = source.DisplayName,
            Source = source
        },
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown script asset kind.")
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
        ExportButton.IsEnabled = !_disposed && !_exporter.IsBusy && hasFiles && hasOutput;
        ExportButton.Visibility = _exporter.IsBusy ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = _exporter.IsBusy ? Visibility.Visible : Visibility.Collapsed;
    }

    // ─── Selection: file → node list, node → detail ───────────────────────

    private async void FilesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }
        var selected = FilesListView.SelectedItem;
        _detailPresenter.ShowSelection(selected);

        var requestId = ++_nodeListRequestId;
        _nodeItems.Clear();
        NodesPlaceholderText.Text = "Select a file to list its nodes.";
        NodesPlaceholderText.Visibility = Visibility.Visible;

        List<IListEntry> children;
        switch (selected)
        {
            case TrgFileEntry trg:
                children = await LoadChildrenAsync(() => GetTrgChildren(trg));
                if (requestId != _nodeListRequestId)
                {
                    return;
                }

                RefreshTrgDisplay(trg);
                break;

            case QbFileEntry qb:
                children = await LoadChildrenAsync(() => GetQbChildren(qb));
                if (requestId != _nodeListRequestId)
                {
                    return;
                }

                RefreshQbDisplay(qb);
                break;

            default:
                return;
        }

        foreach (var child in children)
        {
            _nodeItems.Add(child);
        }

        NodesPlaceholderText.Text = children.Count > 0
            ? "Select a file to list its nodes."
            : "No nodes in this file.";
        NodesPlaceholderText.Visibility = children.Count > 0
            ? Visibility.Collapsed
            : Visibility.Visible;

        // The file detail may have been shown before the parse finished —
        // re-present it now that counts/version are known.
        if (ReferenceEquals(FilesListView.SelectedItem, selected))
        {
            _detailPresenter.ShowSelection(selected);
        }
    }

    private void NodesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NodesListView.SelectedItem is { } node)
        {
            _detailPresenter.ShowSelection(node);
        }
    }

    /// <summary>Retains a synchronous parser worker until it exits, including after selection or shutdown changes.</summary>
    /// <param name="load">Builds the selected file's child rows without touching controls.</param>
    /// <returns>The parsed rows; the caller checks selection identity before displaying them.</returns>
    private async Task<List<IListEntry>> LoadChildrenAsync(Func<List<IListEntry>> load)
    {
        // These legacy parsers cannot interrupt a read; retain and drain the worker instead.
        var task = Task.Run(load, CancellationToken.None);
        _detailTasks.Add(task);
        try { return await task; }
        finally { _detailTasks.Remove(task); }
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
        var generation = _sourceGeneration;
        await _exporter.ExportAsync(
            _parentFiles,
            _outputDir,
            DispatcherQueue,
            () => !_disposed && generation == _sourceGeneration,
            MainWindow.Instance?.Localization.Language.Catalog.GetString("Script.Exporting") ?? "Exporting scripts");
    }

    /// <summary>Cancels the accepted job while retaining its source until the worker exits.</summary>
    private void CancelButton_Click(object sender, RoutedEventArgs e) => _exporter.Cancel();

    private sealed record ArchiveLoadResult(
        IReadOnlyList<IListEntry> Entries,
        int UnreadableCount);
}
