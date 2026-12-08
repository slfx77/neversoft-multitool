// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.WinUI.Images;

namespace NeversoftMultitool;

/// <summary>
///     Draws the tile pictures of one lane of <see cref="FilesThumbnails" /> for one tree: the pictures of textures
///     and bitmaps (<see cref="FilesPictureProducer" />, step 5), the isometric pictures of models (step 7), posters
///     and cover art (steps 8 and 9). The lane's loader owns the producer and disposes it after its workers drained
///     and before the leases of the nodes are released.
/// </summary>
internal interface IFilesThumbnailProducer : IAsyncDisposable
{
    /// <summary>
    ///     Called on the UI thread when a tile asks for its picture, before the request is queued and after Files
    ///     took a lease for the node: capture here what <see cref="Produce" /> needs from the tree, such as the
    ///     node's source and row.
    /// </summary>
    /// <param name="node">The tile's node.</param>
    /// <returns>
    ///     False when no picture can be made: nothing is queued here, and the next lane with one of the node's media
    ///     is asked, else the tile keeps its glyph.
    /// </returns>
    bool Prepare(BrowseNode node);

    /// <summary>Makes one picture on the lane's worker; calls are serialized per lane.</summary>
    /// <param name="node">A node <see cref="Prepare" /> accepted.</param>
    /// <param name="cellPixels">The tile's edge in device pixels; the picture fits inside it.</param>
    /// <param name="token">Canceled when the tile no longer needs the picture or the source closes.</param>
    /// <returns>
    ///     The picture, a result with a message when the file cannot be drawn, or null for no picture: the next lane
    ///     with one of the node's media then draws the tile.
    /// </returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    ThumbnailContent? Produce(BrowseNode node, int cellPixels, CancellationToken token);
}

/// <summary>
///     One lane of tile pictures: the media it draws and how its producer is made for a tree. Lanes are asked in the
///     order they are registered (<see cref="FilesThumbnailLanes" />), and each has its own loader, so a slow lane
///     (model captures) never holds up a fast one (pictures).
/// </summary>
/// <param name="Media">The media this lane draws; a node goes to the first lane whose media it has.</param>
/// <param name="CreateProducer">Makes the lane's producer for a tree and thumbnail scale; called on the UI thread.</param>
internal sealed record FilesThumbnailLane(BrowseMedia Media, Func<BrowseTree, IFilesThumbnailProducer> CreateProducer);
