// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     One planned Files video conversion: the tree, the checked video files whose leases it holds while it runs, each
///     file's bytes and the output folder. <see cref="Capture" /> reads the tree; <see cref="AdmitAsync" /> keeps the
///     files the Video view's scans listed (<see cref="FilesVideoFiles.IsAdmittedAsync" />) while the Extract plans,
///     under leases of its own, so a file they refuse is written as it is instead; <see cref="CreateRequestsAsync" />
///     asks the gates again under the files' leases and names the outputs as the Video view named its checked rows
///     (<see cref="FilesVideoFiles.PlanStems" />).
/// </summary>
internal sealed class FilesVideoExport
{
    private readonly string _outputDirectory;
    private readonly IReadOnlyList<AssetSource> _sources;

    /// <summary>Keeps a captured plan.</summary>
    /// <param name="tree">The tree the files belong to.</param>
    /// <param name="files">The files, in tree order.</param>
    /// <param name="sources">Each file's bytes.</param>
    /// <param name="outputDirectory">The output folder.</param>
    private FilesVideoExport(BrowseTree tree, IReadOnlyList<BrowseNode> files, IReadOnlyList<AssetSource> sources,
        string outputDirectory)
    {
        Tree = tree;
        Files = files;
        _sources = sources;
        _outputDirectory = outputDirectory;
    }

    /// <summary>The tree the files belong to.</summary>
    internal BrowseTree Tree { get; }

    /// <summary>The captured files, in tree order; those the gates admit get one request each.</summary>
    internal IReadOnlyList<BrowseNode> Files { get; }

    /// <summary>
    ///     Captures what a conversion of the checked video files needs from the tree now. A file of an archive family
    ///     the converters cannot borrow, or of a scope the tree no longer holds, is left out.
    /// </summary>
    /// <param name="tree">The tree shown.</param>
    /// <param name="files">The checked video files (<see cref="FilesExtractionRules.Split" />).</param>
    /// <param name="outputDirectory">The output folder captured now.</param>
    /// <returns>The plan, or null when no file can be read.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <remarks>Use on the thread that reads the tree.</remarks>
    internal static FilesVideoExport? Capture(BrowseTree tree, IReadOnlyList<BrowseNode> files, string outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(outputDirectory);
        List<BrowseNode> read = [];
        List<AssetSource> sources = [];
        foreach (var file in files)
        {
            AssetSource? source;
            try
            {
                source = BrowseAssetSources.Create(file, tree);
            }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException
                                              or InvalidOperationException)
            {
                // The source is closing; nothing of it is converted.
                return null;
            }

            if (source is not null)
            {
                read.Add(file);
                sources.Add(source);
            }
        }

