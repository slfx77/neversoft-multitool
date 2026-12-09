// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>What one Extract works from, captured when it is pressed.</summary>
/// <param name="Tree">The tree shown.</param>
/// <param name="Checks">The tree's checks.</param>
/// <param name="TextureRows">The texture rows shared with the preview and the tile pictures.</param>
/// <param name="BitmapRows">The bitmap rows shared with the preview and the tiles; they carry each width.</param>
/// <param name="Output">The output folder.</param>
/// <param name="Choices">The Extraction page's choices.</param>
/// <param name="TextureOptions">The Textures section's options, for converted textures.</param>
/// <param name="Status">The pane's first status, which outlives the source.</param>
/// <param name="RefreshTree">Shows the archives an Extract opened in the tree, with their checks.</param>
/// <param name="Shown">Whether the source Extract was pressed for is still the one the page shows.</param>
internal sealed record FilesExtractionRequest(BrowseTree Tree, FilesChecks Checks, FilesTextureRows TextureRows,
    FilesBitmapRows BitmapRows, string Output, FilesExtractionChoices Choices,
    TexturesExtractionOptions TextureOptions, ScopedWindowWorkflowServices Status, Action RefreshTree,
    Func<bool> Shown);

/// <summary>
///     One Extract of the Files Extraction page, BMT's Start (AssetBrowserTab.xaml:847): with Recursively extract
///     archives on, the checked archives are opened first ("Opening x..."); then the checked files are captured
///     (<see cref="FilesChecks.CaptureFiles" />), the files whose route depends on their bytes are probed
///     (<see cref="FilesFileProbe" />), and each file is sent where its section says
///     (<see cref="FilesExtractionRules.Split" />): the texture exporters, the bitmap converter and the video
///     conversion for the kinds set to Convert, and a copy as it is for every other file and for any file a converter
///     cannot read, a video the Video view's gates refuse included (<see cref="FilesVideoExport.AdmitAsync" />). An
///     Extract in which two checked files would write one path stops before anything is written
///     (<see cref="FilesOriginalExport.FirstShared" />).
/// </summary>
/// <remarks>
///     <para>
///         The parts run in turn: texture conversion, then the copies, then bitmap and video conversion. The texture
///         export takes its leases as it starts, at once; the leases of the copies, the bitmaps and the videos are
///         taken when Extract is pressed, so a source change during an earlier part drops nothing behind it, which
///         then runs without showing on the new source's page. Cancel stops the running part and those after it, and
///         one message says so at the end, whichever part was running: "Extraction cancelled. Files already written
///         are kept."
///     </para>
///     <para>Use on the UI thread. One Extract runs at a time; the four jobs share the page's bar and text.</para>
/// </remarks>
internal sealed class FilesExtractionRun : IAsyncDisposable
{
    private readonly RetainedAsyncDisposal _admissionReleases = new();
    private readonly FilesBitmapExtraction _bitmaps;
    private readonly Action _changed;
    private readonly FilesOriginalExtraction _originals;
    private readonly FilesTextureExtraction _textures;
    private readonly FilesVideoExtraction _videos;
    private bool _disposed;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "Borrowed: ListArchivesAsync owns and disposes the listing it publishes here.")]
    private CancellationTokenSource? _listing;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "Borrowed: RunAsync owns and disposes the Extract's source it publishes here.")]
    private CancellationTokenSource? _run;

    /// <summary>Makes the four jobs over the page's progress bar and status text; nothing runs until Extract.</summary>
    /// <param name="progress">The page's progress bar.</param>
    /// <param name="statusText">The text under it.</param>
    /// <param name="changed">Refreshes Extract and Cancel when a part starts or ends.</param>
    internal FilesExtractionRun(ProgressBar progress, TextBlock statusText, Action changed)
    {
        _changed = changed;
        _textures = new FilesTextureExtraction(progress, statusText, changed);
        _originals = new FilesOriginalExtraction(progress, statusText, changed);
        _bitmaps = new FilesBitmapExtraction(progress, statusText, changed);
        _videos = new FilesVideoExtraction(progress, statusText, changed);
    }

    /// <summary>Whether an Extract runs: its archive listing, its probe or any of its parts.</summary>
    internal bool IsBusy => _run is not null || _listing is not null || _textures.IsBusy || _originals.IsBusy ||
                            _bitmaps.IsBusy || _videos.IsBusy;

    /// <summary>Uses the window's language for the progress text, once.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization)
    {
        _textures.Initialize(localization);
        _originals.Initialize(localization);
        _bitmaps.Initialize(localization);
        _videos.Initialize(localization);
    }

    /// <summary>
    ///     Runs one Extract unless one runs. A refused or failed Extract says why on the page and in the window status;
    ///     a cancelled one says so once, at its end.
    /// </summary>
    /// <param name="request">What the Extract works from.</param>
    /// <returns>Completion after every part settled.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "A part takes its leases and releases them, also when refused; else finally does.")]
    internal async Task RunAsync(FilesExtractionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed || IsBusy)
        {
            return;
        }

        using var run = new CancellationTokenSource();
        _run = run;
        _changed();
        BrowseLeaseSet? originalLeases = null;
        BrowseLeaseSet? bitmapLeases = null;
        BrowseLeaseSet? videoLeases = null;
        try
        {
            if (await PlanAsync(request, run.Token) is not { } plan)
            {
                return;
            }

            var originals = plan.Originals;
            var bitmaps = plan.Bitmaps;
            var videos = plan.Videos;
            if (originals is not null && !Hold(originals.Files, request.Tree, out originalLeases))
            {
                // A scope the tree no longer holds: the source is closing, and these files are not read.
                originals = null;
            }

            if (bitmaps is not null && !Hold(bitmaps.Files, bitmaps.Tree, out bitmapLeases))
            {
                bitmaps = null;
            }

            if (videos is not null && !Hold(videos.Files, videos.Tree, out videoLeases))
            {
                videos = null;
            }

            if (plan.Textures is { } textures && !Stopped(run))
            {
                await _textures.RunAsync(textures, request.Status);
            }

            if (originals is not null && originalLeases is { } copied && !Stopped(run))
            {
                // Each part takes its leases, and releases them even when it is refused.
                originalLeases = null;
                await _originals.RunAsync(originals, copied, request.Status, request.Shown);
            }

            if (bitmaps is not null && bitmapLeases is { } converted && !Stopped(run))
            {
                bitmapLeases = null;
                await _bitmaps.RunAsync(bitmaps, converted, request.Status, request.Shown);
            }

            if (videos is not null && videoLeases is { } heldVideos && !Stopped(run))
            {
                // Without ffmpeg, or with no file its gates admit, the video part says why it converted nothing.
                videoLeases = null;
                if (await _videos.RunAsync(videos, heldVideos, request.Status, request.Shown) is { } refusal)
                {
                    Report(request, refusal);
                }
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
            // Cancel says so below.
        }
        catch (Exception error)
        {
            Trace.TraceError("Extraction failed: {0}", error);
            Report(request, "Files.Extract.Failed", error.Message);
        }
        finally
        {
            if (ReferenceEquals(_run, run))
            {
                _run = null;
            }

            if (!_disposed)
            {
                _changed();
            }

            await ReleaseAsync(originalLeases);
            await ReleaseAsync(bitmapLeases);
            await ReleaseAsync(videoLeases);
            if (run.IsCancellationRequested && !_disposed)
            {
                // One message for the whole Extract, in place of the running part's own (follow-up a).
                Report(request, "Files.Extract.Cancelled");
            }
        }
    }

    /// <summary>Stops the archive listing or the probe, and asks every running part to stop.</summary>
    internal void Cancel()
    {
        _run?.Cancel();
        if (_textures.IsBusy)
        {
            _textures.Cancel();
        }

        if (_originals.IsBusy)
        {
            _originals.Cancel();
        }

        if (_bitmaps.IsBusy)
        {
            _bitmaps.Cancel();
        }

        if (_videos.IsBusy)
        {
            _videos.Cancel();
        }
    }

    /// <summary>
    ///     The source is being replaced: an archive listing stops and that Extract ends without a message; a running
    ///     part continues unseen, and a part still waiting behind it runs unseen too.
    /// </summary>
    /// <returns>Completion after the progress is cleared and failed inputs retried.</returns>
    internal async Task ResetAsync()
    {
        if (_listing is { } listing)
        {
            await listing.CancelAsync();
        }

        await Task.WhenAll(_textures.ResetAsync(), _originals.ResetAsync(), _bitmaps.ResetAsync(),
            _videos.ResetAsync(), _admissionReleases.RetryFailedAsync());
    }

    /// <summary>Stops the listing and the running Extract, then cancels and drains every job.</summary>
    /// <returns>Completion after the jobs retired.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_listing is { } listing)
        {
            await listing.CancelAsync();
        }

        if (_run is { } running)
        {
            await running.CancelAsync();
        }

        await Task.WhenAll(_textures.DisposeAsync().AsTask(), _originals.DisposeAsync().AsTask(),
            _bitmaps.DisposeAsync().AsTask(), _videos.DisposeAsync().AsTask(), _admissionReleases.RetryFailedAsync());
    }

    /// <summary>Takes the leases of a part's files on the thread that reads the tree.</summary>
    /// <param name="files">The part's files.</param>
    /// <param name="tree">The tree they belong to.</param>
    /// <param name="leases">Receives the leases, which the caller releases or hands to the part.</param>
    /// <returns>False when a file's scope is gone.</returns>
    private static bool Hold(IReadOnlyList<BrowseNode> files, BrowseTree tree, out BrowseLeaseSet leases)
    {
        var held = new BrowseLeaseSet();
        leases = held;
        return files.All(file => held.Hold(file, tree));
    }

    /// <summary>Releases leases an Extract took but did not hand to a part; a failure is traced.</summary>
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

    /// <summary>Reads the header of each file whose route depends on its bytes, under a lease of its own.</summary>
    /// <param name="tree">The tree shown.</param>
    /// <param name="files">The captured files.</param>
    /// <param name="choices">The page's choices.</param>
    /// <param name="token">Stops the probe.</param>
    /// <returns>The facts of the files read; a file whose scope is gone is not read, and converts.</returns>
    private static async Task<Dictionary<BrowseNode, FilesFileFacts>> ProbeAsync(BrowseTree tree,
        IReadOnlyList<BrowseNode> files, FilesExtractionChoices choices, CancellationToken token)
    {
        Dictionary<BrowseNode, FilesFileFacts> facts = new(ReferenceEqualityComparer.Instance);
        // A lease that does not release fails the Extract, which says so.
        await using var leases = new BrowseLeaseSet();
        List<BrowseNode> read = [];
        foreach (var file in files)
        {
            if (FilesExtractionRules.NeedsFacts(file, choices) && leases.Hold(file, tree))
            {
                read.Add(file);
            }
        }

        foreach (var file in read)
        {
            facts[file] = await FilesFileProbe.ReadAsync(file, tree, token);
        }

        return facts;
    }

    /// <summary>Whether the page was disposed or Cancel was pressed, so no further part starts.</summary>
    /// <param name="run">The Extract's cancellation.</param>
    /// <returns>True when the Extract stops.</returns>
    private bool Stopped(CancellationTokenSource run) => _disposed || run.IsCancellationRequested;

    /// <summary>
    ///     Opens the checked archives when asked, captures what to write, and plans each part. A file a converter
    ///     cannot read (no row, an archive family it cannot borrow, a video the gates refuse, every video while ffmpeg
    ///     is missing) is written as it is instead. Two checked files of one output path stop the Extract here.
    /// </summary>
    /// <param name="request">What the Extract works from.</param>
    /// <param name="token">The Extract's cancellation.</param>
    /// <returns>The parts, or null when the Extract stopped or nothing can be written (which it reports).</returns>
    private async Task<FilesExtractionPlan?> PlanAsync(FilesExtractionRequest request, CancellationToken token)
    {
        var (tree, checks, choices) = (request.Tree, request.Checks, request.Choices);
        if (choices.ArchiveContents &&
            !await ListArchivesAsync(tree, checks.CheckedBranches(), request.RefreshTree, token))
        {
            return null;
        }

        if (_disposed || token.IsCancellationRequested || !request.Shown())
        {
            return null;
        }

        // The listing refreshed the tree, whose checks then cover the archives' entries; synced here too, so the
        // capture covers them even while no tree is bound.
        checks.Sync();
        var files = checks.CaptureFiles(choices.ArchiveContents);
        var facts = await ProbeAsync(tree, files, choices, token);
        if (_disposed || token.IsCancellationRequested || !request.Shown())
        {
            return null;
        }

        var split = FilesExtractionRules.Split(files, choices, facts);
        var output = request.Output;
        // The Video view's gates are asked now, before anything is written, so the copies take a video they refuse.
        var videos = split.Videos.Count == 0 || SfdConverter.FindFfmpeg() is null ? null
            : await FilesVideoExport.AdmitAsync(
                FilesVideoExport.Capture(tree, split.Videos, output), _admissionReleases, token);
        if (_disposed || token.IsCancellationRequested || !request.Shown())
        {
            return null;
        }

        var textures = split.Textures.Count == 0 ? null
            : FilesTextureExport.Plan(request.TextureRows, tree, split.Textures, output, request.TextureOptions);
        var bitmaps = split.Bitmaps.Count == 0 ? null
            : FilesBitmapExport.Capture(request.BitmapRows, tree, split.Bitmaps, output);
        HashSet<BrowseNode> converted = new(ReferenceEqualityComparer.Instance);
        foreach (var part in new[] { textures?.Files, bitmaps?.Files, videos?.Files })
        {
            if (part is not null)
            {
                converted.UnionWith(part);
            }
        }

        var originals = FilesOriginalExport.Plan(tree, [.. files.Where(file => !converted.Contains(file))], output);
        if (textures is null && originals is null && bitmaps is null && videos is null)
        {
            Report(request, "Files.Extract.NothingChecked");
            return null;
        }

        // No part may replace another part's output: two checked files of one path stop the Extract unwritten.
        IReadOnlyList<(BrowseNode File, string Path)> textureOutputs =
            textures is null ? [] : await textures.ReadOutputsAsync();
        if (FilesOriginalExport.FirstShared(
                [.. textureOutputs, .. originals?.Destinations() ?? [], .. videos?.Outputs() ?? []]) is { } shared)
        {
            Report(request, "Files.Extract.OutputsOverlap", shared);
            return null;
        }

        if (textures is not null && originals is not null)
        {
            // A bank names its textures only as it writes them; a copy then refuses a file the conversion wrote.
            await Task.Run(originals.NoteDestinations, token);
        }

        if (_disposed || token.IsCancellationRequested || !request.Shown())
        {
            return null;
        }

        return new FilesExtractionPlan(textures, originals, bitmaps, videos);
    }

    /// <summary>
    ///     Opens the checked archives before the Extract is planned, with "Opening x..." on the page and Cancel offered
    ///     meanwhile. The tree is refreshed afterwards, a stopped listing included, so the archives it opened show
    ///     their entries with their checks.
    /// </summary>
    /// <param name="tree">The tree shown.</param>
    /// <param name="branches">The highest checked nodes (<see cref="FilesChecks.CheckedBranches" />).</param>
    /// <param name="refreshTree">Shows the opened archives in the tree.</param>
    /// <param name="token">The Extract's cancellation.</param>
    /// <returns>False when Cancel, another source or the page's disposal stopped the listing.</returns>
    private async Task<bool> ListArchivesAsync(BrowseTree tree, IReadOnlyList<BrowseNode> branches,
        Action refreshTree, CancellationToken token)
    {
        using var listing = CancellationTokenSource.CreateLinkedTokenSource(token);
        _listing = listing;
        _changed();
        // Made on the UI thread, so reports arrive there; a report after the listing ended or was stopped is dropped.
        var opening = new Progress<string>(name =>
        {
            if (ReferenceEquals(_listing, listing) && !listing.IsCancellationRequested)
            {
                _textures.ShowMessage("Files.Status.Opening", name);
            }
        });
        try
        {
            foreach (var branch in branches)
            {
                await FilesTextureFiles.ListArchivesAsync(tree, branch, opening, listing.Token);
            }

            return true;
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException)
        {
            // Cancel says so at the end of the Extract; another source or the page's disposal says nothing.
            return false;
        }
        finally
        {
            _listing = null;
            _changed();
            if (!_disposed)
            {
                refreshTree();
            }
        }
    }

    /// <summary>Writes a message to the window status and, while its source is still shown, on the page.</summary>
    /// <param name="request">The Extract the message is about.</param>
    /// <param name="key">The catalog key.</param>
    /// <param name="arguments">The message's values.</param>
    private void Report(FilesExtractionRequest request, string key, params object?[] arguments)
    {
        request.Status.SetStatusResource(key, arguments);
        if (request.Shown())
        {
            _textures.ShowMessage(key, arguments);
        }
    }

    /// <summary>The parts of one Extract; a part without files is null.</summary>
    /// <param name="Textures">The texture conversion.</param>
    /// <param name="Originals">The copies as they are.</param>
    /// <param name="Bitmaps">The bitmap conversion.</param>
    /// <param name="Videos">The video conversion.</param>
    private sealed record FilesExtractionPlan(FilesTextureExport? Textures, FilesOriginalExport? Originals,
        FilesBitmapExport? Bitmaps, FilesVideoExport? Videos);
}
