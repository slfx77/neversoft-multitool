// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Rle;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     One planned Files bitmap conversion: the tree, the files whose leases it holds while it runs, each file's row
///     with the width typed for it when Extract was pressed, and what the worker needs to name the outputs as the
///     Bitmaps view did (<see cref="FilesBitmapFiles" />). <see cref="Capture" /> reads the tree;
///     <see cref="CreateRequests" /> reads the files and the archives, under the files' leases.
/// </summary>
internal sealed class FilesBitmapExport
{
    private readonly IReadOnlyList<object> _keys;
    private readonly IReadOnlyList<string> _looseNames;
    private readonly string _outputDirectory;
    private readonly string? _root;
    private readonly IReadOnlyList<FilesBitmapRow> _rows;
    private readonly IReadOnlyList<(ArchiveScope Scope, string? OuterFolder)> _scopes;
    private readonly IReadOnlyList<int?> _typedWidths;

    /// <summary>Keeps a captured plan.</summary>
    /// <param name="tree">The tree the files belong to.</param>
    /// <param name="files">The files, in request order.</param>
    /// <param name="rows">Each file's row.</param>
    /// <param name="typedWidths">Each file's typed width at capture, or null for its detected width.</param>
    /// <param name="keys">Each file's key in the name set.</param>
    /// <param name="looseNames">The loose bitmap files of the source.</param>
    /// <param name="scopes">The entered root archives that hold exported entries, each once.</param>
    /// <param name="root">The folder outputs are named from, or null.</param>
    /// <param name="outputDirectory">The output folder.</param>
    private FilesBitmapExport(BrowseTree tree, IReadOnlyList<BrowseNode> files, IReadOnlyList<FilesBitmapRow> rows,
        IReadOnlyList<int?> typedWidths, IReadOnlyList<object> keys, IReadOnlyList<string> looseNames,
        IReadOnlyList<(ArchiveScope Scope, string? OuterFolder)> scopes, string? root, string outputDirectory)
    {
        Tree = tree;
        Files = files;
        _rows = rows;
        _typedWidths = typedWidths;
        _keys = keys;
        _looseNames = looseNames;
        _scopes = scopes;
        _root = root;
        _outputDirectory = outputDirectory;
    }

    /// <summary>The tree the files belong to.</summary>
    internal BrowseTree Tree { get; }

    /// <summary>The files, in request order; one request each.</summary>
    internal IReadOnlyList<BrowseNode> Files { get; }

    /// <summary>
    ///     Captures what a conversion of the checked bitmap files needs from the tree now, with the width typed for
    ///     each file now, as the Bitmaps view captured its rows' widths when Convert was pressed; a width typed while
    ///     the export runs applies to the next one. A file of an archive family the bitmap decoder cannot borrow, or of
    ///     a scope the tree no longer holds, is left out.
    /// </summary>
    /// <param name="rows">The bitmap rows shared with the preview and the tiles; they carry each width.</param>
    /// <param name="tree">The tree shown.</param>
    /// <param name="files">The checked bitmap files (<see cref="FilesChecks.CaptureBitmapFiles" />).</param>
    /// <param name="outputDirectory">The output folder captured now.</param>
    /// <returns>The plan, or null when no file can be read.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <remarks>Use on the thread that reads the tree.</remarks>
    internal static FilesBitmapExport? Capture(FilesBitmapRows rows, BrowseTree tree, IReadOnlyList<BrowseNode> files,
        string outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(outputDirectory);
        List<BrowseNode> read = [];
        List<FilesBitmapRow> captured = [];
        List<int?> typedWidths = [];
        List<object> keys = [];
        List<(ArchiveScope Scope, string? OuterFolder)> scopes = [];
        HashSet<ArchiveScope> seen = new(ReferenceEqualityComparer.Instance);
        foreach (var file in files)
        {
            if (rows.Get(file, tree) is not { } row)
            {
                continue;
            }

            switch (file.Origin)
            {
                case SourceEntryOrigin loose
                    when BrowseSourceFiles.PhysicalPath(tree.Snapshot.Source, loose) is { } path:
                    keys.Add(path);
                    break;
                case ArchiveEntryOrigin entry:
                    keys.Add(entry.Entry);
                    if (seen.Add(entry.Scope))
                    {
                        scopes.Add((entry.Scope, FilesBitmapFiles.OuterArchiveFolder(file, tree)));
                    }

                    break;
                default:
                    continue;
            }

            read.Add(file);
            captured.Add(row);
            typedWidths.Add(row.WidthOverride);
        }

        return read.Count == 0
            ? null
            : new FilesBitmapExport(tree, read, captured, typedWidths, keys, FilesBitmapFiles.LooseNames(tree),
                scopes, FilesBitmapFiles.PlanningRoot(tree.Snapshot.Source), outputDirectory);
    }

    /// <summary>
    ///     Names each output and reads each width, then makes one request per file: its bytes, its width (the one
    ///     typed when it was captured, else the detected one; none for a format that records its own) and its output.
    /// </summary>
    /// <param name="token">Stops the walk and the width probes.</param>
    /// <returns>The requests, in <see cref="Files" /> order.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <remarks>Run on a worker while the files' leases are held: the archive walk and width probes read them.</remarks>
    internal IReadOnlyList<BitmapConversionRequest> CreateRequests(CancellationToken token)
    {
        List<FilesBitmapName> names =
            [.. _looseNames.Select(static path => new FilesBitmapName(path, path, string.Empty))];
        foreach (var (scope, outerFolder) in _scopes)
        {
            FilesBitmapFiles.AddArchiveNames(scope, outerFolder, names, token);
        }

        // Every exported file is in the set already; one that is not (a name the walks did not reach) still gets a
        // name, as the source it reads names itself.
        HashSet<object> named = [.. names.Select(static name => name.Key)];
        for (var index = 0; index < _keys.Count; index++)
        {
            if (named.Add(_keys[index]))
            {
                names.Add(new FilesBitmapName(_keys[index], _rows[index].Source.DisplayName, string.Empty));
            }
        }

        var outputs = FilesBitmapFiles.PlanOutputs(names, _root);
        List<BitmapConversionRequest> requests = new(_rows.Count);
        for (var index = 0; index < _rows.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var row = _rows[index];
            // A format that records its own dimensions ignores the width, so it is not probed.
            int? width = row.HasSelfDescribedDimensions ? null : (_typedWidths[index] ?? row.DetectedWidth(token));
            requests.Add(new BitmapConversionRequest(row.Source, width,
                Path.Combine(_outputDirectory, outputs[_keys[index]])));
        }

        return requests;
    }
}
