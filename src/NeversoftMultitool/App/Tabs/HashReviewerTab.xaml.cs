using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Windows.ApplicationModel.DataTransfer;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Texture.Psx;
using NeversoftMultitool.Core.QbKey;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Concurrency;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Inspection;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.WinUI.Workflows;
using Slfx77.Multitool.WinUI.Workspaces;

namespace NeversoftMultitool;

public sealed partial class HashReviewerTab : UserControl, IAsyncDisposable
{
    private const int PageSize = 10;
    private const string SessionFileName = "review_session.json";

    private static readonly JsonSerializerOptions SessionJsonOptions = new()
    {
        WriteIndented = true
    };

    private List<HashReviewEntry> _allEntries = [];
    private readonly BrowserFilterController<HashCandidate> _candidateSearch = new(CandidateSearchFields);
    private List<HashCandidate>? _candidateSource;
    private bool _candidateSearchDisposed;

    private string _buildsDir = "";
    private string _candidateFilter = "";
    private int _candidatePage;
    private string _candidatesPath = "";
    private int _currentIndex = -1;
    private List<HashReviewEntry> _reviewQueue = [];
    private ReviewSession _session = new();
    private readonly LatestOnlyJob _preview = new(1);
    private readonly ExclusiveWorkflowOperation _inputActions;
    private ScopedWindowWorkflowServices? _inputStatus;
    private long _previewRevision;
    private long _inputRevision;
    private bool _inputChanging;
    private bool _disposed;
    private bool _layoutDisposalAttempted;
    private Exception? _layoutDisposalFailure;
    private Task? _disposal;
    private ScopedWindowWorkflowServices? _window;
    private ToolWorkspace? _page;

    /// <summary>Whether the texture panel is folded or not yet made, so no preview is read.</summary>
    private bool PreviewHidden => _page?.Panel is not { IsOpen: true };

    /// <summary>Creates retained review controls and connects shared search and preview-panel notifications.</summary>
    public HashReviewerTab()
    {
        InitializeComponent();
        _inputActions = new ExclusiveWorkflowOperation(UpdateInputUiState, UpdateInputUiState, ReportInputFailure);
        CandidateSearchToolbar.SearchChanged += CandidateSearchChanged;
    }

    /// <summary>Notifies the window status controller after an existing input or request authority changes.</summary>
    internal Action? StatusAuthorityChanged { get; set; }

