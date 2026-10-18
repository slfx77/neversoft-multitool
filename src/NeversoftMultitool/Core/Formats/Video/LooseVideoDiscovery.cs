using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Owns the existing loose-video discovery policy independently of native presentation.</summary>
/// <remarks>Archive admission has its own policy and is not substituted for these filesystem gates.</remarks>
internal static class LooseVideoDiscovery
{
    /// <summary>Discovers the original loose-video set without requesting cancellation.</summary>
    /// <param name="inputDir">The existing recursive filesystem root.</param>
    /// <returns>Accepted paths deduplicated and ordered by their original relative paths.</returns>
    /// <exception cref="IOException">Filesystem enumeration fails.</exception>
    /// <exception cref="UnauthorizedAccessException">The selected tree cannot be enumerated.</exception>
    public static IEnumerable<string> FindVideoFiles(string inputDir)
        => FindVideoFiles(inputDir, CancellationToken.None);

    /// <summary>Discovers loose videos while observing the existing source owner's cancellation.</summary>
    /// <param name="inputDir">The original recursive filesystem root, without additional depth or count limits.</param>
    /// <param name="cancellationToken">Cancels before and after filesystem steps and video probes.</param>
    /// <returns>The original admitted, case-insensitively deduplicated and relative-path-ordered set.</returns>
    /// <remarks>Cancellation cannot interrupt a blocked filesystem call or the final in-memory ordering.</remarks>
    /// <exception cref="OperationCanceledException">The source owner cancels discovery.</exception>
    /// <exception cref="IOException">Filesystem enumeration fails.</exception>
    /// <exception cref="UnauthorizedAccessException">The selected tree cannot be enumerated.</exception>
    public static IEnumerable<string> FindVideoFiles(string inputDir, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var files = Directory.EnumerateFiles(inputDir, "*", SearchOption.AllDirectories);
        return FindVideoFiles(inputDir, files, cancellationToken);
    }

    /// <summary>Applies the production loose-file gates, deduplication and ordering to a borrowed candidate sequence.</summary>
    /// <param name="inputDir">The original root used only to order accepted relative paths.</param>
    /// <param name="files">Original candidate paths; only the acquired enumerator is disposed.</param>
    /// <param name="cancellationToken">Cancels candidate advancement and existing content probes.</param>
    /// <returns>The same accepted, deduplicated and ordered sequence as filesystem discovery.</returns>
    /// <exception cref="ArgumentNullException">The candidate sequence is null.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels discovery.</exception>
    internal static IEnumerable<string> FindVideoFiles(string inputDir, IEnumerable<string> files,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(files);
        return EnumerateVideoFiles(files, cancellationToken)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => Path.GetRelativePath(inputDir, path), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Applies the original loose-file gates and retires enumeration when the source is canceled.</summary>
    /// <param name="files">The lazy recursive filesystem enumeration owned by this iterator.</param>
    /// <param name="cancellationToken">Cancels directory advancement, bounded header checks and VID1 indexing.</param>
    /// <returns>Accepted original paths before the existing deduplication and ordering.</returns>
    /// <exception cref="OperationCanceledException">The source owner cancels discovery.</exception>
    /// <exception cref="IOException">The filesystem enumerator cannot advance.</exception>
    /// <exception cref="UnauthorizedAccessException">A directory cannot be enumerated.</exception>
    internal static IEnumerable<string> EnumerateVideoFiles(IEnumerable<string> files,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var enumerator = files.GetEnumerator();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hasNext = enumerator.MoveNext();
            cancellationToken.ThrowIfCancellationRequested();
            if (!hasNext)
            {
                yield break;
            }

            var path = enumerator.Current;
            var admitted = (OrdinalFileName.HasExtension(path, ".sfd") && IsMpegPsVideoFile(path))
                           || (OrdinalFileName.HasExtension(path, ".pss") && IsMpegPsVideoFile(path))
                           || OrdinalFileName.HasExtension(path, ".bik")
                           || OrdinalFileName.HasSuffix(Path.GetFileName(path), ".bik.xen")
                           && FfmpegVideoFormats.IsBink(path)
                           || OrdinalFileName.HasSuffix(Path.GetFileName(path), ".pmf")
                           && FfmpegVideoFormats.IsPsmf(path)
                           || OrdinalFileName.HasExtension(path, ".tgr")
                           && FfmpegVideoFormats.IsBink(path)
                           || OrdinalFileName.HasExtension(path, ".smo")
                           && FfmpegVideoFormats.IsThps4PcSmo(path)
                           || (OrdinalFileName.HasExtension(path, ".vid")
                               && Vid1VideoConverter.Probe(path, cancellationToken) is not null)
                           || (OrdinalFileName.HasExtension(path, ".str") && IsStrVideoFile(path));
            cancellationToken.ThrowIfCancellationRequested();
            if (admitted)
            {
                yield return path;
            }
        }
    }

    /// <summary>Preserves the loose STR prefix gate, including rejection of unrelated AFS banks.</summary>
    /// <param name="path">The original file probed through the bounded header reader.</param>
    /// <returns>True for an existing sixteen-byte prefix that does not begin with AFS followed by zero.</returns>
    internal static bool IsStrVideoFile(string path)
    {
        if (!BinaryProbeReader.TryReadHeader(path, 16, out var header, out var bytesRead) || bytesRead < 16)
        {
            return false;
        }

        return !(header[0] == 'A' && header[1] == 'F' && header[2] == 'S' && header[3] == 0);
    }

    /// <summary>Preserves complete VID1 admission for callers without cancellation.</summary>
    /// <param name="path">The original physical file whose name supplies variant identity.</param>
    /// <returns>Whether the existing complete video census is valid.</returns>
    internal static bool IsVidVideoFile(string path) => Vid1VideoConverter.Probe(path) is not null;

    /// <summary>Preserves the bounded MPEG-PS gate used by loose SFD and PSS discovery.</summary>
    /// <param name="path">The original file whose prefix is inspected.</param>
    /// <returns>Whether a complete supported MPEG pack header begins the file.</returns>
    internal static bool IsMpegPsVideoFile(string path) => MpegProgramStreamProbe.HasPackHeader(path);
}
