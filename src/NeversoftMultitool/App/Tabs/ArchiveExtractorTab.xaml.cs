using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.DiscImage;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.N64;
using NeversoftMultitool.Core.Formats.Nds;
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

/// <summary>Owns independent archive inputs and drains listing, pickers and extraction before window retirement.</summary>
public sealed partial class ArchiveExtractorTab : UserControl, IAsyncDisposable
{
    private readonly ObservableCollection<ArchiveFileEntry> _files = [];
    private readonly BrowserFilterController<ArchiveFileEntry> _filter = new(SearchFields);
    private ArchiveFileEntry? _focusedRow;
    private bool _restoringSelection;
    private bool _filterDisposed;
    private readonly LatestOnlyJob _listing = new(1);
    private readonly ExclusiveWorkflowOperation _openAction;
    private readonly ExclusiveWorkflowOperation _outputAction;
    private readonly ExclusiveWorkflowOperation _extraction;
    private readonly HashSet<RetainedArchiveInput> _archiveInputs = [];
    private readonly HashSet<RetainedArchiveExtractionLease> _archiveJobs = [];
    private IStringCatalog _catalog = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));
    private LocalizationController? _localization;
    private NativeExportJobStatus? _exportPresentation;
    private ScopedWindowWorkflowServices? _window;
    private ScopedWindowWorkflowServices? _openStatus;
    private ScopedWindowWorkflowServices? _outputStatus;
    private ScopedWindowWorkflowServices? _extractionStatus;
    private long _openStatusRevision;
    private long _extractionStatusRevision;
    private RetainedArchiveInput? _selectedInput;
    private string _archivePath = "";
    private string _archiveType = "";
    private ArchiveExtractionFormat? _format;
    private CancellationTokenSource? _cts;
    private Task _cancellationDrain = Task.CompletedTask;
    private bool _outputManuallySet;
    private bool _settingDefaultOutput;
    private bool _loading;
    private bool _disposed;
    private long _sourceRevision;
    private long _outputRevision;
    private long _jobRevision;
    private Task? _shutdown;
    private ToolWorkspace? _page;
    private PanelSection? _details;

    /// <summary>Connects the existing table to independent input actions and one complete extraction job.</summary>
    public ArchiveExtractorTab()
    {
        InitializeComponent();
        SharedTable.SetHeader(FileTableHost, FileColumnHeader);
        SharedTable.SetItemsView(FileTableHost, FilesListView);
        SharedTable.SetSource(FileTableHost, _filter.VisibleItems);
        SharedTable.SetProjectionChangedHandler(FileTableHost, () =>
        {
            RestoreFocusedRow();
            ShowCount();
        });
        ArchiveSearchToolbar.SearchChanged += ArchiveSearchChanged;
        ArchiveOutputFolder.PathChanged += OutputPathChanged;
        ArchiveOutputFolder.BrowseRequested += OutputBrowseRequested;
        _openAction = new ExclusiveWorkflowOperation(UpdateUiState, UpdateUiState,
            error => ReportFailure(_openStatus, error));
        _outputAction = new ExclusiveWorkflowOperation(UpdateUiState, UpdateUiState,
            error => ReportFailure(_outputStatus, error));
        _extraction = new ExclusiveWorkflowOperation(UpdateUiState, UpdateUiState,
            error => ReportFailure(_extractionStatus, error));
    }

    /// <summary>Searches stable archive names and folders without changing extraction order or status membership.</summary>
    /// <param name="row">An original listing occurrence, preserved by object identity even for duplicate names.</param>
    /// <returns>The existing finite filename and directory fields; no input is read.</returns>
    private static IEnumerable<string?> SearchFields(ArchiveFileEntry row)
    {
        return [row.FileName, row.Folder];
    }

    /// <summary>Changes only displayed rows while retaining original extraction input and hidden logical focus.</summary>
    /// <param name="sender">The retained shared search toolbar.</param>
    /// <param name="args">The query-change notification.</param>
    private void ArchiveSearchChanged(object? sender, EventArgs args)
    {
        if (!_disposed)
        {
            _filter.SetFilter(ArchiveSearchToolbar.Query);
        }
    }

    /// <summary>Retains an actual user-selected original row independently of the filtered or sorted table.</summary>
    /// <param name="sender">The retained native archive list.</param>
    /// <param name="args">The native selection notification.</param>
    private void FilesListView_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_disposed || _restoringSelection || _filter.IsUpdating || SharedTable.GetIsUpdating(FileTableHost) ||
            FilesListView.SelectedItem is not ArchiveFileEntry row || !_files.Contains(row))
        {
            return;
        }
        _focusedRow = row;
        ShowDetails(row);
    }

    /// <summary>Moves the parts into the shared tool page: paths at the top, the search over the table, details at the right.</summary>
    /// <param name="localization">The window's display language.</param>
    private void ComposePage(LocalizationController localization)
    {
        PartsHolder.Children.Clear();
        var page = _page = new ToolWorkspace(localization, "Archives", hasOptions: true,
            panelName: catalog => catalog.GetString("Archives.Details"));
        page.AddField("Archive", catalog => catalog.GetString("Archives.Field.Archive"), InputPathText, OpenArchiveButton);
        var detected = page.AddField("Detected", catalog => catalog.GetString("Archives.Field.Detected"), DetectedLine);
        detected.Visibility = Visibility.Collapsed;
        DetectedRow = detected;
        page.AddField("Output", catalog => catalog.GetString("Archives.Field.Output"), ArchiveOutputFolder);
        page.Bar.Add(ArchiveSearchToolbar, stretches: true);
        page.Body = FileTableHost;
        foreach (var command in RunCommands.Children.ToArray())
        {
            RunCommands.Children.Remove(command);
            page.Actions.Children.Add(command);
        }
        _details = new PanelSection(localization.Language.Catalog.GetString("Archives.FileDetails"));
        _details.Visibility = Visibility.Collapsed;
        page.Options.Children.Add(_details);
        Content = page;
    }

    /// <summary>The Detected line, shown once an archive is open.</summary>
    private FrameworkElement? DetectedRow { get; set; }

    /// <summary>Writes the archive's facts, the shown count and the run command's count in the display language.</summary>
    private void ShowCount()
    {
        if (_disposed || _page is null)
        {
            return;
        }
        var culture = _localization?.Language.Culture ?? CultureInfo.CurrentCulture;
        _page.Status.Text = _files.Count == 0 ? string.Empty
            : string.Format(culture, _catalog.GetString("Archives.Shown"), _filter.VisibleItems.Count, _files.Count);
        ExtractButton.Content = string.Format(culture, _catalog.GetString("Archives.ExtractAll"), _files.Count);
        ArchiveFactsText.Text = string.Format(culture, _catalog.GetString(_files.Count == 1 ? "Archives.FileCount.One" : "Archives.FileCount"),
            _files.Count);
    }

    /// <summary>Shows the selected file's name and place in the archive.</summary>
    private void ShowDetails(ArchiveFileEntry? row)
    {
        if (_details is null)
        {
            return;
        }
        _details.Items.Clear();
        _details.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        if (row is null)
        {
            return;
        }
        var name = PanelRow.Note(row.FileName);
        name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        _details.Items.Add(name);
        _details.Items.Add(PanelRow.Facts(
            (_catalog.GetString("Archives.Folder"), row.Folder.Length == 0 ? _catalog.GetString("Archives.Root") : row.Folder),
            (_catalog.GetString("Archives.Size"), row.SizeDisplay)));
    }

    /// <summary>Restores a visible original occurrence after projection without admitting another action.</summary>
    private void RestoreFocusedRow()
    {
        if (_disposed || _focusedRow is not { } row || !_files.Contains(row) ||
            !_filter.VisibleItems.Contains(row) || !FilesListView.Items.Contains(row))
        {
            return;
        }
        _restoringSelection = true;
        try
        {
            FilesListView.SelectedItem = row;
        }
        finally
        {
            _restoringSelection = false;
        }
    }

    /// <summary>Requests reevaluation of retained pane messages after input or request authority changes.</summary>
    internal Action? StatusAuthorityChanged { get; set; }

    /// <summary>Borrows the existing window's picker, status and language services before this pane is activated.</summary>
    /// <param name="window">Services retained by the window that owns this pane and its pending picker requests.</param>
    /// <exception cref="ArgumentNullException">The window services are null.</exception>
    /// <exception cref="ObjectDisposedException">The pane has begun shutdown.</exception>
    /// <exception cref="InvalidOperationException">The pane was already attached to another window service.</exception>
    /// <remarks>Repeated configuration with the same service is harmless; no window or controller ownership transfers.</remarks>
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
            throw new InvalidOperationException("The archive pane already belongs to another window service.");
        }
        var localization = window.Localization;
        var presentation = new NativeExportJobStatus(ExtractionProgress, ExtractionStatusText, localization);
        _window = window;
        _exportPresentation = presentation;
        _localization = localization;
        ArchiveSearchToolbar.InitializeSearch(localization);
        ArchiveOutputFolder.Initialize(localization, "Archives.Output");
        ComposePage(localization);
        localization.Language.Changed += OnLanguageChanged;
        RefreshLanguage();
    }

    /// <summary>Gets the configured native owner without looking up an application's active window.</summary>
    /// <exception cref="InvalidOperationException">The window has not configured this pane before a picker request.</exception>
    private ScopedWindowWorkflowServices WindowServices => _window
        ?? throw new InvalidOperationException("The archive pane requires its owning window services.");

    /// <summary>Refreshes retained archive presentation after the window changes its display language.</summary>
    /// <param name="sender">The existing window language service.</param>
    /// <param name="args">The synchronous language change notification.</param>
    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        RefreshLanguage();
    }

    /// <summary>Updates only row captions, preserving the current listing and independently localized job progress.</summary>
    private void RefreshLanguage()
    {
        if (_disposed || _localization is not { } localization)
        {
            return;
        }
        _catalog = localization.Language.Catalog;
        foreach (var row in _files)
        {
            row.RefreshLanguage(_catalog);
        }
        if (_page is not null && _details is not null)
        {
            // A section keeps the title it was made with, so a new language makes a new one.
            var at = _page.Options.Children.IndexOf(_details);
            _details = new PanelSection(_catalog.GetString("Archives.FileDetails")) { Visibility = _details.Visibility };
            _page.Options.Children[at] = _details;
        }
        ShowCount();
        ShowDetails(_focusedRow);
    }

    /// <summary>Tracks the archive picker and its complete listing continuation.</summary>
    private async void OpenArchiveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || _openAction.IsBusy)
        {
            return;
        }
        var sourceRevision = _sourceRevision;
        var requestRevision = ++_openStatusRevision;
        // Request identity outlives cancellation and successful publication for retirement diagnostics.
        var requestStatus = WindowServices.WithStatusAuthority(() => !_disposed &&
            requestRevision == _openStatusRevision, token: CancellationToken.None);
        var status = requestStatus.WithStatusAuthority(() => IsCurrentSource(sourceRevision), token: CancellationToken.None);
        _openStatus = status;
        await _openAction.RunAsync(() =>
        {
            StatusAuthorityChanged?.Invoke();
            return OpenArchiveAsync(status, requestStatus);
        });
    }

    /// <summary>Loads only the current selected path without blocking the UI or borrowing Explore's source.</summary>
    /// <returns>Completion after the picker, listing and conditional publication settle.</returns>
    /// <param name="status">Immutable authority captured before this picker and listing request.</param>
    /// <param name="cleanupStatus">The same open request's authority, retained after its successful source publication.</param>
    private async Task OpenArchiveAsync(ScopedWindowWorkflowServices status, ScopedWindowWorkflowServices cleanupStatus)
    {
        var revision = _sourceRevision;
        var path = await status.PickFileAsync(ArchiveExtractorRoute.PickerExtensions);
        if (path is null || !IsCurrentSource(revision))
        {
            return;
        }

        _listing.Cancel();
        _loading = true;
        UpdateUiState();
        // LatestOnlyJob borrows its result. Keep even an unpublished or failed archive candidate
        // reachable until the worker drains and its root has successfully retired.
        RetainedArchiveInput? preparedInput = null;
        List<RetainedArchiveInput> preparedInputs = [];
        var dtrzListingAccepted = false;
        var jamdatListingAccepted = false;
        var zodiacListingAccepted = false;
        try
        {
            await _listing.RunAsync(token =>
            {
                token.ThrowIfCancellationRequested();
                ArchiveExtractionFormat? retainedFormat = ArchiveExtractorRoute.ResolveExtension(path) switch
                {
                    ".zip" or ".wpc" or ".ngc" => ArchiveExtractionFormat.Zip,
                    ".jar" when JarArchive.IsJar(path) => ArchiveExtractionFormat.Jar,
                    ".pre" or ".prd" or ".prf" or ".prg" when CompressedPreArchive.IsCompressedPre(path)
                        => ArchiveExtractionFormat.CompressedPre,
                    ".prx" => ArchiveExtractionFormat.CompressedPre,
                    ".pre" or ".prd" or ".prf" or ".prg" => ArchiveExtractionFormat.Pre,
                    ".pkr" => ArchiveExtractionFormat.Pkr,
                    ".bon" => ArchiveExtractionFormat.Bon,
                    ".ddx" => ArchiveExtractionFormat.Ddx,
                    ".dat" => ArchiveExtractionFormat.Zodiac,
                    ".dz" => ArchiveExtractionFormat.Dtrz,
                    ".raw" when J2MeResourceArchive.IsResourceFileName(path) => ArchiveExtractionFormat.J2meResource,
                    ".0" when JamdatArchive.IsFirstChunk(path) => ArchiveExtractionFormat.Jamdat,
                    ".wad" => ArchiveExtractionFormat.Wad,
                    ".cut" or ".ps2" or ".xbx" when CutArchive.IsCut(path) => ArchiveExtractionFormat.Cut,
                    ".nds" when NdsRomArchive.IsNdsRom(path) => ArchiveExtractionFormat.Nds,
                    _ => null
                };
                if (retainedFormat is { } format)
                {
                    preparedInput = RetainedArchiveInput.Open(path, format, token);
                    preparedInputs.Add(preparedInput);
                }
                var result = ReadArchive(path, preparedInput, () =>
                {
                    preparedInput = RetainedArchiveInput.Open(path, ArchiveExtractionFormat.Pak, CancellationToken.None);
                    preparedInputs.Add(preparedInput);
                    return preparedInput;
                }, token);
                dtrzListingAccepted = result.Format == ArchiveExtractionFormat.Dtrz;
                jamdatListingAccepted = result.Format == ArchiveExtractionFormat.Jamdat;
                zodiacListingAccepted = result.Format == ArchiveExtractionFormat.Zodiac;
                return result;
            }, result =>
            {
                if (!IsCurrentSource(revision))
                {
                    return;
                }
                if (result.Error is { } error)
                {
                    if (error.ResourceKey is { } key)
                    {
                        status.SetStatusResource(key, error.Arguments.ToArray());
                    }
                    else
                    {
                        status.SetStatus(error.Text!);
                    }
                    return;
                }
                revision = ++_sourceRevision;
                ClearExtractionPresentation(revision, cleanupStatus);
                if (!IsCurrentSource(revision))
                {
                    return;
                }
                _archivePath = path;
                _format = result.Format;
                _archiveType = result.Type;
                _selectedInput = result.Format == preparedInput?.Format ? preparedInput : null;
                // Clear logical focus and the borrowed old projection only after this listing is accepted.
                _focusedRow = null;
                _filter.ReplaceItems([]);
                _files.Clear();
                InputPathText.Text = path;
                foreach (var entry in result.Entries)
                {
                    _files.Add(new ArchiveFileEntry(_catalog)
                    {
                        FileName = entry.Name,
                        Folder = entry.Directory.Replace('\\', '/'),
                        Size = entry.Size
                    });
                }
                _filter.ReplaceItems(_files);
                if (Path.GetDirectoryName(path) is { Length: > 0 } archiveDir)
                {
                    DefaultOutputToInput(archiveDir);
                }
                ArchiveTypeText.Text = result.Type;
                DetectedRow?.Visibility = Visibility.Visible;
                ShowDetails(null);
                ShowCount();
                StatusAuthorityChanged?.Invoke();
            }, CancellationToken.None);
        }
        catch (Exception error)
        {
            if (IsCurrentSource(revision))
            {
                if (!dtrzListingAccepted && ArchiveExtractorRoute.ResolveExtension(path) == ".dz" &&
                    error is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
                {
                    // The former IsArchive(path) gate rejected these failures before publishing a listing.
                    // Keep its diagnostic boundary without reopening a different pathname generation.
                    status.SetStatus(FormatProbeArchive.UnvalidatedMobileArchiveReason);
                }
                else if (!jamdatListingAccepted && ArchiveExtractorRoute.ResolveExtension(path) == ".0" &&
                    error is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
                {
                    // JAMDAT's former IsArchive(path) gate rejected these failures before an accepted listing.
                    status.SetStatus(FormatProbeArchive.UnvalidatedMobileArchiveReason);
                }
                else if (!zodiacListingAccepted && ArchiveExtractorRoute.ResolveExtension(path) == ".dat" &&
                    RetainedArchiveInput.IsUnrecognizedZodiacFailure(error))
                {
                    status.SetStatus(FormatProbeArchive.UnvalidatedMobileArchiveReason);
                }
                else if (error is NotSupportedException or FileNotFoundException)
                {
                    status.SetStatus(error.Message);
                }
                else
                {
                    status.SetStatusResource("Status.ArchiveLoadFailed", error.Message);
                }
            }
        }
        finally
        {
            foreach (var input in preparedInputs)
            {
                _archiveInputs.Add(input);
            }
            await RetireUnusedArchiveInputsAsync(cleanupStatus);
            if (IsCurrentSource(revision))
            {
                _loading = false;
                UpdateUiState();
            }
        }
    }

    /// <summary>Applies the GUI's existing content gates and listing rules on the bounded preparation worker.</summary>
    /// <param name="path">The captured independent archive path, also used to resolve companions.</param>
    /// <param name="input">The owned candidate cursor and exact companions for supported retained readers.</param>
    /// <param name="preparePak">Captures a PAK candidate only after earlier ZIP or CUT routes are rejected.</param>
    /// <param name="cancellationToken">Cancels admission and supported listing; noncancellable readers drain before retirement.</param>
    /// <returns>The legacy route and original listing, or the existing unsupported-input message.</returns>
    /// <remarks>Admitted readers retain the same listed inputs until dependent extraction jobs finish.</remarks>
    private static (ArchiveExtractionFormat? Format, string Type, IReadOnlyList<ArchiveEntry> Entries,
        WorkflowStatusMessage? Error)
        ReadArchive(string path, RetainedArchiveInput? input, Func<RetainedArchiveInput> preparePak,
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (input is not null && input.TryLoadListing(cancellationToken))
        {
            return (input.Format, input.FormatLabel, input.Entries, null);
        }
        var ext = ArchiveExtractorRoute.ResolveExtension(path);
        string archiveType;
        IReadOnlyList<ArchiveEntry> entries;

        switch (ext)
        {
            case ".wad":
                archiveType = "WAD";
                entries = WadArchive.GetFileList(path, cancellationToken);
                break;
            case ".pkr":
                archiveType = "PKR3";
                entries = PkrArchive.GetFileList(path);
                break;
            case ".pre" when CompressedPreArchive.IsCompressedPre(path):
            case ".prd" when CompressedPreArchive.IsCompressedPre(path):
            case ".prf" when CompressedPreArchive.IsCompressedPre(path):
            case ".prg" when CompressedPreArchive.IsCompressedPre(path):
            case ".prx":
                archiveType = "PRE3";
                entries = CompressedPreArchive.GetFileList(path);
                break;
            case ".pre":
            case ".prd":
            case ".prf":
            case ".prg":
                archiveType = "PRE";
                entries = PreArchive.GetFileList(path);
                break;
            case ".ddx":
                archiveType = "DDX";
                entries = DdxArchive.GetFileList(path);
                break;
            case ".bon":
                archiveType = "BON";
                entries = BonArchive.GetFileList(path);
                break;
            case ".jar" when JarArchive.IsJar(path):
                archiveType = "JAR";
                entries = JarArchive.GetFileList(path);
                break;
            case ".raw":
                // Eligible J2ME resources were probed and listed through their retained cursor above.
                return (null, "", [], WorkflowStatusMessage.Raw(FormatProbeArchive.UnvalidatedMobileArchiveReason));
            case ".dat":
                // The original captured cursor was probed above; never reopen another pathname generation.
                return (null, "", [], WorkflowStatusMessage.Raw(FormatProbeArchive.UnvalidatedMobileArchiveReason));
            case ".0":
                // A supported game.0 was listed from its original primary and captured numeric companions above.
                return (null, "", [], WorkflowStatusMessage.Raw(FormatProbeArchive.UnvalidatedMobileArchiveReason));
            case ".dz":
                // Supported DTRZ inputs were listed through their retained cursor above.
                return (null, "", [], WorkflowStatusMessage.Raw(FormatProbeArchive.UnvalidatedMobileArchiveReason));
            case ".pak" or ".apk" or ".ps2" or ".ngc" or ".xen"
                when TryProbePak(preparePak, out var pakInput):
                archiveType = "PAK";
                pakInput!.TryLoadListing(CancellationToken.None);
                entries = pakInput.Entries;
                break;
            case ".iso" or ".cue" or ".gdi" or ".img" or ".bin"
                when DiscImageArchive.IsDiscImage(path):
                archiveType = "DISC";
                entries = DiscImageArchive.GetFileList(path);
                break;
            case ".z64" when N64RomArchive.IsN64Rom(path):
                archiveType = "N64";
                entries = N64RomArchive.GetFileList(path);
                break;
            case ".z64":
                // .v64/.n64 byte orders and non-ROM files get the precise
                // re-dump message instead of a generic failure.
                return (null, "", [], N64RomArchive.ClassifyRom(path) is { } reason
                    ? WorkflowStatusMessage.Raw(reason)
                    : WorkflowStatusMessage.Resource("Status.ArchiveNotN64Rom"));
            case ".nds":
                return (null, "", [], WorkflowStatusMessage.Resource("Status.ArchiveNotNdsRom"));
            case ".gob" when GobArchive.IsGobArchive(path):
                archiveType = "GOB";
                entries = GobArchive.GetFileList(path);
                break;
            case ".gob":
                return (null, "", [], WorkflowStatusMessage.Resource("Status.ArchiveNotGobContainer"));
            case ".gba" when GbaLevelCarver.ClassifyRom(path) is not null:
                archiveType = "GBA";
                entries = GbaLevelCarver.GetFileList(path);
                break;
            case ".gba":
                return (null, "", [], WorkflowStatusMessage.Resource("Status.ArchiveNotGbaRom"));
            default:
                var probe = FormatProbe.ProbeArchive(path);
                var message = probe.UnsupportedReason is { } diagnostic
                    ? WorkflowStatusMessage.Raw(diagnostic)
                    : WorkflowStatusMessage.Resource("Status.ArchiveUnsupportedFormat", ext);
                return (null, "", [], message);
        }
        cancellationToken.ThrowIfCancellationRequested();
        var format = archiveType switch
        {
            "WAD" => ArchiveExtractionFormat.Wad,
            "PKR3" => ArchiveExtractionFormat.Pkr,
            "PRE3" => ArchiveExtractionFormat.CompressedPre,
            "PRE" => ArchiveExtractionFormat.Pre,
            "DDX" => ArchiveExtractionFormat.Ddx,
            "BON" => ArchiveExtractionFormat.Bon,
            "JAR" => ArchiveExtractionFormat.Jar,
            "J2ME Resources" => ArchiveExtractionFormat.J2meResource,
            "Zodiac DAT" => ArchiveExtractionFormat.Zodiac,
            "JAMDAT" => ArchiveExtractionFormat.Jamdat,
            "DTRZ" => ArchiveExtractionFormat.Dtrz,
            "ZIP" => ArchiveExtractionFormat.Zip,
            "CUT" => ArchiveExtractionFormat.Cut,
            "PAK" => ArchiveExtractionFormat.Pak,
            "DISC" => ArchiveExtractionFormat.Disc,
            "N64" => ArchiveExtractionFormat.N64,
            "NDS" => ArchiveExtractionFormat.Nds,
            "GOB" => ArchiveExtractionFormat.Gob,
            "GBA" => ArchiveExtractionFormat.Gba,
            _ => throw new InvalidOperationException("Unknown archive listing route.")
        };
        return (format, archiveType, entries, null);
    }

    /// <summary>Preserves the catch-all PAK content gate while retaining its original input for listing and extraction.</summary>
    /// <param name="prepare">Captures the root before any decoder work; failed roots remain reachable by the worker.</param>
    /// <param name="input">The retained candidate, including one whose preparation or probe failed.</param>
    /// <returns>Whether the original primary contains a supported raw or wrapped PAK entry table.</returns>
    private static bool TryProbePak(Func<RetainedArchiveInput> prepare, out RetainedArchiveInput? input)
    {
        input = null;
        try
        {
            input = prepare();
            return input.TryIsPakArchive(CancellationToken.None);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Retains a typed or picked destination independently of future automatic input defaults.</summary>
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

    /// <summary>Retains Shared's output picker until completion and rejects a choice superseded by a new input.</summary>
    /// <param name="sender">The shared output-folder browse command.</param>
    /// <param name="e">The native activation notification.</param>
    private async void OutputBrowseRequested(object sender, RoutedEventArgs e)
    {
        if (_disposed || _outputAction.IsBusy)
        {
            return;
        }
        var inputRevision = _sourceRevision;
        var status = WindowServices.WithStatusAuthority(() => IsCurrentSource(inputRevision), token: CancellationToken.None);
        _outputStatus = status;
        await _outputAction.RunAsync(async () =>
        {
            var sourceRevision = _sourceRevision;
            var outputRevision = ++_outputRevision;
            var requestStatus = status.WithStatusAuthority(() => outputRevision == _outputRevision, token: CancellationToken.None);
            _outputStatus = requestStatus;
            StatusAuthorityChanged?.Invoke();
            var path = await ArchiveOutputFolder.PickAsync(() => requestStatus.PickFolderAsync(),
                () => IsCurrentSource(sourceRevision) && outputRevision == _outputRevision);
            if (path is null || !IsCurrentSource(sourceRevision) || outputRevision != _outputRevision)
            {
                return;
            }
            // Choosing the same automatic path still retains an explicit output choice for later inputs.
            _outputManuallySet = true;
            UpdateUiState();
        });
    }

    /// <summary>Follows the accepted archive's directory until the user enters or picks an independent output.</summary>
    /// <param name="directory">The unchanged automatic destination derived from the accepted input.</param>
    private void DefaultOutputToInput(string directory)
    {
        if (_outputManuallySet)
        {
            return;
        }
        var previous = _settingDefaultOutput;
        _settingDefaultOutput = true;
        try
        {
            ArchiveOutputFolder.Path = directory;
        }
        finally
        {
            _settingDefaultOutput = previous;
        }
    }

    /// <summary>Derives extraction admission from complete job ownership, never merely from cancellation being requested.</summary>
    private void UpdateUiState()
    {
        if (_disposed)
        {
            return;
        }
        var busy = _extraction.IsBusy;
        ExtractButton.IsEnabled = !busy && !_loading && !_openAction.IsBusy && !_outputAction.IsBusy
            && _format.HasValue && _files.Count > 0 && !string.IsNullOrWhiteSpace(ArchiveOutputFolder.Path);
        ExtractButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = busy && _cts is { IsCancellationRequested: false };
    }

    /// <summary>Admits and drains one captured extraction, including result publication and source-handle closure.</summary>
    private async void ExtractButton_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || _loading || _openAction.IsBusy || _outputAction.IsBusy || _extraction.IsBusy || _format is null
            || _files.Count == 0)
        {
            return;
        }
        if (!ArchiveOutputFolder.TryCapturePath(out var outputDirectory) || outputDirectory is null)
        {
            return;
        }
        var sourceRevision = _sourceRevision;
        var requestRevision = ++_extractionStatusRevision;
        var status = WindowServices.WithStatusAuthority(() => IsCurrentSource(sourceRevision) &&
            requestRevision == _extractionStatusRevision, token: CancellationToken.None);
        _extractionStatus = status;
        await _extraction.RunAsync(() =>
        {
            StatusAuthorityChanged?.Invoke();
            return IsCurrentSource(sourceRevision) ? ExtractAsync(status, outputDirectory) : Task.CompletedTask;
        });
    }

    /// <summary>Runs the common operation against captured original rows and suppresses obsolete UI callbacks.</summary>
    /// <returns>Completion after the extractor closes inputs, progress stops and the original token is disposed.</returns>
    /// <param name="status">Captured request authority whose terminal message survives job-counter cleanup.</param>
    /// <param name="output">The validated absolute destination captured before job admission and source leasing.</param>
    private async Task ExtractAsync(ScopedWindowWorkflowServices status, string output)
    {
        var sourceRevision = _sourceRevision;
        var jobRevision = ++_jobRevision;
        var rows = _files.ToArray();
        var path = _archivePath;
        var format = _format!.Value;
        var archiveType = _archiveType;
        var progressLabel = DocumentText.Resource("ArchiveBrowser.ExtractionProgress", archiveType);
        var dispatcher = DispatcherQueue;
        var progress = new ArchiveExtractionProgress(rows.Length);
        var succeeded = false;
        var outcome = OperationJobOutcome.Completed;
        Exception? processingError = null;
        Exception? escapedError = null;
        Exception? terminalObserverError = null;
        var presentation = _exportPresentation;
        long? displayRevision = null;
        List<Exception> presentationFailures = [];
        using var cancellation = new CancellationTokenSource();
        _cts = cancellation;
        RetainedArchiveExtractionLease? archiveJob = null;
        try
        {
            try
            {
                // Acquire synchronously before queueing: replacing the selected root cannot orphan this job.
                archiveJob = _selectedInput?.AcquireExtractionLease();
                if (archiveJob is not null)
                {
                    _archiveJobs.Add(archiveJob);
                }
                foreach (var row in rows)
                {
                    if (!IsCurrentJob(sourceRevision, jobRevision))
                    {
                        break;
                    }
                    row.Status = ExtractionStatus.Pending;
                }
                if (presentation is not null && IsCurrentJob(sourceRevision, jobRevision))
                {
                    try
                    {
                        displayRevision = presentation.Begin(rows.Length, presentationFailures.Add, 100,
                            static planned => DocumentText.Resource("Operation.Process.Preparing", planned),
                            static summary => DocumentText.Resource("Operation.Process.Progress",
                                summary.ConfirmedCount, summary.PlannedCount));
                        if (IsCurrentJob(sourceRevision, jobRevision))
                        {
                            ExtractionStatusText.Visibility = Visibility.Visible;
                        }
                    }
                    catch (Exception error)
                    {
                        presentationFailures.Add(error);
                    }
                }
                else if (IsCurrentJob(sourceRevision, jobRevision))
                {
                    ExtractionProgress.Visibility = Visibility.Visible;
                    if (IsCurrentJob(sourceRevision, jobRevision))
                    {
                        ExtractionProgress.Value = 0;
                    }
                }
                UpdateUiState();
                var stopwatch = Stopwatch.StartNew();
                using var scope = status.BeginProgress(progressLabel);
                var request = new ArchiveExtractionRequest(path, output, format, rows.Length, (current, total) =>
                {
                    progress.RecordProcessed(current, total);
                    scope.Report(current, total);
                    if (displayRevision is { } revision)
                    {
                        var snapshot = progress.CapturePresentation();
                        presentation!.Report(revision, snapshot.ConfirmedCount, snapshot.Percentage);
                    }
                    dispatcher.TryEnqueue(() =>
                    {
                        if (!IsCurrentJob(sourceRevision, jobRevision))
                        {
                            return;
                        }
                        progress.ApplyLive((index, state) =>
                        {
                            if (IsCurrentJob(sourceRevision, jobRevision))
                            {
                                rows[index].Status = state;
                            }
                        }, value =>
                        {
                            if (displayRevision is null && IsCurrentJob(sourceRevision, jobRevision))
                            {
                                ExtractionProgress.Value = value;
                            }
                        });
                    });
                }, archiveJob);
                await Task.Run(() => ArchiveExtractionOperations.Execute(request, cancellation.Token), cancellation.Token);
                succeeded = true;
                if (IsCurrentJob(sourceRevision, jobRevision))
                {
                    status.SetStatusResource("Status.ArchiveExtractionCompleted",
                        rows.Length, stopwatch.Elapsed.TotalSeconds);
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                outcome = OperationJobOutcome.Canceled;
                if (IsCurrentJob(sourceRevision, jobRevision))
                {
                    status.SetStatusResource("Status.ArchiveExtractionCancelled");
                }
            }
            catch (Exception error)
            {
                outcome = OperationJobOutcome.Faulted;
                processingError = error;
                if (IsCurrentJob(sourceRevision, jobRevision))
                {
                    ReportFailure(status, error);
                }
                else
                {
                    Trace.TraceError("Archive extraction failed for {0}: {1}", path, error);
                }
            }
            finally
            {
                try
                {
                    progress.Complete(succeeded, (index, state) =>
                    {
                        if (IsCurrentJob(sourceRevision, jobRevision))
                        {
                            rows[index].Status = state;
                        }
                    }, value =>
                    {
                        if (IsCurrentJob(sourceRevision, jobRevision))
                        {
                            ExtractionProgress.Value = value;
                        }
                    });
                }
                catch (Exception error)
                {
                    // Preserve original terminal observer failures even if another cleanup step also fails.
                    terminalObserverError = error;
                }
                finally
                {
                    try
                    {
                        // Fence the display at the original terminal row/percentage boundary, before awaited retirement.
                        if (displayRevision is { } revision && IsCurrentJob(sourceRevision, jobRevision))
                        {
                            try
                            {
                                var snapshot = progress.CapturePresentation(succeeded);
                                var terminal = CreateExtractionTerminal(outcome, snapshot.ConfirmedCount,
                                    rows.Length, processingError?.Message);
                                try
                                {
                                    presentation!.Complete(revision, snapshot.ConfirmedCount, outcome, terminal);
                                }
                                catch (Exception error)
                                {
                                    presentationFailures.Add(error);
                                }
                                // Shared fences queued updates and collapses the bar; retain the historical visible value.
                                try
                                {
                                    RestoreExtractionPercentage(sourceRevision, jobRevision, snapshot.Percentage);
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
                        try
                        {
                            await _cancellationDrain;
                        }
                        finally
                        {
                            if (archiveJob is not null)
                            {
                                try
                                {
                                    await archiveJob.DisposeAsync();
                                    _archiveJobs.Remove(archiveJob);
                                }
                                catch (Exception error)
                                {
                                    // A released root cannot retry retirement now owned by this final child.
                                    // Keep the child in _archiveJobs for the next explicit shutdown attempt.
                                    ReportFailure(status, error);
                                    Trace.TraceError("Archive job retirement failed: {0}", error);
                                }
                            }
                            if (ReferenceEquals(_cts, cancellation))
                            {
                                _cts = null;
                            }
                            if (_jobRevision == jobRevision)
                            {
                                ++_jobRevision;
                            }
                        }
                    }
                }
            }
        }
        catch (Exception error)
        {
            // Preserve originally propagated terminal/cleanup failures after all existing finally blocks run.
            escapedError = error;
        }
        if (terminalObserverError is not null)
        {
            escapedError = escapedError is null ? terminalObserverError
                : new AggregateException("Archive terminal presentation and retirement failed.",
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
                : new AggregateException("Archive extraction presentation failed.", presentationFailures);
            ExceptionDispatchInfo.Capture(error).Throw();
        }
        if (escapedError is not null)
        {
            ExceptionDispatchInfo.Capture(escapedError).Throw();
        }
    }

    /// <summary>Captures a neutral processed-occurrence caption without claiming emitted output files.</summary>
    /// <param name="outcome">The original extraction outcome.</param>
    /// <param name="processed">The bounded processed prefix, including format-specific skips.</param>
    /// <param name="listed">The captured original listing count.</param>
    /// <param name="error">The original raw failure message, if any.</param>
    /// <returns>Immutable Shared caption data refreshed by the existing localization controller.</returns>
    private static DocumentText CreateExtractionTerminal(OperationJobOutcome outcome, int processed, int listed,
        string? error)
    {
        return outcome switch
        {
            OperationJobOutcome.Canceled => DocumentText.Resource("Operation.Process.Canceled", processed, listed),
            OperationJobOutcome.Faulted => DocumentText.Resource("Operation.Process.Failed", processed, listed, error ?? ""),
            _ => DocumentText.Resource("Operation.Process.Completed", processed, listed)
        };
    }

    /// <summary>Restores only the existing terminal percentage after Shared fences its queued display updates.</summary>
    /// <param name="sourceRevision">The job's original independent source identity.</param>
    /// <param name="jobRevision">The original exclusive operation identity.</param>
    /// <param name="percentage">The unchanged format percentage, or 100 after callback-free successful extraction.</param>
    private void RestoreExtractionPercentage(long sourceRevision, long jobRevision, double percentage)
    {
        if (!IsCurrentJob(sourceRevision, jobRevision))
        {
            return;
        }
        ExtractionProgress.Maximum = 100;
        if (!IsCurrentJob(sourceRevision, jobRevision))
        {
            return;
        }
        ExtractionProgress.Value = percentage;
        if (IsCurrentJob(sourceRevision, jobRevision))
        {
            ExtractionProgress.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Invalidates the old borrowed status only after a replacement listing has been accepted.</summary>
    /// <param name="sourceRevision">The newly accepted source generation, checked after each native callback.</param>
    /// <param name="status">The original listing request's cleanup authority.</param>
    private void ClearExtractionPresentation(long sourceRevision, ScopedWindowWorkflowServices status)
    {
        try
        {
            _exportPresentation?.Clear();
        }
        catch (Exception error)
        {
            ReportFailure(status, error);
        }
        if (IsCurrentSource(sourceRevision))
        {
            ExtractionStatusText.Visibility = Visibility.Collapsed;
        }
        if (IsCurrentSource(sourceRevision))
        {
            ExtractionProgress.Maximum = 100;
        }
    }

    /// <summary>Requests cancellation without releasing job ownership or disposing a token still used by the worker.</summary>
    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        var status = _extractionStatus;
        try
        {
            _cts?.Cancel();
        }
        catch (Exception error)
        {
            ReportFailure(status, error);
        }
        UpdateUiState();
    }

    /// <summary>Checks publication authority for the independently loaded archive.</summary>
    /// <param name="revision">The captured source generation.</param>
    /// <returns>Whether this pane still presents that source.</returns>
    private bool IsCurrentSource(long revision) => !_disposed && revision == _sourceRevision;

    /// <summary>Rejects callbacks from replaced sources and completed or canceled job owners.</summary>
    /// <param name="sourceRevision">The source captured by the job.</param>
    /// <param name="jobRevision">The complete action's identity.</param>
    /// <returns>Whether publication belongs to the active job and current source.</returns>
    private bool IsCurrentJob(long sourceRevision, long jobRevision)
        => IsCurrentSource(sourceRevision) && jobRevision == _jobRevision;

    /// <summary>Reports an admitted action failure only while the pane can still present it.</summary>
    /// <param name="status">The immutable authority of the original request, never a newly rebound source scope.</param>
    /// <param name="error">The original picker, dispatch or callback failure.</param>
    private void ReportFailure(ScopedWindowWorkflowServices? status, Exception error)
    {
        Trace.TraceError("Archive pane operation failed: {0}", error);
        if (!_disposed)
        {
            status?.SetStatusResource("Status.ArchiveOperationFailed", error.Message);
        }
    }

    /// <summary>Retires replaced and unpublished archive roots while keeping failed handles available for retry.</summary>
    /// <param name="status">Status captured by the request that produced these retired roots.</param>
    private async Task RetireUnusedArchiveInputsAsync(ScopedWindowWorkflowServices status)
    {
        foreach (var input in _archiveInputs.Where(input => !ReferenceEquals(input, _selectedInput)).ToArray())
        {
            try
            {
                await input.DisposeAsync();
                _archiveInputs.Remove(input);
            }
            catch (Exception error)
            {
                ReportFailure(status, error);
                Trace.TraceError("Archive input retirement failed: {0}", error);
            }
        }
    }

    /// <summary>Closes admission synchronously, cancels processing and drains full actions before the window closes.</summary>
    /// <returns>The shared active shutdown attempt; failed archive retirement can be explicitly retried.</returns>
    public ValueTask DisposeAsync()
    {
        if (_shutdown is null || _shutdown.IsFaulted || _shutdown.IsCanceled)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _shutdown = completion.Task;
            _disposed = true;
            Exception? presentationFailure = null;
            try
            {
                // Close Shared's independent pending slot before native callbacks or awaited owner drains.
                _exportPresentation?.Clear();
            }
            catch (Exception error)
            {
                presentationFailure = error;
            }
            _focusedRow = null;
            ArchiveSearchToolbar.SearchChanged -= ArchiveSearchChanged;
            ArchiveOutputFolder.PathChanged -= OutputPathChanged;
            ArchiveOutputFolder.BrowseRequested -= OutputBrowseRequested;
            SharedTable.SetProjectionChangedHandler(FileTableHost, null);
            if (_localization is { } localization)
            {
                localization.Language.Changed -= OnLanguageChanged;
                _localization = null;
            }
            ++_sourceRevision;
            ++_outputRevision;
            ++_jobRevision;
            StatusAuthorityChanged?.Invoke();
            IsEnabled = false;
            _ = CompleteShutdownAsync(completion, presentationFailure);
        }
        return new ValueTask(_shutdown);
    }

    /// <summary>Observes every owner even if cancellation or another independent action reports a failure.</summary>
    /// <param name="completion">The shutdown marker published before callbacks can reenter.</param>
    /// <param name="presentationFailure">An immediate display-fence failure, retained while every owner drains.</param>
    private async Task CompleteShutdownAsync(TaskCompletionSource completion, Exception? presentationFailure)
    {
        List<Exception> failures = [];
        if (presentationFailure is not null)
        {
            failures.Add(presentationFailure);
        }
        Task[] drains =
        [
            _openAction.DisposeAsync().AsTask(), _outputAction.DisposeAsync().AsTask(),
            _extraction.DisposeAsync().AsTask(), _listing.DisposeAsync().AsTask()
        ];
        try
        {
            if (_cts is { } cancellation)
            {
                _cancellationDrain = cancellation.CancelAsync();
                await _cancellationDrain;
            }
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        foreach (var drain in drains)
        {
            try
            {
                await drain;
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }
        // Clear borrowed rows before roots retire, including the first shutdown and cleanup retries.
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
        _files.Clear();
        try
        {
            await ArchiveSearchToolbar.DisposeAsync();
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
                    throw new InvalidOperationException("The archive search filter is still updating.");
                }
                // Disposal commits before native collection observers can report an independent failure.
                _filterDisposed = true;
                _filter.Dispose();
            }
        }
        catch (Exception error)
        {
            failures.Add(error);
        }
        // The existing complete operation owners have drained before borrowed status retirement.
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
        // All preparation and extraction callbacks have drained before roots or failed final children retire.
        _selectedInput = null;
        foreach (var job in _archiveJobs.ToArray())
        {
            try
            {
                await job.DisposeAsync();
                _archiveJobs.Remove(job);
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }
        // An uncleared borrowed projection keeps its source reachable for the next explicit shutdown attempt.
        if (_filterDisposed || _filter.SourceCount == 0)
        {
            foreach (var input in _archiveInputs.ToArray())
            {
                try
                {
                    await input.DisposeAsync();
                    _archiveInputs.Remove(input);
                }
                catch (Exception error)
                {
                    failures.Add(error);
                }
            }
        }
        if (failures.Count > 0)
        {
            completion.TrySetException(new AggregateException("Archive extractor shutdown failed.", failures));
        }
        else
        {
            completion.TrySetResult();
        }
    }
}