    /// <summary>Borrows the window's services and live layout localization without changing review data or preview ownership.</summary>
    /// <param name="window">The same window owner used for picker and status presentation throughout this pane's lifetime.</param>
    /// <exception cref="ArgumentNullException">The window services are null.</exception>
    /// <exception cref="ObjectDisposedException">The pane has begun disposal.</exception>
    /// <exception cref="InvalidOperationException">The pane is already attached to a different window owner.</exception>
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
            throw new InvalidOperationException("Hash Reviewer is already attached to a different window.");
        }
        _window = window;
        Slfx77.Multitool.WinUI.Localization.Localization.SetContext(HashDetails, window.Localization);
        CandidateSearchToolbar.InitializeSearch(window.Localization);
        ComposePage(window.Localization);
    }

    /// <summary>Moves the parts into the shared tool page: inputs at the top, the review in the middle, the texture at the right.</summary>
    /// <param name="localization">The window's display language.</param>
    private void ComposePage(Slfx77.Multitool.WinUI.Localization.LocalizationController localization)
    {
        PartsHolder.Children.Clear();
        var page = _page = new ToolWorkspace(localization, "HashReviewer", hasOptions: true,
            panelName: catalog => catalog.GetString("HashReviewer.Texture"));
        page.AddField("Builds", catalog => catalog.GetString("HashReviewer.Field.Builds"), BuildsDirText, BuildsBrowseButton);
        page.AddField("Candidates", catalog => catalog.GetString("HashReviewer.Field.Candidates"), CandidatesPathText, CandidatesBrowseButton);
        page.Bar.Add(ExportButton);
        page.Bar.Add(new Grid(), stretches: true);
        page.Bar.Add(ReviewProgress);
        page.Bar.Add(ProgressText);
        page.Body = ReviewBody;
        page.Options.Children.Add(TexturePane);
        foreach (var command in HashCommands.Children.ToArray())
        {
            HashCommands.Children.Remove(command);
            page.Actions.Children.Add(command);
        }
        page.Panel!.OpenChanged += PreviewPanelCollapsedChanged;
        Content = page;
    }

    /// <summary>Cancels hidden texture work or reloads the current hash without changing candidates, paging or review inputs.</summary>
    /// <param name="sender">The retained shared preview panel.</param>
    /// <param name="args">The panel's session-only collapse-state notification.</param>
    private void PreviewPanelCollapsedChanged(object? sender, EventArgs args)
    {
        if (_disposed || _inputChanging)
        {
            return;
        }
        if (PreviewHidden)
        {
            InvalidatePreview();
            return;
        }
        if ((uint)_currentIndex < (uint)_reviewQueue.Count)
        {
            _ = LoadTexturePreviewAsync(_reviewQueue[_currentIndex]);
        }
    }

    /// <summary>Gets the borrowed services required before the window presents this pane.</summary>
    /// <exception cref="InvalidOperationException">The window has not configured this pane.</exception>
    private ScopedWindowWorkflowServices WindowServices => _window
        ?? throw new InvalidOperationException("Hash Reviewer window services have not been configured.");

    /// <summary>Captures the current independent review inputs for a queued status publication.</summary>
    /// <remarks>Input identity governs expiry; cancellation must not suppress retained diagnostics.</remarks>
    private ScopedWindowWorkflowServices StatusServices
    {
        get
        {
            var revision = _inputRevision;
            return WindowServices.WithStatusAuthority(() => !_disposed && revision == _inputRevision, token: CancellationToken.None);
        }
    }

    // ── File Pickers ────────────────────────────────────────────────────

    /// <summary>Admits the complete independent builds-folder picker and input replacement through Shared.</summary>
    /// <param name="sender">The existing folder browse button.</param>
    /// <param name="e">The native click notification.</param>
    private async void BuildsBrowse_Click(object sender, RoutedEventArgs e)
    {
        await RunInputActionAsync(async status =>
        {
            var path = await status.PickFolderAsync();
            if (path == null || _disposed || !await RetirePreviewForInputAsync())
            {
                return;
            }

            _buildsDir = path;
            BuildsDirText.Text = _buildsDir;
            _session.BuildsDir = _buildsDir;
            TryLoadAndStart();
        });
    }

    /// <summary>Admits the complete independent candidate-file picker and input replacement through Shared.</summary>
    /// <param name="sender">The existing JSON browse button.</param>
    /// <param name="e">The native click notification.</param>
    private async void CandidatesBrowse_Click(object sender, RoutedEventArgs e)
    {
        await RunInputActionAsync(async status =>
        {
            var path = await status.PickFileAsync([".json"]);
            if (path == null || _disposed || !await RetirePreviewForInputAsync())
            {
                return;
            }

            _candidatesPath = path;
            CandidatesPathText.Text = _candidatesPath;
            _session.CandidatesPath = _candidatesPath;
            TryLoadAndStart();
        });
    }

    /// <summary>Captures pane authority before Shared admits one complete picker, retirement and input-commit action.</summary>
    /// <param name="action">The existing picker and its domain-specific path assignment and review loading.</param>
    /// <returns>Completion after the accepted action and presentation callbacks drain; busy/closed requests do nothing.</returns>
    private Task RunInputActionAsync(Func<ScopedWindowWorkflowServices, Task> action)
    {
        if (_disposed || _inputActions.IsBusy)
        {
            return Task.CompletedTask;
        }
        // Review inputs are independent of Explore; a successful replacement must not expire its own picker diagnostic.
        var status = WindowServices.WithStatusAuthority(() => !_disposed, token: CancellationToken.None);
        _inputStatus = status;
        return _inputActions.RunAsync(async () =>
        {
            if (!_disposed)
            {
                await action(status);
            }
        });
    }

    /// <summary>Disables both input commands for the whole admitted action without changing review confirmation controls.</summary>
    private void UpdateInputUiState()
    {
        BuildsBrowseButton.IsEnabled = !_disposed && !_inputActions.IsBusy;
        CandidatesBrowseButton.IsEnabled = !_disposed && !_inputActions.IsBusy;
    }

    /// <summary>Reports picker/action failures through captured independent pane authority, preserving existing preview errors.</summary>
    /// <param name="error">The original action or presentation-callback failure supplied by Shared.</param>
    private void ReportInputFailure(Exception error)
    {
        Trace.TraceError("Hash Reviewer input action failed: {0}", error);
        if (!_disposed)
        {
            _inputStatus?.SetStatusResource("HashReviewer.LoadFailed", error.Message);
        }
    }

    // ── Loading ─────────────────────────────────────────────────────────

    private void TryLoadAndStart()
    {
        if (_disposed || string.IsNullOrEmpty(_buildsDir) || string.IsNullOrEmpty(_candidatesPath))
        {
            return;
        }

        try
        {
            LoadCandidates();
            LoadSession();
            BuildReviewQueue();
            NavigateToCurrentHash();
            UpdateUiState();
        }
        catch (Exception ex)
        {
            StatusServices.SetStatusResource("HashReviewer.LoadFailed", ex.Message);
        }
    }

    private void LoadCandidates()
    {
        var json = File.ReadAllText(_candidatesPath);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var hashes = root.GetProperty("hashes");

        _allEntries = [];

        foreach (var prop in hashes.EnumerateObject())
        {
            var hashHex = prop.Name;
            var entry = prop.Value;

            var candidates = new List<HashCandidate>();
            if (entry.TryGetProperty("candidates", out var candidatesArr))
            {
                foreach (var c in candidatesArr.EnumerateArray())
                {
                    candidates.Add(new HashCandidate
                    {
                        Name = c.GetProperty("name").GetString() ?? "",
                        Score = c.GetProperty("score").GetInt32(),
                        Length = c.GetProperty("length").GetInt32()
                    });
                }
            }

            var files = Array.Empty<string>();
            if (entry.TryGetProperty("files", out var filesArr))
            {
                files = filesArr.EnumerateArray()
                    .Select(f => f.GetString() ?? "")
                    .ToArray();
            }

            _allEntries.Add(new HashReviewEntry
            {
                HashHex = hashHex,
                HashValue = Convert.ToUInt32(hashHex.Replace("0x", ""), 16),
                Type = entry.TryGetProperty("type", out var t) ? t.GetString() ?? "unknown" : "unknown",
                Files = files,
                Candidates = candidates
            });
        }

        StatusServices.SetStatusResource("HashReviewer.Loaded", _allEntries.Count);
    }

    private void LoadSession()
    {
        var sessionPath = GetSessionPath();
        if (!File.Exists(sessionPath))
        {
            _session = new ReviewSession
            {
                BuildsDir = _buildsDir,
                CandidatesPath = _candidatesPath
            };
            return;
        }

        try
        {
            var json = File.ReadAllText(sessionPath);
            _session = JsonSerializer.Deserialize<ReviewSession>(json) ?? new ReviewSession();
            _session.BuildsDir = _buildsDir;
            _session.CandidatesPath = _candidatesPath;
        }
        catch
        {
            _session = new ReviewSession
            {
                BuildsDir = _buildsDir,
                CandidatesPath = _candidatesPath
            };
        }
    }

    private void BuildReviewQueue()
    {
        // Filter out already confirmed/skipped, and already in QbKey dictionary
        _reviewQueue = _allEntries
            .Where(e => !_session.Confirmed.ContainsKey(e.HashHex)
                        && !_session.Skipped.Contains(e.HashHex)
                        && QbKey.TryResolve(e.HashValue) == null)
            .OrderByDescending(e => e.Type == "texture" || e.Type == "both" ? 1 : 0)
            .ThenByDescending(e => e.Candidates.Count > 0 ? e.Candidates[0].Score : -999)
            .ThenByDescending(e => e.Candidates.Count)
            .ToList();

        // Resume from current hash if saved
        _currentIndex = 0;
        if (_session.CurrentHash != null)
        {
            var idx = _reviewQueue.FindIndex(e => e.HashHex == _session.CurrentHash);
            if (idx >= 0)
            {
                _currentIndex = idx;
            }
        }
    }

    // ── Navigation ──────────────────────────────────────────────────────

    /// <summary>Retains the existing per-hash query reset while presenting one original review occurrence.</summary>
    private void NavigateToCurrentHash()
    {
        if (_disposed || _inputChanging)
        {
            return;
        }
        InvalidatePreview();
        _candidatePage = 0;
        _candidateFilter = "";
        CandidateSearchToolbar.Query = "";
        _candidateSearch.SetFilter(_candidateFilter);

        if (_reviewQueue.Count == 0 || _currentIndex < 0 || _currentIndex >= _reviewQueue.Count)
        {
            HashDetails.Clear();
            UpdateCandidatesPage();
            var queueComplete = _allEntries.Count > 0 && _reviewQueue.Count == 0;
            WindowServices.Localization.Bind(EmptyStateHeading, TextBlock.TextProperty,
                queueComplete ? "HashReviewer.QueueComplete" : "UI.NoCandidatesLoaded");
            if (queueComplete)
            {
                WindowServices.Localization.Bind(EmptyStateDescription, TextBlock.TextProperty, "HashReviewer.Progress",
                    _session.Confirmed.Count, _session.Confirmed.Count + _session.Skipped.Count, _allEntries.Count);
            }
            else
            {
                WindowServices.Localization.Bind(EmptyStateDescription, TextBlock.TextProperty,
                    "UI.LoadAReviewCandidatesJsonFileAndSetTheBuildsDirectoryToBegin");
            }
            EmptyStatePanel.Visibility = Visibility.Visible;
            ReviewCard.Visibility = Visibility.Collapsed;
            ReviewProgress.Visibility = Visibility.Collapsed;
            UpdateNavigationButtons();
            return;
        }

        var entry = _reviewQueue[_currentIndex];
        _session.CurrentHash = entry.HashHex;

        PresentHashDetails(entry);

        var totalReviewed = _session.Confirmed.Count + _session.Skipped.Count;
        var total = _allEntries.Count;
        LiveText.Bind(ProgressText, TextBlock.TextProperty, "HashReviewer.Progress",
            _session.Confirmed.Count, totalReviewed, total);

        // Update progress bar
        ReviewProgress.Visibility = Visibility.Visible;
        ReviewProgress.Value = total > 0 ? (double)totalReviewed / total * 100 : 0;

        // Update candidates
        UpdateCandidatesPage();

        // Load texture preview
        _ = LoadTexturePreviewAsync(entry);

        EmptyStatePanel.Visibility = Visibility.Collapsed;
        ReviewCard.Visibility = Visibility.Visible;
        UpdateNavigationButtons();

        ManualEntryText.Text = "";
    }

    /// <summary>Copies the selected hash's metadata into the shared native property view without retaining review inputs.</summary>
    /// <param name="entry">The current review occurrence; names and repeated filenames retain their original order.</param>
    /// <remarks>
    /// The nonnavigable domain identifies this input revision, not a game record or a new source owner.
    /// Three copied fields keep the document's row count constant even for large filename lists.
    /// Language changes resolve labels and known types in place while preserving identifiers and filenames.
    /// </remarks>
    private void PresentHashDetails(HashReviewEntry entry)
    {
        var type = entry.Type switch
        {
            "mesh" => DocumentText.Resource("HashReviewer.TypeMesh"),
            "texture" => DocumentText.Resource("HashReviewer.TypeTexture"),
            "both" => DocumentText.Resource("HashReviewer.TypeBoth"),
            "unknown" => DocumentText.Resource("HashReviewer.TypeUnknown"),
            _ => DocumentText.Raw(entry.Type)
        };
        var files = entry.Files.Length == 0
            ? DocumentText.Resource("HashReviewer.FilesNone")
            : DocumentText.Raw(string.Join("\n", entry.Files));
        var domain = new InspectionDomain(new object(), _inputRevision, new object(), new object(), new object(), 0);
        HashDetails.SetDocument(new StructuredDocument(domain, DocumentText.Resource("HashReviewer.DetailsTitle"),
            facts:
            [
                new DocumentProperty(DocumentText.Resource("HashReviewer.HashLabel"), DocumentText.Raw(entry.HashHex)),
                new DocumentProperty(DocumentText.Resource("HashReviewer.TypeLabel"), type),
                new DocumentProperty(DocumentText.Resource("HashReviewer.FilesLabel"), files)
            ]));
    }

    /// <summary>Supplies only the existing candidate name for the retained shared search projection.</summary>
    /// <param name="candidate">An original ranked candidate; search never clones or changes its name.</param>
    /// <returns>A single invariant name field without score, length, hash or localized presentation text.</returns>
    private static string?[] CandidateSearchFields(HashCandidate candidate)
    {
        return [candidate.Name];
    }

    /// <summary>Applies the original trimmed, ordinal case-insensitive name query before resetting its page.</summary>
    /// <param name="sender">The retained shared search toolbar.</param>
    /// <param name="args">The native or programmatic query-change notification.</param>
    private void CandidateSearchChanged(object? sender, EventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        _candidateFilter = CandidateSearchToolbar.Query.Trim();
        _candidatePage = 0;
        _candidateSearch.SetFilter(_candidateFilter);
        UpdateCandidatesPage();
    }

    /// <summary>Presents ten original candidates using one shared projection for both page rows and counts.</summary>
    /// <remarks>Ranking and review membership remain application-owned; paging never reparses input or changes candidates.</remarks>
    private void UpdateCandidatesPage()
    {
        if (_disposed || _reviewQueue.Count == 0 || _currentIndex < 0 || _currentIndex >= _reviewQueue.Count)
        {
            CandidatesListView.ItemsSource = null;
            _candidateSource = null;
            if (!_candidateSearchDisposed)
            {
                _candidateSearch.ReplaceItems([]);
            }
            PrevPageButton.IsEnabled = false;
            NextPageButton.IsEnabled = false;
            return;
        }
        var entry = _reviewQueue[_currentIndex];
        var allCandidates = entry.Candidates;

        if (!ReferenceEquals(_candidateSource, allCandidates))
        {
            _candidateSearch.ReplaceItems(allCandidates);
            _candidateSource = allCandidates;
        }
        var filtered = _candidateSearch.VisibleItems;

        var totalFiltered = filtered.Count;
        var startIdx = _candidatePage * PageSize;
        var pageItems = filtered.Skip(startIdx).Take(PageSize).ToList();

        CandidatesListView.ItemsSource = pageItems;

        if (totalFiltered == 0)
        {
            if (string.IsNullOrEmpty(_candidateFilter))
            {
                LiveText.Bind(CandidatesHeaderText, TextBlock.TextProperty, "HashReviewer.CandidatesNone");
            }
            else
            {
                LiveText.Bind(CandidatesHeaderText, TextBlock.TextProperty, "HashReviewer.CandidatesNoMatches",
                    _candidateFilter);
            }
            LiveText.SetValue(PageInfoText, TextBlock.TextProperty, string.Empty);
        }
        else
        {
            var endIdx = Math.Min(startIdx + PageSize, totalFiltered);
            if (string.IsNullOrEmpty(_candidateFilter))
            {
                LiveText.Bind(CandidatesHeaderText, TextBlock.TextProperty, "HashReviewer.CandidatesRange",
                    startIdx + 1, endIdx, totalFiltered);
            }
            else
            {
                LiveText.Bind(CandidatesHeaderText, TextBlock.TextProperty, "HashReviewer.CandidatesFilteredRange",
                    startIdx + 1, endIdx, totalFiltered, allCandidates.Count);
            }
            LiveText.Bind(PageInfoText, TextBlock.TextProperty, "HashReviewer.Page",
                _candidatePage + 1, (totalFiltered + PageSize - 1) / PageSize);
        }

        PrevPageButton.IsEnabled = _candidatePage > 0;
        NextPageButton.IsEnabled = startIdx + PageSize < totalFiltered;
    }

    /// <summary>Tracks captured texture lookup, publication and channel completion through Shared's retained latest-only action.</summary>
    /// <param name="entry">The original selected hash row, retained solely for publication authority.</param>
    /// <returns>Completion after lookup, publication and accepted image-channel conversion settle.</returns>
    private async Task LoadTexturePreviewAsync(HashReviewEntry entry)
    {
        if (_disposed || _inputChanging || PreviewHidden)
        {
            return;
        }
        var revision = _previewRevision;
        var buildsDir = _buildsDir;
        var files = entry.Files.ToArray();
        var hash = entry.HashValue;
        var admitted = false;
        try
        {
            // These synchronous branches keep their immediate presentation without queuing a parser.
            if (entry.Type == "mesh")
            {
                LiveText.Bind(TextureDimensionsText, TextBlock.TextProperty, "HashReviewer.MeshOnly");
                return;
            }

            if (files.Length == 0 || string.IsNullOrEmpty(buildsDir))
            {
                return;
            }
            TexturePreview.SetLoading(true);
            if (!IsCurrentPreview(entry, revision))
            {
                return;
            }
            var preparation = _preview.RunRetainedOnContextAsync(async token =>
            {
                try
                {
                    var result = await Task.Run(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        var diagnostics = new List<string>();
                        // Lookup owns each loose cursor; uncooperative parsing keeps this serial slot until it drains.
                        var pixels = PsxTextureReviewLookup.TryExtractFromAllFiles(buildsDir, files, hash, diagnostics);
                        token.ThrowIfCancellationRequested();
                        return (Pixels: pixels, Diagnostics: diagnostics.ToArray());
                    }, token);
                    token.ThrowIfCancellationRequested();
                    if (!IsCurrentPreview(entry, revision))
                    {
                        return;
                    }
                    if (result.Pixels is not { } image)
                    {
                        TexturePreview.Clear();
                        if (!IsCurrentPreview(entry, revision))
                        {
                            return;
                        }
                        if (result.Diagnostics.Length == 0)
                        {
                            LiveText.Bind(TextureDimensionsText, TextBlock.TextProperty, "HashReviewer.NoPsxFiles");
                        }
                        else
                        {
                            LiveText.SetValue(TextureDimensionsText, TextBlock.TextProperty,
                                string.Join("; ", result.Diagnostics));
                        }
                        if (IsCurrentPreview(entry, revision))
                        {
                            ToolTipService.SetToolTip(TextureDimensionsText, string.Join(Environment.NewLine, result.Diagnostics));
                        }
                    }
                    else
                    {
                        TexturePreview.SetSource(new DecodedImage(image.Width, image.Height, image.Rgba));
                        if (IsCurrentPreview(entry, revision))
                        {
                            LiveText.SetValue(TextureDimensionsText, TextBlock.TextProperty, $"{image.Width} x {image.Height}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Preserve the ordinary latest-only route's cancellation and obsolete-error suppression.
                    if (ex is not OperationCanceledException && !token.IsCancellationRequested && IsCurrentPreview(entry, revision))
                    {
                        ReportTexturePreviewFailure(entry, revision, ex);
                    }
                }
                finally
                {
                    // Clear cancels, but does not await, the channel worker. Keep the serial slot through its drain.
                    try
                    {
                        await TexturePreview.ChannelUpdate;
                        if (!token.IsCancellationRequested && IsCurrentPreview(entry, revision)
                            && TexturePreview.ChannelError is { } channelError)
                        {
                            LiveText.Bind(TextureDimensionsText, TextBlock.TextProperty, "HashReviewer.PreviewFailed", channelError.Message);
                        }
                    }
                    finally
                    {
                        if (!token.IsCancellationRequested && IsCurrentPreview(entry, revision))
                        {
                            TexturePreview.SetLoading(false);
                        }
                    }
                }
            });
            admitted = true;
            await preparation;
        }
        catch (Exception ex) when (!admitted)
        {
            ReportTexturePreviewFailure(entry, revision, ex);
        }
        catch (Exception ex)
        {
            // Observe accepted request failures without publishing UI after Shared has released its serial slot.
            // This does not change the original request or any retained cancellation/drain failure.
            Trace.TraceError("Hash Reviewer preview failed: {0}", ex);
        }
        finally
        {
            // Shared alone finishes admitted requests; a canceled queued action cannot clear a newer loading state.
            if (!admitted && IsCurrentPreview(entry, revision))
            {
                TexturePreview.SetLoading(false);
            }
        }
    }

    /// <summary>Traces the original preview failure and displays it only while its exact selection remains current.</summary>
    /// <param name="entry">The original selected row that admitted the request.</param>
    /// <param name="revision">The source-and-selection revision captured before preparation.</param>
    /// <param name="error">The original lookup, channel or presentation exception.</param>
    private void ReportTexturePreviewFailure(HashReviewEntry entry, long revision, Exception error)
    {
        Trace.TraceError("Hash Reviewer preview failed: {0}", error);
        if (IsCurrentPreview(entry, revision))
        {
            TexturePreview.Clear();
            if (IsCurrentPreview(entry, revision))
            {
                LiveText.Bind(TextureDimensionsText, TextBlock.TextProperty, "HashReviewer.PreviewFailed", error.Message);
            }
        }
    }

    /// <summary>Tests source and exact selection authority, including leaving and returning to the same hash.</summary>
    /// <param name="entry">The original requested row.</param>
    /// <param name="revision">The request's source-and-selection revision.</param>
    /// <returns>Whether the request may still update the retained image view.</returns>
    private bool IsCurrentPreview(HashReviewEntry entry, long revision) => !_disposed && !_inputChanging
        && !PreviewHidden
        && revision == _previewRevision && _currentIndex >= 0 && _currentIndex < _reviewQueue.Count
        && ReferenceEquals(_reviewQueue[_currentIndex], entry);

    /// <summary>Rejects old publication immediately while Shared retains any in-flight parser until it drains.</summary>
    private void InvalidatePreview()
    {
        _previewRevision++;
        _preview.Cancel();
        TexturePreview.Clear();
        LiveText.SetValue(TextureDimensionsText, TextBlock.TextProperty, string.Empty);
        ToolTipService.SetToolTip(TextureDimensionsText, null);
    }

    /// <summary>Drains old loose-file readers and image conversions before accepting replacement tool inputs.</summary>
    /// <returns>Whether the initiating input change still owns publication after the drain.</returns>
    private async Task<bool> RetirePreviewForInputAsync()
    {
        var revision = ++_inputRevision;
        _inputChanging = true;
        IsEnabled = false;
        try
        {
            StatusAuthorityChanged?.Invoke();
            InvalidatePreview();
            await _preview.CancelAndDrainAsync();
            await TexturePreview.ChannelUpdate;
            var retired = !_disposed && revision == _inputRevision;
            if (retired)
            {
                HashDetails.Clear();
            }
            return retired;
        }
        catch (Exception error)
        {
            Trace.TraceError("Hash Reviewer input retirement failed: {0}", error);
            if (!_disposed && revision == _inputRevision)
            {
                LiveText.Bind(TextureDimensionsText, TextBlock.TextProperty, "HashReviewer.PreviewFailed", error.Message);
            }
            return false;
        }
        finally
        {
            if (!_disposed && revision == _inputRevision)
            {
                _inputChanging = false;
                IsEnabled = true;
            }
        }
    }

    /// <summary>Closes input admission and drains accepted pickers and loose-file reads before window resources retire.</summary>
    /// <returns>The retained shutdown task; image cleanup failures may be retried without reopening admission.</returns>
    public ValueTask DisposeAsync()
    {
        if (_disposal is not null && !_disposal.IsFaulted && !_disposal.IsCanceled)
        {
            return new ValueTask(_disposal);
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _disposal = completion.Task;
        _disposed = true;
        CandidateSearchToolbar.SearchChanged -= CandidateSearchChanged;
        if (_page?.Panel is { } panel)
        {
            panel.OpenChanged -= PreviewPanelCollapsedChanged;
        }
        _inputRevision++;
        _previewRevision++;
        StatusAuthorityChanged?.Invoke();
        IsEnabled = false;
        _ = CompleteDisposalAsync(completion);
        return new ValueTask(_disposal);
    }

    /// <summary>Drains complete input actions before attempting worker, native image and retained layout cleanup.</summary>
    /// <param name="completion">The retained marker shared with window shutdown.</param>
    /// <returns>Completion after all failures or success have been published to the marker.</returns>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        List<Exception> failures = [];
        // Closing admission is synchronous; an already-open picker remains owned until it returns.
        // Its disposed/revision checks prevent it committing input or touching controls during shutdown.
        try { await _inputActions.DisposeAsync(); }
        catch (Exception error) { failures.Add(error); }
        try { HashDetails.Dispose(); }
        catch (Exception error) { failures.Add(error); }
        try { await _preview.DisposeAsync(); }
        catch (Exception error) { failures.Add(error); }
        try
        {
            TexturePreview.Clear();
            await TexturePreview.ChannelUpdate;
        }
        catch (Exception error) { failures.Add(error); }
        // Release original candidate references and visit the added owners even if image cleanup failed.
        try
        {
            CandidatesListView.ItemsSource = null;
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        _candidateSource = null;
        try
        {
            if (!_candidateSearchDisposed)
            {
                _candidateSearch.ReplaceItems([]);
            }
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        try
        {
            await CandidateSearchToolbar.DisposeAsync();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        try
        {
            if (!_candidateSearchDisposed)
            {
                if (_candidateSearch.IsUpdating)
                {
                    throw new InvalidOperationException("Hash Reviewer candidate filtering is still updating.");
                }

                // Disposal commits before native collection observers can report an independent failure.
                _candidateSearchDisposed = true;
                _candidateSearch.Dispose();
            }
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        // Shared closes layout admission before fallible cleanup; keep its first failure on later attempts.
        if (!_layoutDisposalAttempted)
        {
            _layoutDisposalAttempted = true;
            try { _page?.Dispose(); }
            catch (Exception error) { _layoutDisposalFailure = error; }
        }
        if (_layoutDisposalFailure is { } layoutFailure)
        {
            failures.Add(layoutFailure);
        }
        if (failures.Count > 0)
        {
            completion.TrySetException(new AggregateException("Hash Reviewer preview retirement failed.", failures));
        }
        else
        {
            completion.TrySetResult();
        }
    }

    // ── Actions ─────────────────────────────────────────────────────────

    private void AcceptCandidate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string name })
        {
            AcceptName(name);
        }
    }

    private void ManualAccept_Click(object sender, RoutedEventArgs e)
    {
        var name = ManualEntryText.Text.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(name))
        {
            // Verify the hash matches
            var entry = _reviewQueue[_currentIndex];
            var computedHash = QbKey.Hash(name);
            if (computedHash != entry.HashValue)
            {
                StatusServices.SetStatusResource("HashReviewer.HashMismatch", name, computedHash, entry.HashHex);
                return;
            }

            AcceptName(name);
        }
    }

    private void AcceptName(string name)
    {
        if (_currentIndex < 0 || _currentIndex >= _reviewQueue.Count)
        {
            return;
        }

        var entry = _reviewQueue[_currentIndex];
        _session.Confirmed[entry.HashHex] = name;

        StatusServices.SetStatusResource("HashReviewer.Confirmed", entry.HashHex, name);

        // Remove from queue and advance
        _reviewQueue.RemoveAt(_currentIndex);
        if (_currentIndex >= _reviewQueue.Count)
        {
            _currentIndex = _reviewQueue.Count - 1;
        }

        SaveSession();
        NavigateToCurrentHash();
        UpdateUiState();
    }

    private void SkipHash_Click(object sender, RoutedEventArgs e)
    {
        if (_currentIndex < 0 || _currentIndex >= _reviewQueue.Count)
        {
            return;
        }

        var entry = _reviewQueue[_currentIndex];
        _session.Skipped.Add(entry.HashHex);

        _reviewQueue.RemoveAt(_currentIndex);
        if (_currentIndex >= _reviewQueue.Count)
        {
            _currentIndex = _reviewQueue.Count - 1;
        }

        SaveSession();
        NavigateToCurrentHash();
    }

    private void PrevHash_Click(object sender, RoutedEventArgs e)
    {
        if (_currentIndex > 0)
        {
            _currentIndex--;
            NavigateToCurrentHash();
        }
    }

    private void NextHash_Click(object sender, RoutedEventArgs e)
    {
        if (_currentIndex < _reviewQueue.Count - 1)
        {
            _currentIndex++;
            NavigateToCurrentHash();
        }
    }

    private void PrevPage_Click(object sender, RoutedEventArgs e)
    {
        if (_candidatePage > 0)
        {
            _candidatePage--;
            UpdateCandidatesPage();
        }
    }

    /// <summary>Advances within the same filtered candidate projection without repeating its matching rules.</summary>
    /// <param name="sender">The native next-page button.</param>
    /// <param name="e">The admitted click notification.</param>
    private void NextPage_Click(object sender, RoutedEventArgs e)
    {
        var filteredCount = _candidateSearch.VisibleItems.Count;
        if ((_candidatePage + 1) * PageSize < filteredCount)
        {
            _candidatePage++;
            UpdateCandidatesPage();
        }
    }

    // ── Export ───────────────────────────────────────────────────────────

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_session.Confirmed.Count == 0)
        {
            StatusServices.SetStatusResource("HashReviewer.NoConfirmedNames");
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine("// Paste into QbKey.cs KnownNames dictionary:");
        foreach (var (hashHex, name) in _session.Confirmed.OrderBy(kv => kv.Value))
        {
            sb.AppendLine($"        [{hashHex}] = \"{name}\",");
        }

        var package = new DataPackage();
        package.SetText(sb.ToString());
        Clipboard.SetContent(package);

        StatusServices.SetStatusResource("HashReviewer.CopiedNames", _session.Confirmed.Count);
    }

    // ── Session Persistence ─────────────────────────────────────────────

    private void SaveSession()
    {
        try
        {
            var json = JsonSerializer.Serialize(_session, SessionJsonOptions);
            File.WriteAllText(GetSessionPath(), json);
        }
        catch
        {
            // Best-effort save
        }
    }

    private string GetSessionPath()
    {
        if (!string.IsNullOrEmpty(_candidatesPath))
        {
            var dir = Path.GetDirectoryName(_candidatesPath) ?? "";
            return Path.Combine(dir, SessionFileName);
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NeversoftMultitool", SessionFileName);
    }

    // ── UI State ────────────────────────────────────────────────────────

    private void UpdateUiState()
    {
        ExportButton.IsEnabled = _session.Confirmed.Count > 0;
        UpdateNavigationButtons();
    }

    private void UpdateNavigationButtons()
    {
        var hasData = _reviewQueue.Count > 0 && _currentIndex >= 0;
        PrevHashButton.IsEnabled = hasData && _currentIndex > 0;
        NextHashButton.IsEnabled = hasData && _currentIndex < _reviewQueue.Count - 1;
        SkipButton.IsEnabled = hasData;
    }
}
