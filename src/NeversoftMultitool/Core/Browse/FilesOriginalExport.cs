// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     One planned copy of checked files as they are, BMT's default extraction (AssetExtractionJob.cs:52-79): each
///     file's own bytes are written to "&lt;output&gt;/&lt;tree path&gt;" under its original name. A loose file is read
///     from its folder; an archive entry is read decoded through its archive (every archive family, not only those the
///     format readers borrow), and its tree path names the archive as a folder, so a CD.WAD entry lands at
///     "CD.WAD/x". <see cref="Plan" /> reads the tree; <see cref="CopyAsync" /> reads the files under their leases.
/// </summary>
/// <remarks>
///     <para>
///         Each destination stays under the output folder (<see cref="ArchiveExtractionPath.GetContainedPath" />). An
///         Extract writes checked files of one destination that hold the same bytes once
///         (<see cref="FilesIdenticalFiles" />), then compares every part's outputs before any part writes
///         (<see cref="FirstShared" />), so two checked files of one destination with different bytes stop it; as a
///         second test, a file with a destination an earlier file of this
///         export took fails with "Another checked file already wrote", as BMT refuses it, rather than getting a
///         suffix, and so does a destination the texture conversion wrote after <see cref="NoteDestinations" />. A
///         destination that is the input itself, or the file holding its archive, is refused. An existing file is
///         replaced, as NMT's converters replace their outputs.
///     </para>
///     <para>
///         Writes are staged beside the destination and published only when complete (Shared
///         <see cref="StagedStreamExport" />, Move policy), so a cancelled or failed copy leaves no partial file.
///     </para>
/// </remarks>
internal sealed class FilesOriginalExport
{
    private const int CopyBufferSize = 81920;
    private readonly Lock _gate = new();
    private readonly IReadOnlyList<string> _inputs;

    private readonly Dictionary<string, (bool Exists, DateTime WrittenAt, long Length)> _noted =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _written = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Keeps a captured plan.</summary>
    /// <param name="tree">The tree the files belong to.</param>
    /// <param name="files">The files, in tree order.</param>
    /// <param name="inputs">Each file's physical path, or the path of the file holding its archive.</param>
    /// <param name="outputRoot">The output folder.</param>
    private FilesOriginalExport(BrowseTree tree, IReadOnlyList<BrowseNode> files, IReadOnlyList<string> inputs,
        string outputRoot)
    {
        Tree = tree;
        Files = files;
        _inputs = inputs;
        OutputRoot = outputRoot;
    }

    /// <summary>The tree the files belong to.</summary>
    internal BrowseTree Tree { get; }

    /// <summary>The files, in tree order; one copy each.</summary>
    internal IReadOnlyList<BrowseNode> Files { get; }

    /// <summary>The output folder.</summary>
    internal string OutputRoot { get; }

    /// <summary>
    ///     Captures the files to copy now. A file of a scope the tree no longer holds, or of a source without physical
    ///     files, is left out; so is a node without bytes of its own.
    /// </summary>
    /// <param name="tree">The tree shown.</param>
    /// <param name="files">The files, each once, in tree order.</param>
    /// <param name="outputRoot">The output folder captured now.</param>
    /// <returns>The plan, or null when no file can be read.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <remarks>Use on the thread that reads the tree.</remarks>
    internal static FilesOriginalExport? Plan(BrowseTree tree, IReadOnlyList<BrowseNode> files, string outputRoot)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(outputRoot);
        List<BrowseNode> kept = [];
        List<string> inputs = [];
        foreach (var file in files)
        {
            switch (file.Origin)
            {
                case SourceEntryOrigin loose
                    when BrowseSourceFiles.PhysicalPath(tree.Snapshot.Source, loose) is { } path:
                    kept.Add(file);
                    inputs.Add(path);
                    break;
                case ArchiveEntryOrigin entry when tree.Holds(entry.Scope):
                    kept.Add(file);
                    inputs.Add(entry.FileSystem.ContainerPath);
                    break;
            }
        }

