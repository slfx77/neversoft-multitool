// SPDX-License-Identifier: 0BSD

using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool;

/// <summary>
///     The Models row (<see cref="MeshFileEntry" />) of each model or level file node of the shown tree, so the 3D
///     preview and the isometric tile of one file read the same row, made by the Models view's own scanner. A row
///     borrows the completed lifetime the Models view's native preview checks: the entered archive's scope for an
///     archive entry, and for loose files one lifetime per tree that <see cref="ReleaseAsync" /> retires.
/// </summary>
/// <remarks>
///     <see cref="Prepare" /> and <see cref="ReleaseAsync" /> run on the UI thread; <see cref="FilesModelRow.Scan" />
///     runs on a worker. A row lives as long as its node; nothing is written to disk.
/// </remarks>
internal sealed class FilesModelRows
{
    private readonly ConditionalWeakTable<BrowseNode, FilesModelRow> _rows = new();
    private ExploreSourceLifetime? _loose;
    private BrowseTree? _looseTree;

    /// <summary>The row of a model or level file node, made on first use; nothing is read yet.</summary>
    /// <param name="node">A file node with model or level media.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <returns>
    ///     The row, or null for a node without model or level media, a member, an entry of an archive family the
    ///     format readers cannot borrow, or a source that is closing.
    /// </returns>
    /// <exception cref="ArgumentNullException">The node or tree is null.</exception>
    internal FilesModelRow? Prepare(BrowseNode node, BrowseTree tree)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(tree);
        if (_rows.TryGetValue(node, out var known))
        {
            return known;
        }

        if (node.IsFolder || (node.Media & FilesThumbnailLanes.Models) == 0)
        {
            return null;
        }

        try
        {
            if (BrowseAssetSources.Create(node, tree) is not { } source || LifetimeOf(node, tree) is not { } lifetime)
            {
                return null;
            }

            return _rows.GetValue(node, _ => new FilesModelRow(source, lifetime));
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException
                                          or InvalidOperationException)
        {
            // The source is closing or was replaced; its files are not read any more.
            return null;
        }
    }

    /// <summary>The row a node already has, without making one; safe on any thread.</summary>
    /// <param name="node">Any node.</param>
    /// <returns>The row, or null.</returns>
    internal FilesModelRow? Find(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return _rows.TryGetValue(node, out var row) ? row : null;
    }

    /// <summary>
    ///     Retires the loose files' lifetime of the shown tree after the preview and the tiles stopped reading it; a
    ///     lease still held completes the retirement when it is released.
    /// </summary>
    /// <returns>Completion of the retirement.</returns>
    internal ValueTask ReleaseAsync()
    {
        var loose = _loose;
        _loose = null;
        _looseTree = null;
        return loose?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    /// <summary>The completed lifetime whose snapshot is the tree's, as the Models view's native preview requires.</summary>
    /// <param name="node">A file node.</param>
    /// <param name="tree">Its tree.</param>
    /// <returns>The lifetime, or null for a node whose scope the tree no longer owns.</returns>
    private ExploreSourceLifetime? LifetimeOf(BrowseNode node, BrowseTree tree) => node.Origin switch
    {
        ArchiveEntryOrigin entry when tree.Holds(entry.Scope) => entry.Scope.Lifetime,
        SourceEntryOrigin => LooseLifetime(tree),
        _ => null
    };

    /// <summary>The loose files' lifetime of a tree: made and completed at first use, as each tab's scan makes one.</summary>
    /// <param name="tree">The shown tree.</param>
    /// <returns>The completed lifetime.</returns>
    /// <exception cref="InvalidOperationException">The previous tree's lifetime was not released, or the source was replaced.</exception>
    /// <exception cref="OperationCanceledException">The source is closing.</exception>
    private ExploreSourceLifetime LooseLifetime(BrowseTree tree)
    {
        if (_loose is { } known)
        {
            return ReferenceEquals(_looseTree, tree)
                ? known
                : throw new InvalidOperationException("The previous source's model rows were not released.");
        }

        tree.Snapshot.CancellationToken.ThrowIfCancellationRequested();
        var lifetime = new ExploreSourceLifetime(tree.Snapshot);
        try
        {
            lifetime.CompleteScan();
        }
        catch
        {
            // Nothing was opened on it: its retirement only returns the source lease.
            _ = lifetime.DisposeAsync().AsTask();
            throw;
        }

        _loose = lifetime;
        _looseTree = tree;
        return lifetime;
    }
}

