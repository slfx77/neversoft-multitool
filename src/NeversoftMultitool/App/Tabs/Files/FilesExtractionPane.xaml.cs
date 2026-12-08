// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>
///     The Extraction settings rail page of Explore &gt; Assets: the Textures section
///     (<see cref="TexturesExtractionSection" />), the Bitmaps and Video sections, the output folder, Extract and
///     Cancel, and the export's progress. The output folder follows the opened source's folder, as the media views'
///     did, until the person types or picks one. Extract is BMT's Start (AssetBrowserTab.xaml:847): it exports the
///     checked texture files (<see cref="FilesChecks.CaptureTextureFiles" />) through
///     <see cref="FilesTextureExtraction" />, then converts the checked bitmap files through
///     <see cref="FilesBitmapExtraction" /> and the checked video files through <see cref="FilesVideoExtraction" />.
///     The bottom strip's Extract selected, which opens this page, is enabled with it, as BMT's pane enables both.
/// </summary>
/// <remarks>Use on the UI thread.</remarks>
public sealed partial class FilesExtractionPane : UserControl, IAsyncDisposable
{
    private readonly FilesBitmapExtraction _bitmapJob;
    private readonly FilesTextureExtraction _job;
    private readonly TexturesExtractionSection _textures;
    private readonly FilesVideoExtraction _videoJob;
    private FilesBitmapRows? _bitmapRows;
    private FilesGalleryChecks? _checks;
    private bool _disposed;
    private Button? _extractSelected;
    private bool _hasSource;
    private CancellationTokenSource? _listing;
    private bool _outputChosen;
    private ScopedWindowWorkflowServices? _paneStatus;
    private Action? _refreshTree;
    private FilesTextureRows? _rows;
    private CancellationTokenSource? _run;
    private bool _settingDefaultOutput;
    private long _sourceEpoch;

    /// <summary>Creates the page; <see cref="Configure" /> and <see cref="ConfigureStatus" /> connect it.</summary>
    public FilesExtractionPane()
    {
        InitializeComponent();
        _textures = new TexturesExtractionSection(CreateSubdirectories, IncludeDds, IncludeMipAtlas);
        _job = new FilesTextureExtraction(ExtractionProgress, ExtractionStatus, UpdateCommands);
        _bitmapJob = new FilesBitmapExtraction(ExtractionProgress, ExtractionStatus, UpdateCommands);
        _videoJob = new FilesVideoExtraction(ExtractionProgress, ExtractionStatus, UpdateCommands);
        FfmpegNotice.IsOpen = SfdConverter.FindFfmpeg() is null;
        OutputFolder.PathChanged += OnOutputPathChanged;
        OutputFolder.BrowseRequested += OnOutputBrowseRequested;
        ExtractButton.Click += OnExtractClick;
        CancelButton.Click += OnCancelClick;
    }

