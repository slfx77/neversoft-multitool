// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.WinUI.Images;

namespace NeversoftMultitool;

/// <summary>
///     The model lane of the Files tiles: the isometric pictures the Models view's gallery makes, by its own producer
///     (<see cref="MeshBrowserThumbnailProducer" />), for model and level files, including a PSX, whose members keep
///     their texture tiles. A PSX the scanner declines (it holds only textures) or cannot read gets no picture here,
///     so the picture lane draws its first texture, as its preview shows. The lane has its own loader, so slow
///     captures never hold up the picture lane.
/// </summary>
/// <remarks>
///     <see cref="Prepare" /> runs on the UI thread, <see cref="Produce" /> on the lane's worker. The loader keeps
///     current pictures in memory, and the producer can reuse model renders from the application cache. The lane's
///     loader disposes the producer before Files releases the leases of the nodes it read.
/// </remarks>
internal sealed class FilesModelProducer : IFilesThumbnailProducer
{
    private readonly MeshBrowserThumbnailProducer _producer;
    private readonly FilesModelRows _rows;
    private readonly BrowseTree _tree;

    /// <summary>Draws the model tiles of one tree.</summary>
    /// <param name="tree">The tree shown.</param>
    /// <param name="rows">The Models rows shared with the 3D preview.</param>
    /// <param name="cache">The window's bounded model thumbnail cache, when configured.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal FilesModelProducer(BrowseTree tree, FilesModelRows rows, ApplicationThumbnailCache? cache)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(rows);
        _tree = tree;
        _rows = rows;
        _producer = new MeshBrowserThumbnailProducer(cache);
    }

    /// <summary>Makes the node's row from the tree, so the worker reads no tree state.</summary>
    /// <param name="node">The tile's node.</param>
    /// <returns>False when the node has no row or the scanner declined it; the next lane is asked.</returns>
    public bool Prepare(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return _rows.Prepare(node, _tree) is { Declined: false };
    }

    /// <summary>Scans the file once, then captures its isometric picture as the Models gallery does.</summary>
    /// <param name="node">A prepared node.</param>
    /// <param name="cellPixels">The tile's edge in device pixels.</param>
    /// <param name="token">Cancels the scan and the capture.</param>
    /// <returns>
    ///     The picture, a result with the reason when it cannot be drawn, or null when the file is no model or is a
    ///     texture file the scanner cannot read (the picture lane then draws it).
    /// </returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    public ThumbnailContent? Produce(BrowseNode node, int cellPixels, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (_rows.Find(node) is not { } row)
        {
            return null;
        }

        MeshFileEntry? entry;
        try
        {
            entry = row.Scan(token);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return (node.Media & FilesThumbnailLanes.Pictures) != 0
                ? null
                : new ThumbnailContent(null, [DocumentText.Resource("Models.Thumbnail.Failed", error.Message)]);
        }

        return entry is null ? null : _producer.ProduceGallery(entry, cellPixels, token);
    }

    /// <summary>Drains the captures and retires what they retained, before the leases are released.</summary>
    /// <returns>Completion after every capture input retired.</returns>
    public ValueTask DisposeAsync() => _producer.DisposeAsync();
}
