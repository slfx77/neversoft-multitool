// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     One planned Files video conversion: the tree, the checked video files whose leases it holds while it runs, each
///     file's bytes and the output folder. <see cref="Capture" /> reads the tree; <see cref="CreateRequestsAsync" />
///     reads the files under their leases, keeps the ones the Video view's scans listed
///     (<see cref="FilesVideoFiles.IsAdmittedAsync" />) and names their outputs as the Video view named its checked
///     rows (<see cref="FilesVideoFiles.PlanStems" />).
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
    /// <param name="files">The checked video files (<see cref="FilesChecks.CaptureVideoFiles" />).</param>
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

        var stems = FilesVideoFiles.PlanStems(kept);
        List<VideoConversionRequest> requests = new(kept.Count);
        for (var index = 0; index < kept.Count; index++)
        {
            requests.Add(new VideoConversionRequest(sources[index], kept[index].Name, kept[index].Path,
                _outputDirectory, stems[index]));
        }

        return requests;
    }
}