    /// <summary>
    ///     Connects the texture and bitmap rows, the checks Extract exports and the bottom strip's Extract selected.
    /// </summary>
    /// <param name="rows">The texture rows shared with the preview and the tile pictures.</param>
    /// <param name="bitmapRows">The bitmap rows shared with the preview and the tiles; they carry each width.</param>
    /// <param name="checks">The source's checks as the gallery shows them.</param>
    /// <param name="refreshTree">Shows the archives an Extract listed in the tree, with their checks.</param>
    /// <param name="extractSelected">Extract selected, enabled with Extract while there is something to export.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal void Configure(FilesTextureRows rows, FilesBitmapRows bitmapRows, FilesGalleryChecks checks,
        Action refreshTree, Button extractSelected)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(bitmapRows);
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(refreshTree);
        ArgumentNullException.ThrowIfNull(extractSelected);
        _rows = rows;
        _bitmapRows = bitmapRows;
        _checks = checks;
        _refreshTree = refreshTree;
        _extractSelected = extractSelected;
        checks.Changed += OnChecksChanged;
        UpdateCommands();
    }

    /// <summary>
    ///     Keeps the pane's first status, which outlives every source, for the export; the first call also connects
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
        _job.Initialize(status.Localization);
        _bitmapJob.Initialize(status.Localization);
        _videoJob.Initialize(status.Localization);
        status.Localization.Bind(FfmpegNotice, InfoBar.TitleProperty, "Files.Extraction.Video.FfmpegMissing.Title");
        status.Localization.Bind(FfmpegNotice, InfoBar.MessageProperty, "Files.Extraction.Video.FfmpegMissing.Message");
    }

    /// <summary>A source is listed: Extract is offered, and the output folder follows the source's folder unless chosen.</summary>
    /// <param name="folder">The opened folder, or the folder holding the opened archive; null or empty keeps the output.</param>
    internal void ShowSource(string? folder)
    {
        if (_disposed)
        {
            return;
        }

        _hasSource = true;
        if (!_outputChosen && !string.IsNullOrEmpty(folder))
        {
            _settingDefaultOutput = true;
            try
            {
                OutputFolder.Path = folder;
            }
            finally
            {
                _settingDefaultOutput = false;
            }
        }

        UpdateCommands();
    }

    /// <summary>
    ///     The source is being replaced: an archive listing before an export stops and Extract waits for the next
    ///     source; a running export continues unseen, and a conversion still waiting behind it runs unseen too.
    /// </summary>
    /// <returns>Completion after the progress is cleared and failed texture, bitmap and video inputs retried.</returns>
    internal async Task ResetAsync()
    {
        if (_disposed)
        {
            return;
        }

        _hasSource = false;
        // An Extract pressed for the old source no longer writes on the page, as the Bitmaps view revoked it.
        _sourceEpoch++;
        StopListing();
        UpdateCommands();
        var textures = _job.ResetAsync();
        var bitmaps = _bitmapJob.ResetAsync();
        var videos = _videoJob.ResetAsync();
        await Task.WhenAll(textures, bitmaps, videos);
    }

    /// <summary>Stops following the controls and an archive listing, then cancels and drains running exports.</summary>
    /// <returns>Completion after the exports retired.</returns>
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

        OutputFolder.PathChanged -= OnOutputPathChanged;
        OutputFolder.BrowseRequested -= OnOutputBrowseRequested;
        ExtractButton.Click -= OnExtractClick;
        CancelButton.Click -= OnCancelClick;
        StopListing();
        if (_run is { } running)
        {
            await running.CancelAsync();
        }

        var textures = _job.DisposeAsync().AsTask();
        var bitmaps = _bitmapJob.DisposeAsync().AsTask();
        var videos = _videoJob.DisposeAsync().AsTask();
        await Task.WhenAll(textures, bitmaps, videos);
    }

    /// <summary>Stops the archive listing before an export, if one runs; that Extract ends without exporting.</summary>
    private void StopListing() => _listing?.Cancel();

    /// <summary>
    ///     Offers Extract selected while something exportable is checked and no Extract runs (its archive listing, its
    ///     texture export or its bitmap or video conversion), Extract then too once there is an output folder, and
    ///     Cancel while one runs.
    /// </summary>
    private void UpdateCommands()
    {
        var busy = _run is not null || _job.IsBusy || _bitmapJob.IsBusy || _videoJob.IsBusy || _listing is not null;
        var ready = !_disposed && _hasSource && !busy && _checks?.CheckedCount > 0;
        ExtractButton.IsEnabled = ready && !string.IsNullOrWhiteSpace(OutputFolder.Path);
        CancelButton.IsEnabled = !_disposed && busy;
        if (_extractSelected is { } extractSelected)
        {
            extractSelected.IsEnabled = ready;
        }
    }

    /// <summary>Follows the checks: Extract and Extract selected need something exportable checked.</summary>
    /// <param name="sender">The gallery's checks.</param>
    /// <param name="args">Unused.</param>
    private void OnChecksChanged(object? sender, EventArgs args)
    {
        if (!_disposed)
        {
            UpdateCommands();
        }
    }

    /// <summary>A typed output folder is the person's choice from now on.</summary>
    /// <param name="sender">The output folder control.</param>
    /// <param name="args">Unused.</param>
    private void OnOutputPathChanged(object? sender, EventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        if (!_settingDefaultOutput)
        {
            _outputChosen = true;
        }

        UpdateCommands();
    }

    /// <summary>Picks an output folder; picking the folder already shown is a choice too.</summary>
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
            var path = await OutputFolder.PickAsync(() => status.PickFolderAsync(), () => !_disposed);
            if (path is null || _disposed)
            {
                return;
            }

            _outputChosen = true;
            UpdateCommands();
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
    ///     Exports the checked texture files and converts the checked bitmap and video files, as BMT's Start exports
    ///     the checked assets. The archives under the checks that the Textures view's scan read are listed first
    ///     (nested in a checked archive, and checked DS carts in the opened folder), and their entries take their
    ///     archive's check; then each checked texture file, and the container of each checked texture, is exported
    ///     once, in tree order; then each checked bitmap file is converted to PNG, and each checked video file to MP4
    ///     (with ffmpeg, as in the Video view). The bitmap and video leases are taken here, so a source change during
    ///     an earlier part does not drop the conversions behind it, which then run without showing on the new source's
    ///     page; Cancel stops the running part and those after it. A refused Extract says why on the page and in the
    ///     window status.
    /// </summary>
    /// <param name="sender">Extract.</param>
    /// <param name="args">Unused.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "A conversion takes its leases and releases them, also when refused; else finally does.")]
    private async void OnExtractClick(object sender, RoutedEventArgs args)
    {
        if (_disposed || _run is not null || _job.IsBusy || _bitmapJob.IsBusy || _videoJob.IsBusy ||
            _listing is not null || _paneStatus is not { } status || _rows is not { } rows ||
            _bitmapRows is not { } bitmapRows || _checks?.Current is not { } target ||
            !OutputFolder.TryCapturePath(out var output) || output is null)
        {
            return;
        }

        var epoch = _sourceEpoch;
        using var run = new CancellationTokenSource();
        _run = run;
        UpdateCommands();
        BrowseLeaseSet? bitmapLeases = null;
        BrowseLeaseSet? videoLeases = null;
        try
        {
            if (!await ListArchivesAsync(target.Tree, target.Checks.CheckedBranches()) || _disposed ||
                run.IsCancellationRequested || _checks?.Current is not { } now ||
                !ReferenceEquals(now.Checks, target.Checks))
            {
                return;
            }

            // The listing refreshed the tree, whose checks then cover the archives' entries; synced here too, so the
            // capture covers them even while no tree is bound.
            now.Checks.Sync();
            var textures = FilesTextureExport.Plan(rows, now.Tree, now.Checks.CaptureTextureFiles(), output,
                _textures.Capture());
            var bitmaps = FilesBitmapExport.Capture(bitmapRows, now.Tree, now.Checks.CaptureBitmapFiles(), output);
            var videos = FilesVideoExport.Capture(now.Tree, now.Checks.CaptureVideoFiles(), output);
            if (textures is null && bitmaps is null && videos is null)
            {
                Report(status, epoch, "Files.Extract.NothingChecked");
                return;
            }

            if (bitmaps is { } planned)
            {
                var held = new BrowseLeaseSet();
                bitmapLeases = held;
                if (!planned.Files.All(file => held.Hold(file, planned.Tree)))
                {
                    // A scope the tree no longer holds: the source is closing, and the bitmaps are not read.
                    bitmaps = null;
                }
            }

            if (videos is { } plannedVideos)
            {
                var held = new BrowseLeaseSet();
                videoLeases = held;
                if (!plannedVideos.Files.All(file => held.Hold(file, plannedVideos.Tree)))
                {
                    videos = null;
                }
            }

            if (textures is not null)
            {
                await _job.RunAsync(textures, status);
            }

            if (bitmaps is not null && bitmapLeases is { } leases && !_disposed && !run.IsCancellationRequested)
            {
                // The conversion takes the leases, and releases them even when it is refused. It shows on the page
                // only while the source Extract was pressed for is still open.
                bitmapLeases = null;
                await _bitmapJob.RunAsync(bitmaps, leases, status, () => epoch == _sourceEpoch);
            }

            if (videos is not null && videoLeases is { } heldVideos && !_disposed && !run.IsCancellationRequested)
            {
                // The conversion takes the leases; without ffmpeg, or with no file its gates admit, it says why not.
                videoLeases = null;
                if (await _videoJob.RunAsync(videos, heldVideos, status, () => epoch == _sourceEpoch) is { } refusal)
                {
                    Report(status, epoch, refusal);
                }
            }
        }
        catch (Exception error)
        {
            Trace.TraceError("Extraction failed: {0}", error);
            Report(status, epoch, "Files.Extract.Failed", error.Message);
        }
        finally
        {
            if (ReferenceEquals(_run, run))
            {
                _run = null;
            }

            if (!_disposed)
            {
                UpdateCommands();
            }

            await ReleaseAsync(bitmapLeases);
            await ReleaseAsync(videoLeases);
        }
    }

    /// <summary>Releases leases an Extract took but did not hand to a conversion; a failure is traced.</summary>
    /// <param name="leases">The leases, or null.</param>
    /// <returns>Completion after the release.</returns>
    private static async Task ReleaseAsync(BrowseLeaseSet? leases)
    {
        if (leases is null)
        {
            return;
        }

        try
        {
            await leases.DisposeAsync();
        }
        catch (Exception error)
        {
            Trace.TraceError("Leases of a stopped Extract could not be released: {0}", error);
        }
    }

    /// <summary>
    ///     Lists the archives an Extract reads before its export is planned, with "Opening x..." on the page and Cancel
    ///     offered meanwhile, as the Textures view's scan showed its archive entries being read. The tree is refreshed
    ///     afterwards, a stopped listing included, so the archives it opened show their entries with their checks.
    /// </summary>
    /// <param name="tree">The tree shown.</param>
    /// <param name="branches">The highest checked nodes (<see cref="FilesChecks.CheckedBranches" />).</param>
    /// <returns>False when Cancel, another source or the page's disposal stopped the listing.</returns>
    private async Task<bool> ListArchivesAsync(BrowseTree tree, IReadOnlyList<BrowseNode> branches)
    {
        using var listing = new CancellationTokenSource();
        _listing = listing;
        UpdateCommands();
        // Made on the UI thread, so reports arrive there; a report after the listing ended or was stopped is dropped.
        var opening = new Progress<string>(name =>
        {
            if (ReferenceEquals(_listing, listing) && !listing.IsCancellationRequested)
            {
                _job.ShowMessage("Files.Status.Opening", name);
            }
        });
        try
        {
            foreach (var branch in branches)
            {
                await FilesTextureFiles.ListTextureArchivesAsync(tree, branch, opening, listing.Token);
            }

            return true;
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException)
        {
            // Cancel says so itself; another source or the page's disposal ends the Extract without a message.
            return false;
        }
        finally
        {
            _listing = null;
            UpdateCommands();
            if (!_disposed)
            {
                _refreshTree?.Invoke();
            }
        }
    }

    /// <summary>Writes a message to the window status and, while its source is still open, on the page.</summary>
    /// <param name="status">The pane's status service.</param>
    /// <param name="epoch">The <see cref="_sourceEpoch" /> of the source the message is about.</param>
    /// <param name="key">The catalog key.</param>
    /// <param name="arguments">The message's values.</param>
    private void Report(ScopedWindowWorkflowServices status, long epoch, string key, params object?[] arguments)
    {
        status.SetStatusResource(key, arguments);
        if (epoch == _sourceEpoch)
        {
            _job.ShowMessage(key, arguments);
        }
    }

    /// <summary>
    ///     Stops the archive listing before an export, or asks the running export or conversion to stop; either way a
    ///     conversion still waiting behind it does not start.
    /// </summary>
    /// <param name="sender">Cancel.</param>
    /// <param name="args">Unused.</param>
    private void OnCancelClick(object sender, RoutedEventArgs args)
    {
        _run?.Cancel();
        if (_listing is null)
        {
            if (_job.IsBusy)
            {
                _job.Cancel();
            }

            if (_bitmapJob.IsBusy)
            {
                _bitmapJob.Cancel();
            }

            if (_videoJob.IsBusy)
            {
                _videoJob.Cancel();
            }

            return;
        }

        StopListing();
        if (_paneStatus is { } status)
        {
            Report(status, _sourceEpoch, "Files.Extract.Cancelled");
        }
    }
}
