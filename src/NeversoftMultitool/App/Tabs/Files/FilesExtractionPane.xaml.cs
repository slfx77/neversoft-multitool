// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>
///     The Extraction settings rail page of Explore &gt; Assets, BMT's (AssetBrowserTab.xaml:739-853): the Archives,
///     Textures, Bitmaps, Audio and Video sections (<see cref="FilesExtractionSettings" />), the output folder, the
///     Extraction results (<see cref="FilesExtractionResultsTable" />), Extract and Cancel, and the progress. Extract
///     is BMT's Start: it writes every checked file as it is and converts the kinds whose Convert box is on
///     (<see cref="FilesExtractionRun" />). The output folder no longer follows the opened source, as copies into the
///     source folder would land on themselves: while it is empty, Extract asks for one first, as BMT's "Choose
///     destination and extract" does. The bottom strip's Extract selected, which opens this page, is enabled with
///     Extract, as BMT's pane enables both.
/// </summary>
/// <remarks>Use on the UI thread. Nothing on the page is remembered between sessions, as in BMT.</remarks>
public sealed partial class FilesExtractionPane : UserControl, IAsyncDisposable
{
    private readonly FilesExtractionRun _run;
    private readonly FilesExtractionSettings _settings;
    private readonly FilesVabMemberChecks _vabMembers;
    private bool _starting;
    private FilesAudioRows? _audioRows;
    private FilesBitmapRows? _bitmapRows;
    private FilesGalleryChecks? _checks;
    private bool _disposed;
    private Button? _extractSelected;
    private bool _hasSource;
    private ScopedWindowWorkflowServices? _paneStatus;
    private Action? _refreshTree;
    private FilesTextureRows? _rows;
    private long _sourceEpoch;

    /// <summary>Creates the page; <see cref="Configure" /> and <see cref="ConfigureStatus" /> connect it.</summary>
    public FilesExtractionPane()
    {
        InitializeComponent();
        _settings = new FilesExtractionSettings
        {
            ArchivesSection = ArchivesSection,
            RecursiveArchives = RecursiveArchives,
            TexturesSection = TexturesSection,
            ConvertTextures = ConvertTextures,
            KeepCommonTextures = KeepCommonTextures,
            TextureOptions = new TexturesExtractionSection(CreateSubdirectories, IncludeDds, IncludeMipAtlas),
            BitmapsSection = BitmapsSection,
            ConvertBitmaps = ConvertBitmaps,
            KeepCommonBitmaps = KeepCommonBitmaps,
            AudioSection = AudioSection,
            ConvertAudio = ConvertAudio,
            VabRate = VabRate,
            VideoSection = VideoSection,
            ConvertVideos = ConvertVideos,
            FfmpegNotice = FfmpegNotice
        };
        _settings.Start();
        _run = new FilesExtractionRun(ExtractionProgress, ExtractionStatus, ExtractionResults, UpdateCommands);
        _vabMembers = new FilesVabMemberChecks(VabSelection, VabBanks, UpdateCommands);
        ConvertAudio.Checked += OnAudioOptionsChanged;
        ConvertAudio.Unchecked += OnAudioOptionsChanged;
        RecursiveArchives.Checked += OnAudioOptionsChanged;
        RecursiveArchives.Unchecked += OnAudioOptionsChanged;
        OutputFolder.BrowseRequested += OnOutputBrowseRequested;
        ExtractButton.Click += OnExtractClick;
        CancelButton.Click += OnCancelClick;
    }

