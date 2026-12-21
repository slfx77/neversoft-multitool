// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Dispatching;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Images;

namespace NeversoftMultitool;

/// <summary>
///     The tile pictures of the Files browser: one Shared thumbnail loader per lane (<see cref="FilesThumbnailLane" />)
///     for the shown tree. A tile goes to the first lane whose media its node has (<see cref="FilesThumbnailLanes" />);
///     the lane keeps the node's scope readable (<see cref="BrowseLeaseSet" />), lets its producer capture what it
///     needs, and queues the tile. A lane whose producer declines the node, at once or after reading it (a PSX that
///     holds only textures), passes the tile to the next lane with one of its media, so that PSX shows its first
///     texture as its preview does. The loaders live as long as the tree: a new level, search, filter or sort reuses
///     them and the tiles, so a picture made once is not made again while its tile exists. The loaders themselves
///     keep only in-memory results.
/// </summary>
/// <remarks>
///     Use on the UI thread. <see cref="DetachAsync" /> runs before the tree is disposed: it drains every lane's
///     workers, then disposes its producer, then releases its leases.
/// </remarks>
internal sealed class FilesThumbnails : IAsyncDisposable
{
    /// <summary>How many results one lane keeps in memory for the shown tree.</summary>
    internal const int MaximumCacheEntries = 8192;

    /// <summary>How many bytes of results one lane keeps in memory for the shown tree.</summary>
    internal const long MaximumCacheBytes = 128L * 1024 * 1024;

    private readonly DispatcherQueue _dispatcher;
    private readonly ThumbnailGallery _gallery;
    private readonly BrowseMedia[] _laneMedia;
    private readonly FilesThumbnailLane[] _lanes;
    private readonly List<Task> _retiring = [];
    private FilesStartedLane?[] _active;
    private bool _connected;
    private Task? _disposal;
    private bool _disposed;
    private Func<IReadOnlyCollection<FilesTile>> _made = static () => [];
    private Predicate<ThumbnailTile> _owns = static _ => false;
    private bool _rescaling;
    private long _revision;
    private double _scale;
    private BrowseTree? _tree;

    /// <summary>Registers the lanes; nothing is drawn until a tree is attached.</summary>
    /// <param name="gallery">The Files gallery, whose dispatcher publishes pictures and whose scale sizes them.</param>
    /// <param name="lanes">
    ///     The lanes in the order a node asks them: the model lane before the picture lane, so a PSX gets its model's
    ///     picture, and its first texture when the model lane declines it.
    /// </param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal FilesThumbnails(ThumbnailGallery gallery, IEnumerable<FilesThumbnailLane> lanes)
    {
        ArgumentNullException.ThrowIfNull(gallery);
        ArgumentNullException.ThrowIfNull(lanes);
        _gallery = gallery;
        _dispatcher = gallery.DispatcherQueue;
        _lanes = [.. lanes];
        _laneMedia = [.. _lanes.Select(static lane => lane.Media)];
        _active = new FilesStartedLane?[_lanes.Length];
    }

    /// <summary>Raised when a lane could not start, a tile could not be queued, or a refresh failed.</summary>
    internal event EventHandler<Exception>? Failed;

    /// <summary>
    ///     Draws the tiles of the browser's rows: the gallery's requests for realized tiles are served, and a new
    ///     display scale makes every picture again.
    /// </summary>
    /// <param name="owns">Whether a gallery tile is one of the rows' tiles.</param>
    /// <param name="made">Every tile the rows made for the shown tree.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The rows are connected already.</exception>
    internal void Connect(Predicate<ThumbnailTile> owns, Func<IReadOnlyCollection<FilesTile>> made)
    {
        ArgumentNullException.ThrowIfNull(owns);
        ArgumentNullException.ThrowIfNull(made);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_connected)
        {
            throw new InvalidOperationException("The Files rows are connected already.");
        }