        return kept.Count == 0 ? null : new FilesOriginalExport(tree, kept, inputs, outputRoot);
    }

    /// <summary>
    ///     BMT's rule that two checked files never write one path, applied across the parts of one Extract before any
    ///     part writes: from the texture exporters' planned outputs, the copies' destinations
    ///     (<see cref="Destinations" />) and the videos' MP4 names, the first path two different checked files would
    ///     write, which stops the whole Extract, so no part replaces another part's output. Paths compare in full and
    ///     without case, as Windows names them. The bitmap converter names its outputs on its worker, from the archives
    ///     it walks, and a PSX or texture bank names its textures as it writes them, so neither is among them.
    /// </summary>
    /// <param name="outputs">Each planned output with the file that writes it; one file may plan several.</param>
    /// <returns>The full path, or null when each path has one writer.</returns>
    /// <exception cref="ArgumentNullException">The outputs are null.</exception>
    internal static string? FirstShared(IEnumerable<(BrowseNode File, string Path)> outputs)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        Dictionary<string, BrowseNode> writers = new(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, path) in outputs)
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!writers.TryAdd(full, file) && !ReferenceEquals(writers[full], file))
            {
                return full;
            }
        }

        return null;
    }

    /// <summary>
    ///     Each file's destination, for the Extract's check that no two checked files write one path
    ///     (<see cref="FirstShared" />). A file whose tree path is no valid destination is left out; it fails when it
    ///     is copied.
    /// </summary>
    /// <returns>Each file with its destination, in <see cref="Files" /> order.</returns>
    internal IEnumerable<(BrowseNode File, string Path)> Destinations()
    {
        for (var index = 0; index < Files.Count; index++)
        {
            string destination;
            try
            {
                destination = Destination(index);
            }
            catch (InvalidDataException)
            {
                continue;
            }

            yield return (Files[index], destination);
        }
    }

    /// <summary>
    ///     Notes what each destination holds before the texture conversion writes. A PSX or texture bank names its
    ///     textures only as it writes them, so <see cref="FirstShared" /> cannot compare them; a copy whose destination
    ///     changed since then fails with "Another checked file already wrote" instead of replacing what the conversion
    ///     wrote. A file that was there before is still replaced.
    /// </summary>
    /// <remarks>Call once, before any part of the Extract writes. Any thread.</remarks>
    internal void NoteDestinations()
    {
        foreach (var (_, destination) in Destinations())
        {
            _noted[destination] = Stamp(destination);
        }
    }

    /// <summary>Opens a file node's own bytes: the loose file, or the archive entry decoded.</summary>
    /// <param name="node">A loose file or an archive entry.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <param name="token">Cancels opening.</param>
    /// <returns>A read-only stream the caller disposes.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The node has no bytes of its own, or its scope is gone.</exception>
    /// <remarks>Hold the node's lease until the stream is disposed. Any thread.</remarks>
    internal static Stream OpenRead(BrowseNode node, BrowseTree tree, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(tree);
        switch (node.Origin)
        {
            case SourceEntryOrigin loose when BrowseSourceFiles.PhysicalPath(tree.Snapshot.Source, loose) is { } path:
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
            case ArchiveEntryOrigin entry when tree.Holds(entry.Scope):
                return entry.FileSystem.OpenRead(entry.Entry, token);
            default:
                throw new InvalidOperationException(node.Path + " has no bytes of its own that can still be read.");
        }
    }

    /// <summary>Copies one file to its destination, replacing an existing file.</summary>
    /// <param name="index">The file's index in <see cref="Files" />.</param>
    /// <param name="token">Stops the copy before it is published; nothing partial is left.</param>
    /// <returns>Completion after the file is published.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The index is outside <see cref="Files" />.</exception>
    /// <exception cref="InvalidDataException">The tree path leaves the output folder or is no valid name.</exception>
    /// <exception cref="IOException">
    ///     The destination is the input itself, another file of this export or the texture conversion already wrote
    ///     it, or the copy failed.
    /// </exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <remarks>Run on a worker while the file's lease is held.</remarks>
    internal async Task CopyAsync(int index, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Files.Count);
        token.ThrowIfCancellationRequested();
        var file = Files[index];
        var destination = Destination(index);
        if (string.Equals(Path.GetFullPath(_inputs[index]), destination, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(destination + " is the checked file itself; choose another output folder.");
        }

        lock (_gate)
        {
            if (!_written.Add(destination))
            {
                throw new IOException("Another checked file already wrote " + destination);
            }
        }

        if (_noted.TryGetValue(destination, out var noted) && noted != Stamp(destination))
        {
            throw new IOException("Another checked file already wrote " + destination);
        }

        await StagedStreamExport.WriteGeneratedAsync(destination, async (output, writeToken) =>
        {
            await using var input = OpenRead(file, Tree, writeToken);
            await input.CopyToAsync(output, CopyBufferSize, writeToken).ConfigureAwait(false);
        }, StagedStreamPublicationPolicy.Move, overwrite: true, cancellationToken: token).ConfigureAwait(false);
    }

    /// <summary>
    ///     Where a checked file is copied: its tree path under the output folder, the path every route names its
    ///     outputs from (<see cref="FilesIdenticalFiles" />).
    /// </summary>
    /// <param name="outputRoot">The output folder.</param>
    /// <param name="file">The file.</param>
    /// <returns>The full destination path.</returns>
    /// <exception cref="InvalidDataException">The tree path leaves the output folder or is no valid name.</exception>
    internal static string DestinationOf(string outputRoot, BrowseNode file) =>
        ArchiveExtractionPath.GetContainedPath(outputRoot, file.Path, "Checked file");

    /// <summary>Where a file is copied: its tree path under the output folder.</summary>
    /// <param name="index">The file's index in <see cref="Files" />.</param>
    /// <returns>The full destination path.</returns>
    /// <exception cref="InvalidDataException">The tree path leaves the output folder or is no valid name.</exception>
    private string Destination(int index) => DestinationOf(OutputRoot, Files[index]);

    /// <summary>What a destination holds now, to tell whether a part wrote it since it was noted.</summary>
    /// <param name="destination">A full destination path.</param>
    /// <returns>Whether a file is there, with its last write time and length.</returns>
    private static (bool Exists, DateTime WrittenAt, long Length) Stamp(string destination)
    {
        var file = new FileInfo(destination);
        return file.Exists ? (true, file.LastWriteTimeUtc, file.Length) : (false, default, 0);
    }
}