    /// <summary>
    ///     Connects the texture, bitmap and audio rows, the checks Extract writes and the bottom strip's Extract
    ///     selected.
    /// </summary>
    /// <param name="rows">The texture rows shared with the preview and the tile pictures.</param>
    /// <param name="bitmapRows">The bitmap rows shared with the preview and the tiles; they carry each width.</param>
    /// <param name="audioRows">The audio rows shared with the preview, which keep each file's admission.</param>
    /// <param name="checks">The source's checks; their Extract selected is enabled with Extract.</param>
    /// <param name="refreshTree">Shows the archives an Extract opened in the tree, with their checks.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal void Configure(FilesTextureRows rows, FilesBitmapRows bitmapRows, FilesAudioRows audioRows,
        FilesGalleryChecks checks, Action refreshTree)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(bitmapRows);
        ArgumentNullException.ThrowIfNull(audioRows);
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(refreshTree);
        _rows = rows;
        _bitmapRows = bitmapRows;
        _audioRows = audioRows;
        _checks = checks;
        _refreshTree = refreshTree;
        _extractSelected = checks.ExtractSelected;
        checks.Changed += OnChecksChanged;
        FollowChecks();
    }

    /// <summary>
    ///     Keeps the pane's first status, which outlives every source, for the Extract; the first call also connects
    ///     the output folder and the progress text to the window's language.
    /// </summary>
    /// <param name="status">The pane's status service.</param>
    internal void ConfigureStatus(ScopedWindowWorkflowServices status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (_disposed || _paneStatus is not null)
        {
            return;
        }

        _paneStatus = status;
        OutputFolder.Initialize(status.Localization, "Files.Extraction.Output");
        _run.Initialize(status.Localization);
        status.Localization.Bind(FfmpegNotice, InfoBar.TitleProperty, "Files.Extraction.Video.FfmpegMissing.Title");
        status.Localization.Bind(FfmpegNotice, InfoBar.MessageProperty, "Files.Extraction.Video.FfmpegMissing.Message");
    }

    /// <summary>A source is listed: Extract is offered while something of it is checked.</summary>
    internal void ShowSource()
    {
        if (_disposed)
        {
            return;
        }

        _hasSource = true;
        FollowChecks();
    }

    /// <summary>
    ///     The source is being replaced: an archive listing before an Extract stops and Extract waits for the next
    ///     source; a running part continues unseen, and a part still waiting behind it runs unseen too.
    /// </summary>
    /// <returns>Completion after the progress is cleared and failed inputs retried.</returns>
    internal async Task ResetAsync()
    {
        if (_disposed)
        {
            return;
        }

        _hasSource = false;
        // An Extract pressed for the old source no longer writes on the page, as the Bitmaps view revoked it.
        _sourceEpoch++;
        UpdateCommands();
        await Task.WhenAll(_run.ResetAsync(), _vabMembers.ResetAsync());
    }

    /// <summary>Stops following the controls, then cancels and drains a running Extract.</summary>
    /// <returns>Completion after the jobs retired.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_checks is { } checks)
        {
            checks.Changed -= OnChecksChanged;
        }

        OutputFolder.BrowseRequested -= OnOutputBrowseRequested;
        ExtractButton.Click -= OnExtractClick;
        CancelButton.Click -= OnCancelClick;
        ConvertAudio.Checked -= OnAudioOptionsChanged;
        ConvertAudio.Unchecked -= OnAudioOptionsChanged;
        RecursiveArchives.Checked -= OnAudioOptionsChanged;
        RecursiveArchives.Unchecked -= OnAudioOptionsChanged;
        _settings.Dispose();
        await Task.WhenAll(_run.DisposeAsync().AsTask(), _vabMembers.DisposeAsync().AsTask());
    }

    /// <summary>
    ///     Offers Extract and Extract selected while something is checked and no Extract runs, and Cancel while one
    ///     runs. Extract needs no output folder: it asks for one while the field is empty.
    /// </summary>
    private void UpdateCommands()
    {
        var busy = _run.IsBusy;
        var ready = !_disposed && _hasSource && !busy && !_starting && _checks?.CheckedCount > 0 && _vabMembers.CanExtract;
        ExtractButton.IsEnabled = ready;
        CancelButton.IsEnabled = !_disposed && busy;
        if (_extractSelected is { } extractSelected)
        {
            extractSelected.IsEnabled = ready;
        }
    }

    /// <summary>Follows the checks: the commands, and the sections shown for the kinds checked.</summary>
    private void FollowChecks()
    {
        _settings.Show(_checks?.Current is { } current ? current.Checks.CheckedKinds : FilesExtractionKinds.None);
        if (_hasSource && ConvertAudio.IsChecked == true && _checks?.Current is { } source && _audioRows is { } rows)
        {
            _vabMembers.Show(source.Tree, rows, source.Checks.CaptureFiles(RecursiveArchives.IsChecked == true), true);
        }
        else
        {
            _vabMembers.Show(_checks?.Current?.Tree, _audioRows, [], false);
        }

        UpdateCommands();
    }

    private void OnAudioOptionsChanged(object sender, RoutedEventArgs args) => FollowChecks();

    /// <summary>Follows a change of the checks, or a source attached or detached.</summary>
    /// <param name="sender">The gallery's checks.</param>
    /// <param name="args">Unused.</param>
    private void OnChecksChanged(object? sender, EventArgs args)
    {
        if (!_disposed)
        {
            FollowChecks();
        }
    }

    /// <summary>Picks an output folder, which stays for the session.</summary>
    /// <param name="sender">The output folder control.</param>
    /// <param name="args">Unused.</param>
    private async void OnOutputBrowseRequested(object sender, RoutedEventArgs args)
    {
        if (_disposed || _paneStatus is not { } status)
        {
            return;
        }

        try
        {
            await OutputFolder.PickAsync(() => status.PickFolderAsync(), () => !_disposed);
        }
        catch (Exception error)
        {
            if (!_disposed)
            {
                status.SetStatus(error.Message);
            }
        }
    }

    /// <summary>
    ///     Writes the checked files after the output folder is known. The current options and member choices are
    ///     captured together; a refresh cannot turn a previously selected subset into a whole-bank conversion.
    /// </summary>
    /// <param name="sender">Extract.</param>
    /// <param name="args">Unused.</param>
    private async void OnExtractClick(object sender, RoutedEventArgs args)
    {
        if (_disposed || _starting || _run.IsBusy || !_vabMembers.CanExtract || _paneStatus is not { } status || _rows is not { } rows ||
            _bitmapRows is not { } bitmapRows || _audioRows is not { } audioRows || _checks?.Current is not { } target)
        {
            return;
        }

        var epoch = _sourceEpoch;
        var beforePicker = _vabMembers.Capture();
        _starting = true;
        UpdateCommands();
        try
        {
            var output = await OutputFolder.CaptureAsync(() => status.PickFolderAsync(),
                () => !_disposed && epoch == _sourceEpoch);
            if (output is null || _disposed || epoch != _sourceEpoch || _checks?.Current is not { } now ||
                !ReferenceEquals(now.Checks, target.Checks) || !ReferenceEquals(now.Tree, target.Tree))
            {
                return;
            }

            FollowChecks();
            var choices = _settings.Capture();
            var vabMembers = _vabMembers.Capture();
            if (choices.ConvertAudio && beforePicker.Keys.FirstOrDefault(file =>
                    !vabMembers.TryGetValue(file, out var selected) || !beforePicker[file].SetEquals(selected)) is { } changedBank)
            {
                status.SetStatusResource("Files.Audio.MemberSelectionChanged", changedBank.Path);
                return;
            }
            if (!_vabMembers.CanExtract)
            {
                status.SetStatusResource("Files.Audio.MembersNotReady");
                return;
            }

            await _run.RunAsync(new FilesExtractionRequest(now.Tree, now.Checks, rows, bitmapRows, audioRows, output,
                choices, _settings.CaptureTextureOptions(), status, _refreshTree ?? (static () => { }), () => epoch == _sourceEpoch)
            {
                VabMembers = vabMembers
            });
        }
        catch (Exception error)
        {
            Trace.TraceError("Extraction could not start: {0}", error);
            if (!_disposed)
            {
                status.SetStatusResource("Files.Extract.Failed", error.Message);
            }
        }
        finally
        {
            _starting = false;
            if (!_disposed)
            {
                UpdateCommands();
            }
        }
    }

    /// <summary>Stops the archive listing, the probe or the running part; no part waiting behind it starts.</summary>
    /// <param name="sender">Cancel.</param>
    /// <param name="args">Unused.</param>
    private void OnCancelClick(object sender, RoutedEventArgs args) => _run.Cancel();
}