        _connected = true;
        _owns = owns;
        _made = made;
        _gallery.ThumbnailRequested += OnThumbnailRequested;
        _gallery.ThumbnailScaleChanged += OnThumbnailScaleChanged;
    }

    /// <summary>Whether a lane draws a node's tile; a tile without a lane keeps its glyph.</summary>
    /// <param name="node">A listed node.</param>
    /// <returns>True when a registered lane has one of the node's media.</returns>
    internal bool HasArtwork(BrowseNode node) => FilesThumbnailLanes.Select(node, _laneMedia) >= 0;

    /// <summary>Starts every lane for a tree; a lane that cannot start is reported and its tiles keep their glyphs.</summary>
    /// <param name="tree">The tree shown from now on.</param>
    /// <exception cref="ArgumentNullException">The tree is null.</exception>
    /// <exception cref="InvalidOperationException">A tree is attached already.</exception>
    /// <exception cref="ObjectDisposedException">This was disposed.</exception>
    internal void Attach(BrowseTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_tree is not null)
        {
            throw new InvalidOperationException("Detach the previous tree's pictures first.");
        }

        _revision++;
        _tree = tree;
        StartLanes(tree);
    }

    /// <summary>
    ///     Queues a realized tile with the first lane that draws it: a started lane with one of the node's media that
    ///     holds the node's scope and whose producer accepts the node. A lane that declines it is not asked again.
    /// </summary>
    /// <param name="tile">A tile of the shown tree that asked for its picture.</param>
    private void Request(FilesTile tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        if (_disposed || _tree is not { } tree)
        {
            return;
        }

        try
        {
            for (var index = LaneOf(tile.Node, -1); index >= 0; index = LaneOf(tile.Node, index))
            {
                var lane = _active[index]!;
                if (!lane.Leases.Hold(tile.Node, tree))
                {
                    // The source is closing or was replaced: no lane reads the node any more.
                    return;
                }

                if (lane.Producer.Prepare(tile.Node))
                {
                    // A PSX can decline a model and supply a texture instead. Follow the accepted
                    // producer, even on an in-memory hit or a second request for the same node.
                    tile.SetArtworkMode(_laneMedia[index] switch
                    {
                        FilesThumbnailLanes.Pictures => ThumbnailArtworkMode.PixelArt,
                        FilesThumbnailLanes.Models => ThumbnailArtworkMode.Model,
                        _ => ThumbnailArtworkMode.Default
                    });
                    lane.Loader.Request(tile);
                    return;
                }

                lane.Declined.Add(tile.Node);
            }
        }
        catch (Exception error)
        {
            // The gallery asks while it lays out rows; a failure becomes a message, never a crash of the layout.
            Failed?.Invoke(this, error);
        }
    }

    /// <summary>
    ///     Draws a node's tile again after its picture changed, such as a bitmap shown at another width. Shared's
    ///     loader keeps no per-picture invalidation, so the node's lane starts a new session: its realized tiles are
    ///     drawn again, the others when they are next realized.
    /// </summary>
    /// <param name="node">The node whose picture changed.</param>
    /// <returns>Completion after the realized tiles were queued again; failures are reported through <see cref="Failed" />.</returns>
    internal async Task RefreshAsync(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (_disposed || _tree is not { } tree)
        {
            return;
        }

        var index = LaneOf(node, -1);
        if (index < 0 || _active[index] is not { } lane)
        {
            return;
        }

        var refresh = ++lane.Refreshes;
        try
        {
            await lane.Loader.ClearSessionAsync();
            if (_disposed || refresh != lane.Refreshes || !ReferenceEquals(_active[index], lane) ||
                !ReferenceEquals(_tree, tree))
            {
                return;
            }

            // The previous session has drained, so this does not wait on the UI thread.
            lane.Loader.BeginContentSession(ContentOf(lane), tree.Snapshot.CancellationToken);
            RequestRealized(index);
        }
        catch (Exception error)
        {
            Failed?.Invoke(this, error);
        }
    }

    /// <summary>
    ///     Makes the pictures again at the gallery's new display scale: every lane is retired, every made tile reset,
    ///     and the lanes started again at the new size; the realized tiles are queued again.
    /// </summary>
    /// <returns>Completion after the realized tiles were queued again; failures are reported through <see cref="Failed" />.</returns>
    private async Task RescaleAsync()
    {
        if (_disposed || _rescaling || _tree is null)
        {
            return;
        }

        _rescaling = true;
        try
        {
            while (!_disposed && _tree is { } tree && _scale != _gallery.ThumbnailScale)
            {
                var revision = ++_revision;
                var lanes = _active;
                _active = new FilesStartedLane?[_lanes.Length];
                await RetireAsync(lanes);
                if (_disposed || revision != _revision || !ReferenceEquals(_tree, tree))
                {
                    return;
                }

                foreach (var tile in _made().ToArray())
                {
                    tile.Reset();
                }

                StartLanes(tree);
                RequestRealized(-1);
            }
        }
        catch (Exception error)
        {
            Failed?.Invoke(this, error);
        }
        finally
        {
            _rescaling = false;
        }
    }

    /// <summary>Retires every lane of the shown tree: workers drain, producers are disposed, leases released.</summary>
    /// <returns>Completion after every lane retired, including lanes that failed to start.</returns>
    /// <exception cref="AggregateException">A lane did not retire; its leases stay held by its loader.</exception>
    internal Task DetachAsync()
    {
        _revision++;
        _tree = null;
        var lanes = _active;
        _active = new FilesStartedLane?[_lanes.Length];
        return RetireAsync(lanes);
    }

    /// <summary>Retires every lane; nothing is drawn afterwards.</summary>
    /// <returns>The same task on every call.</returns>
    public ValueTask DisposeAsync() => new(_disposal ??= DisposeCoreAsync());

    /// <summary>Starts one loader per lane at the gallery's current scale.</summary>
    /// <param name="tree">The attached tree.</param>
    private void StartLanes(BrowseTree tree)
    {
        _scale = _gallery.ThumbnailScale;
        var pixels = Math.Clamp((int)Math.Ceiling(ThumbnailGallery.ThumbnailCellDips * _scale), 1, 1024);
        for (var index = 0; index < _lanes.Length; index++)
        {
            try
            {
                var edge = _laneMedia[index] == FilesThumbnailLanes.Pictures
                    ? ThumbnailGallery.FileArtworkPixels(_scale) : pixels;
                _active[index] = StartLane(index, tree, edge, _scale);
            }
            catch (Exception error)
            {
                Failed?.Invoke(this, error);
            }
        }
    }

    /// <summary>Makes one lane's producer, lease set and loader, and begins its session for the tree.</summary>
    /// <param name="index">The lane's index in the registered order.</param>
    /// <param name="tree">The attached tree.</param>
    /// <param name="pixels">The tile edge in device pixels.</param>
    /// <param name="scale">The gallery's display scale.</param>
    /// <returns>The started lane.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The loader owns the producer and the lease set once constructed; a failed start retains their cleanup in _retiring, which DetachAsync awaits.")]
    private FilesStartedLane StartLane(int index, BrowseTree tree, int pixels, double scale)
    {
        var producer = _lanes[index].CreateProducer(tree);
        var leases = new BrowseLeaseSet();
        ThumbnailLoader<BrowseNode> loader;
        try
        {
            loader = new ThumbnailLoader<BrowseNode>(_gallery.DispatcherQueue, pixels, scale, MaximumCacheEntries,
                MaximumCacheBytes, producer, leases);
        }
        catch
        {
            // Construction failed and transferred neither owner: the producer retires before the leases.
            _retiring.Add(DisposeInOrderAsync(producer, leases));
            throw;
        }

        var started = new FilesStartedLane(index, loader, producer, leases);
        try
        {
            loader.BeginContentSession(ContentOf(started), tree.Snapshot.CancellationToken);
        }
        catch
        {
            _retiring.Add(loader.DisposeAsync().AsTask());
            throw;
        }

        return started;
    }

    /// <summary>
    ///     The lane's producer as its loader calls it on the lane's worker. A node it gives no picture (null) while a
    ///     later lane has one of the node's media is passed to that lane on the UI thread.
    /// </summary>
    /// <param name="lane">The started lane.</param>
    /// <returns>The decode function of the lane's sessions.</returns>
    private Func<BrowseNode, int, CancellationToken, ThumbnailContent?> ContentOf(FilesStartedLane lane) =>
        (node, pixels, token) =>
        {
            var content = lane.Producer.Produce(node, pixels, token);
            if (content is null && !token.IsCancellationRequested &&
                FilesThumbnailLanes.Next(node, _laneMedia, lane.Index) >= 0)
            {
                _dispatcher.TryEnqueue(() => PassOn(lane, node));
            }

            return content;
        };

    /// <summary>Asks the next lane for the realized tiles of a node a started lane declined after reading it.</summary>
    /// <param name="lane">The lane that declined the node.</param>
    /// <param name="node">The declined node.</param>
    private void PassOn(FilesStartedLane lane, BrowseNode node)
    {
        if (_disposed || _tree is null || !ReferenceEquals(_active[lane.Index], lane) || !lane.Declined.Add(node))
        {
            return;
        }

        foreach (var tile in _made().ToArray())
        {
            if (ReferenceEquals(tile.Node, node) && tile.IsRealized)
            {
                Request(tile);
            }
        }
    }

    /// <summary>The next started lane after a given one that has one of a node's media and has not declined it.</summary>
    /// <param name="node">A node of the shown tree.</param>
    /// <param name="after">The lane index to search after, or -1 to search from the first lane.</param>
    /// <returns>The lane's index, or -1 when no further lane draws the node.</returns>
    private int LaneOf(BrowseNode node, int after)
    {
        for (var index = FilesThumbnailLanes.Next(node, _laneMedia, after); index >= 0;
             index = FilesThumbnailLanes.Next(node, _laneMedia, index))
        {
            if (_active[index] is { } lane && !lane.Declined.Contains(node))
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>Queues the picture of a realized tile of the rows.</summary>
    /// <param name="sender">The gallery.</param>
    /// <param name="requested">The tile.</param>
    private void OnThumbnailRequested(object? sender, ThumbnailTile requested)
    {
        if (!_disposed && requested is FilesTile tile && _owns(tile))
        {
            Request(tile);
        }
    }

    /// <summary>Makes the pictures again at the new display scale; failures are reported through <see cref="Failed" />.</summary>
    /// <param name="sender">The gallery.</param>
    /// <param name="args">Unused.</param>
    private void OnThumbnailScaleChanged(object? sender, EventArgs args)
    {
        if (!_disposed)
        {
            _ = RescaleAsync();
        }
    }

    /// <summary>Queues every realized tile of one lane, or of every lane, again.</summary>
    /// <param name="lane">The lane's index, or -1 for every lane.</param>
    private void RequestRealized(int lane)
    {
        foreach (var tile in _made().ToArray())
        {
            if (_disposed || _tree is null)
            {
                return;
            }

            if (tile.IsRealized && (lane < 0 || LaneOf(tile.Node, -1) == lane))
            {
                Request(tile);
            }
        }
    }

    /// <summary>
    ///     Disposes lanes' loaders and waits for every retirement still running, including those a concurrent
    ///     rescale started, so a detach never returns while a lane still reads the tree.
    /// </summary>
    /// <param name="lanes">The lanes to retire.</param>
    /// <returns>Completion after everything retired.</returns>
    /// <exception cref="AggregateException">A retirement failed; each failure is reported once.</exception>
    private async Task RetireAsync(FilesStartedLane?[] lanes)
    {
        foreach (var lane in lanes)
        {
            if (lane is not null)
            {
                _retiring.Add(lane.Loader.DisposeAsync().AsTask());
            }
        }

        var pending = _retiring.ToArray();
        var all = Task.WhenAll(pending);
        try
        {
            await all;
        }
        catch when (all.Exception is { } failure)
        {
            throw new AggregateException("Files could not retire its tile pictures.", failure.InnerExceptions);
        }
        finally
        {
            foreach (var task in pending)
            {
                _retiring.Remove(task);
            }
        }
    }

    /// <summary>Disposes two owners in order, the second even when the first fails.</summary>
    /// <param name="first">The owner that reads the second.</param>
    /// <param name="second">The owner read by the first.</param>
    /// <returns>Completion; failures are rethrown together.</returns>
    private static async Task DisposeInOrderAsync(IAsyncDisposable first, IAsyncDisposable second)
    {
        List<Exception> failures = [];
        try
        {
            await first.DisposeAsync();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        try
        {
            await second.DisposeAsync();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("A Files picture lane could not be retired.", failures);
        }
    }

    /// <summary>Retires every lane.</summary>
    /// <returns>Completion; failures are rethrown together.</returns>
    private async Task DisposeCoreAsync()
    {
        _disposed = true;
        if (_connected)
        {
            _gallery.ThumbnailRequested -= OnThumbnailRequested;
            _gallery.ThumbnailScaleChanged -= OnThumbnailScaleChanged;
        }

        await DetachAsync();
    }
}