        return read.Count == 0 ? null : new FilesVideoExport(tree, read, sources, outputDirectory);
    }

    /// <summary>
    ///     Keeps the captured files the Video view's gates admit, asked while the Extract plans, before any part
    ///     writes: the Extract copies a file they refuse, and the conversion asks them again as a second test. The
    ///     files are read on a worker under leases held here and released when the reads end. An archive entry whose
    ///     read cursor did not close retires before the leases, as the preview retires it before its lease; a release
    ///     that fails is kept by <paramref name="retained" />, whose owner tries it again.
    /// </summary>
    /// <param name="videos">The captured videos (<see cref="Capture" />), or null.</param>
    /// <param name="retained">Keeps a release that failed.</param>
    /// <param name="token">Stops the reads.</param>
    /// <returns>
    ///     The plan when the gates admit every file, a plan of the files they admit, or null when they admit none or a
    ///     file's scope is gone.
    /// </returns>
    /// <exception cref="ArgumentNullException">The retained owner is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <remarks>Use on the thread that reads the tree.</remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The leases, behind a retiring cursor's owner, are released through the retained owner.")]
    internal static async Task<FilesVideoExport?> AdmitAsync(FilesVideoExport? videos, RetainedAsyncDisposal retained,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(retained);
        if (videos is null)
        {
            return null;
        }

        var leases = new BrowseLeaseSet();
        IAsyncDisposable release = leases;
        try
        {
            return videos.Files.All(file => leases.Hold(file, videos.Tree))
                ? await Task.Run(() => videos.AdmittedPlanAsync(token), token).ConfigureAwait(false)
                : null;
        }
        catch (Exception error) when (ArchiveVideoAdmission.GetRetirement(error) is { } cursor)
        {
            // The entry's read cursor did not close: it retires before the leases are released.
            release = new MediaInputOwner(cursor, leases);
            throw;
        }
        finally
        {
            await retained.Own(release)!.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     The MP4 each file is converted to, as <see cref="CreateRequestsAsync" /> names it when the gates admit every
    ///     file, for the Extract's check that no two checked files write one path
    ///     (<see cref="FilesOriginalExport.FirstShared" />).
    /// </summary>
    /// <returns>Each file with its output path, in <see cref="Files" /> order.</returns>
    internal IEnumerable<(BrowseNode File, string Path)> Outputs()
    {
        var stems = FilesVideoFiles.PlanStems(Files);
        return Files.Select((file, index) => (file, Path.Combine(_outputDirectory, stems[index] + ".mp4")));
    }

    /// <summary>
    ///     Reads each captured file's first bytes, keeps the ones the Video view's scans listed, and makes one request
    ///     per kept file, in tree order, with the stem the Video view's planner gives it among the kept files. A file
    ///     the gates refuse is left out without a request, as the Video view never listed it.
    /// </summary>
    /// <param name="token">Stops the reads.</param>
    /// <returns>The requests; without progress, which the caller adds.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <remarks>Run on a worker, under the files' leases. A gate's cleanup failure is thrown with its owner.</remarks>
    internal async Task<IReadOnlyList<VideoConversionRequest>> CreateRequestsAsync(CancellationToken token)
    {
        var (kept, sources) = await KeepAdmittedAsync(token).ConfigureAwait(false);
        var stems = FilesVideoFiles.PlanStems(kept);
        List<VideoConversionRequest> requests = new(kept.Count);
        for (var index = 0; index < kept.Count; index++)
        {
            requests.Add(new VideoConversionRequest(sources[index], kept[index].Name, kept[index].Path,
                _outputDirectory, stems[index]));
        }

        return requests;
    }

    /// <summary>Keeps the captured files the gates admit (<see cref="AdmitAsync" />).</summary>
    /// <param name="token">Stops the reads.</param>
    /// <returns>This plan when the gates admit every file, a plan of the files they admit, or null for none.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <remarks>Run on a worker, under the files' leases. A gate's cleanup failure is thrown with its owner.</remarks>
    private async Task<FilesVideoExport?> AdmittedPlanAsync(CancellationToken token)
    {
        var (kept, sources) = await KeepAdmittedAsync(token).ConfigureAwait(false);
        return kept.Count == 0 ? null
            : kept.Count == Files.Count ? this
            : new FilesVideoExport(Tree, kept, sources, _outputDirectory);
    }

    /// <summary>Reads each captured file's first bytes and keeps the files the Video view's scans listed.</summary>
    /// <param name="token">Stops the reads.</param>
    /// <returns>The kept files and their bytes.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    private async Task<(List<BrowseNode> Files, List<AssetSource> Sources)> KeepAdmittedAsync(CancellationToken token)
    {
        List<BrowseNode> kept = [];
        List<AssetSource> sources = [];
        for (var index = 0; index < Files.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            if (await FilesVideoFiles.IsAdmittedAsync(_sources[index], token).ConfigureAwait(false))
            {
                kept.Add(Files[index]);
                sources.Add(_sources[index]);
            }
            else
            {
                System.Diagnostics.Trace.TraceInformation("Not a video the Video view listed: {0}", Files[index].Path);
            }
        }

        return (kept, sources);
    }
}
