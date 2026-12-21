// SPDX-License-Identifier: 0BSD

using System.Diagnostics;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     Checked files that would write one output path and hold the same bytes are one file, written once: an archive
///     may list one entry twice (THPS1's CD.HED names b_hawk01.bmp, b_hawk02.bmp, b_hawk03.bmp and levsel4.bmp twice
///     each, and each pair is byte for byte the same). The Extract keeps the first of them in tree order, before its
///     files are probed and sent to their routes, so the copies, the texture and the bitmap conversion all see one file
///     and the summary counts it once. Files of one output path whose bytes differ all stay, so the Extract's check
///     still stops on them (<see cref="FilesOriginalExport.FirstShared" />) and nothing is silently replaced.
/// </summary>
/// <remarks>
///     <para>
///         The output path compared is the copies' destination, the tree path under the output folder
///         (<see cref="FilesOriginalExport.DestinationOf" />), in full and without case, as Windows names it. Every
///         route names its outputs from that path, and files of one name and the same bytes take the same route, so
///         they would write the same outputs in any route.
///     </para>
///     <para>
///         Only the members of a path two or more files share are read. Their listed sizes are compared first; then
///         each member whose size agrees (or is not listed) is read against the first member, buffer by buffer, and
///         dropped when every byte agrees. A member that cannot be held or read stays, so the check that follows
///         stops on it unless it is the only one left.
///     </para>
/// </remarks>
internal static class FilesIdenticalFiles
{
    private const int CompareBufferSize = 81920;

    /// <summary>The files to write: the later files of one path with the first's bytes are left out.</summary>
    /// <param name="tree">The tree the files belong to.</param>
    /// <param name="files">The captured files, in tree order (<see cref="FilesChecks.CaptureFiles" />).</param>
    /// <param name="outputRoot">The output folder.</param>
    /// <param name="token">Stops the reads.</param>
    /// <param name="sameSelection">Optional equality of explicit conversion selections for otherwise identical files.</param>
    /// <returns>The files in tree order; the list given when no two files share an output path.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <exception cref="AggregateException">A lease taken for the reads did not release.</exception>
    /// <remarks>Use on the thread that reads the tree; the files that are compared are read on a worker.</remarks>
    internal static async Task<IReadOnlyList<BrowseNode>> KeepOneAsync(BrowseTree tree,
        IReadOnlyList<BrowseNode> files, string outputRoot, CancellationToken token,
        Func<BrowseNode, BrowseNode, bool>? sameSelection = null)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(outputRoot);
        var shared = SharedPaths(files, outputRoot);
        if (shared.Count == 0)
        {
            return files;
        }

        // A lease that does not release fails the Extract, which says so.
        await using var leases = new BrowseLeaseSet();
        List<BrowseNode[]> readable = [];
        foreach (var group in shared)
        {
            var held = group.Where(file => leases.Hold(file, tree)).ToArray();
            if (held.Length > 1)
            {
                readable.Add(held);
            }
        }

        var copies = await Task.Run(() => Duplicates(tree, readable, token, sameSelection), token).ConfigureAwait(false);
        return copies.Count == 0 ? files : [.. files.Where(file => !copies.Contains(file))];
    }

    /// <summary>The files of each output path that two or more files share, each group in tree order.</summary>
    /// <param name="files">The captured files, in tree order.</param>
    /// <param name="outputRoot">The output folder.</param>
    /// <returns>The groups; none when every path has one file.</returns>
    private static List<List<BrowseNode>> SharedPaths(IReadOnlyList<BrowseNode> files, string outputRoot)
    {
        Dictionary<string, List<BrowseNode>> byPath = new(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            string path;
            try
            {
                path = FilesOriginalExport.DestinationOf(outputRoot, file);
            }
            catch (InvalidDataException)
            {
                // No valid destination: the file fails when it is written, and is compared with nothing.
                continue;
            }

            if (!byPath.TryGetValue(path, out var group))
            {
                group = [];
                byPath.Add(path, group);
            }

            group.Add(file);
        }

        return [.. byPath.Values.Where(static group => group.Count > 1)];
    }

    /// <summary>The members of each group whose bytes are the same as the group's first member's.</summary>
    /// <param name="tree">The tree the files belong to.</param>
    /// <param name="groups">The groups whose members are held, each in tree order.</param>
    /// <param name="token">Stops the reads.</param>
    /// <param name="sameSelection">Whether two otherwise identical files have the same conversion selection.</param>
    /// <returns>The members to leave out.</returns>
    /// <remarks>Run on a worker while the members' leases are held.</remarks>
    private static HashSet<BrowseNode> Duplicates(BrowseTree tree, List<BrowseNode[]> groups,
        CancellationToken token, Func<BrowseNode, BrowseNode, bool>? sameSelection)
    {
        HashSet<BrowseNode> copies = new(ReferenceEqualityComparer.Instance);
        foreach (var group in groups)
        {
            var first = group[0];
            foreach (var other in group.Skip(1))
            {
                token.ThrowIfCancellationRequested();
                if (sameSelection is not null && !sameSelection(first, other))
                {
                    continue;
                }

                if (first.Size is { } size && other.Size is { } otherSize && size != otherSize)
                {
                    continue;
                }

                if (SameBytes(first, other, tree, token))
                {
                    copies.Add(other);
                }
            }
        }

        return copies;
    }

    /// <summary>Whether two files hold the same bytes, read side by side; a file that cannot be read differs.</summary>
    /// <param name="first">The first file of the path.</param>
    /// <param name="other">A later file of the path.</param>
    /// <param name="tree">The tree the files belong to.</param>
    /// <param name="token">Stops the reads.</param>
    /// <returns>True when both end at the same length with every byte equal.</returns>
    private static bool SameBytes(BrowseNode first, BrowseNode other, BrowseTree tree, CancellationToken token)
    {
        try
        {
            using var left = FilesOriginalExport.OpenRead(first, tree, token);
            using var right = FilesOriginalExport.OpenRead(other, tree, token);
            var leftBuffer = new byte[CompareBufferSize];
            var rightBuffer = new byte[CompareBufferSize];
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var read = left.ReadAtLeast(leftBuffer, leftBuffer.Length, throwOnEndOfStream: false);
                var otherRead = right.ReadAtLeast(rightBuffer, rightBuffer.Length, throwOnEndOfStream: false);
                if (read != otherRead || !leftBuffer.AsSpan(0, read).SequenceEqual(rightBuffer.AsSpan(0, read)))
                {
                    return false;
                }

                if (read < leftBuffer.Length)
                {
                    return true;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                                          or InvalidOperationException or NotSupportedException)
        {
            Trace.TraceWarning("{0} and {1} could not be compared: {2}", first.Path, other.Path, error);
            return false;
        }
    }
}