/// <summary>
///     One file's Models row: its bytes, the lifetime the row borrows, and the row once the Models scanner made it. A
///     file the scanner does not admit, that only has select artwork, or a PSX without meshes is declined and keeps no
///     row.
/// </summary>
/// <remarks>Safe on any thread. Two workers may scan at once; the first row published is the one every caller gets.</remarks>
internal sealed class FilesModelRow
{
    private MeshFileEntry? _entry;
    private volatile bool _declined;

    /// <summary>Describes a file; nothing is read until <see cref="Scan" />.</summary>
    /// <param name="source">The file's bytes.</param>
    /// <param name="lifetime">The completed lifetime the row borrows.</param>
    internal FilesModelRow(AssetSource source, ExploreSourceLifetime lifetime)
    {
        Source = source;
        Lifetime = lifetime;
    }

    /// <summary>The file's bytes.</summary>
    internal AssetSource Source { get; }

    /// <summary>The completed lifetime the row borrows; its owner retires it.</summary>
    internal ExploreSourceLifetime Lifetime { get; }

    /// <summary>Whether the scanner declined the file, so the 3D preview and the model tile do not show it.</summary>
    internal bool Declined => _declined;

    /// <summary>Whether the PS2 worldzone renderer drew this file, set by the preview after it published.</summary>
    internal bool WorldzoneRoute { get; set; }

    /// <summary>The row, scanned once with the Models view's scanner (a worker's call).</summary>
    /// <param name="token">Cancels the scan; a canceled scan publishes nothing.</param>
    /// <returns>The row, or null when the scanner declines the file.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <remarks>
    ///     A scanner failure other than cancellation declines the file and is rethrown for the caller to report. A
    ///     companion reader the failed scan left open is retired first, before the caller releases the file's lease,
    ///     as the Models view retires it before its source.
    /// </remarks>
    internal MeshFileEntry? Scan(CancellationToken token)
    {
        if (Volatile.Read(ref _entry) is { } known)
        {
            return known;
        }

        if (_declined)
        {
            return null;
        }

        MeshFileEntry? scanned;
        try
        {
            scanned = MeshConverterTabFileScanner.ScanFile(Source, token);
        }
        catch (Exception error)
        {
            _declined |= error is not OperationCanceledException;
            RetireCompanions(error);
            throw;
        }

        // Select artwork and the J2ME rider strip belong to the Models view's synthetic rows (review B9). A PSX without
        // meshes is a texture bank: Files shows its first texture, as it did before the 3D preview existed.
        if (scanned is null || scanned.IsArtworkOnlySkater || scanned is { IsPsx: true, MeshCount: 0 })
        {
            _declined = true;
            return null;
        }

        scanned.SourceLifetime = Lifetime;
        return Interlocked.CompareExchange(ref _entry, scanned, null) ?? scanned;
    }

    /// <summary>Retires a companion texture reader a failed scan left open; the scan runs on a worker, so it waits here.</summary>
    /// <param name="error">The scan's failure.</param>
    /// <exception cref="AggregateException">The reader did not retire; the scan's failure is kept with its own.</exception>
    private static void RetireCompanions(Exception error)
    {
        if (DdxCompanionTextureCache.GetRetirement(error) is not { } pending)
        {
            return;
        }

        try
        {
            pending.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception cleanup)
        {
            throw new AggregateException(error, cleanup);
        }
    }
}
