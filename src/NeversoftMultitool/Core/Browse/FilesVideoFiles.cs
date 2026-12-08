// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The video files of Explore &gt; Assets, by the Video view's rules. Every name the Video view looked at has video
///     media (<see cref="NameRule" />): the FFmpeg suffixes (SFD, PSS, BIK, BIK.XEN, PMF, TGR, SMO), VID1 .vid and PS1
///     .str. Whether such a file is a video is then decided from its bytes, as the Video view's scans decided it
///     (<see cref="IsAdmittedAsync" />); the preview and an Extract ask that before they read a file as a video, so a
///     file the Video view did not list is neither played nor converted.
/// </summary>
/// <remarks>
///     The outputs are named by the Video view's planner over the converted files (<see cref="PlanStems" />), each
///     with its name and its path from the opened source. A node's tree path is the path the Video view used: a loose
///     file's path below the opened folder, an entry's path in the archive opened as the source, and a DS cart's movie
///     path after the cart's own path. The planner compares paths with '/' separators and without case, so only the
///     separators differ.
/// </remarks>
internal static class FilesVideoFiles
{
    /// <summary>Claims video media for the names the Video view looked at; it reads no file.</summary>
    /// <param name="fileName">The file name without folders.</param>
    /// <returns>Video for a video name, else None.</returns>
    /// <exception cref="ArgumentNullException">The name is null.</exception>
    internal static BrowseMedia NameRule(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        return FfmpegVideoFormats.HasVideoSuffix(fileName) || OrdinalFileName.HasExtension(fileName, ".vid") ||
               OrdinalFileName.HasExtension(fileName, ".str")
            ? BrowseMedia.Video
            : BrowseMedia.None;
    }

    /// <summary>
    ///     Whether a node is a video file the preview plays and an Extract converts: video media and bytes of its own,
    ///     a loose file or an archive entry. A member, a folder and the root of what was opened are not.
    /// </summary>
    /// <param name="node">Any node.</param>
    /// <returns>True for a video file.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    internal static bool IsVideoFile(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return (node.Media & BrowseMedia.Video) != 0 && node.Kind != BrowseNodeKind.Member &&
               node.Origin is SourceEntryOrigin or ArchiveEntryOrigin;
    }

    /// <summary>
    ///     Whether a video file's bytes pass the Video view's gates: for a loose file those of its folder scan (an
    ///     MPEG program stream for SFD and PSS, Bink for BIK.XEN and TGR, PSMF for PMF, THPS4 PC's soundtrack profile
    ///     for SMO, a whole VID1 census for .vid, no AFS bank for .str; BIK by name), for an archive entry those of its
    ///     archive scan (TGR and SMO by content, the other names by name).
    /// </summary>
    /// <param name="source">The file's bytes; the caller holds the node's lease while this runs.</param>
    /// <param name="token">Stops the read.</param>
    /// <returns>True when the Video view listed such a file. A loose file that cannot be read is not listed.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <remarks>
    ///     Run on a worker. An archive entry whose read cursor could not be closed throws with its retryable owner
    ///     (<see cref="ArchiveVideoAdmission.GetRetirement" />), which must be retired before the lease is released.
    /// </remarks>
    internal static async ValueTask<bool> IsAdmittedAsync(AssetSource source, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        if (source is FileSystemAssetSource { FileSystemPath: { } path })
        {
            try
            {
                return LooseVideoDiscovery.EnumerateVideoFiles([path], token).Any();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // The folder scan stopped at such a file; Files lists it, and it is not read as a video.
                return false;
            }
        }

        return await ArchiveVideoAdmission.IsVideoAsync(source, token).ConfigureAwait(false);
    }

    /// <summary>
    ///     The MP4 stems the Video view's planner gives a set of converted files: a file alone keeps its familiar stem,
    ///     and files of one stem get a suffix from their paths.
    /// </summary>
    /// <param name="files">The converted files, each once.</param>
    /// <returns>One stem per file, in the same order.</returns>
    /// <exception cref="ArgumentNullException">The list is null.</exception>
    internal static IReadOnlyList<string> PlanStems(IReadOnlyList<BrowseNode> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return VideoOutputStemPlanner.Plan(
            [.. files.Select(static file => new VideoOutputStemInput(file.Name, file.Path))]);
    }
}
