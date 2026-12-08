// SPDX-License-Identifier: 0BSD

using System.Collections;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.WinUI.Images;

namespace NeversoftMultitool;

/// <summary>
///     The rows the Files table shows: a lazy items source over the shown level's nodes, as BMT's asset gallery has.
///     Search, the type filter and the sort are applied to the nodes (<see cref="FilesLevelRows.Order" />), on a worker
///     for a large level, and the result is published as one array. A tile is made only when the table reads its
///     row, so a recursive listing of tens of thousands of files stays responsive.
/// </summary>
/// <remarks>
///     Use on the UI thread. The table must not enumerate <see cref="Items" />: its header buttons carry no
///     SortProperty and the gallery's MeasuresUnrealizedRows is false. Only the newest order is published.
/// </remarks>
internal sealed class FilesRows
{
    private readonly Func<IStringCatalog> _catalog;
    private readonly LazyTileCollection<BrowseNode, FilesTile> _items;
    private readonly FilesTileSet _tiles;
    private (string Query, IReadOnlySet<string>? ShownTypes) _asked = (string.Empty, null);
    private long _answered;
    private CancellationTokenSource? _ordering;
    private bool _publishing;
    private long _request;
    private FilesLevelRows? _rows;
    private Dictionary<(BrowseNodeKind Kind, BrowseMedia Media), string> _typeTexts = [];

    /// <summary>Starts without rows.</summary>
    /// <param name="catalog">The window's current catalog, read when a tile is made.</param>
    /// <param name="hasArtwork">Whether a picture can be made for a node.</param>
    /// <param name="made">Receives each tile once, as it is made, to bind its check.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal FilesRows(Func<IStringCatalog> catalog, Func<BrowseNode, bool> hasArtwork, Action<FilesTile> made)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        _tiles = new FilesTileSet(hasArtwork, made);
        _items = new LazyTileCollection<BrowseNode, FilesTile>(TileFor, _tiles.Find, static tile => tile.Node);
    }

    /// <summary>The table's items source; a row's tile is made when the row is read.</summary>
    internal IList Items => _items;

    /// <summary>
    ///     Whether the rows are changing: a large level is being ordered on a worker (the shown rows are the previous
    ///     order until then), or an order is being published. The gallery ignores selection changes meanwhile.
    /// </summary>
    internal bool IsUpdating => _ordering is not null || _publishing;

    /// <summary>How many rows the table shows after search and the type filter.</summary>
    internal int ShownCount => _items.Count;

    /// <summary>How many rows the level lists.</summary>
    internal int TotalCount => _rows?.Count ?? 0;

    /// <summary>How many tiles were made for the shown tree; a check reads it to see that listing makes none.</summary>
    internal int MadeTiles => _tiles.Count;

    /// <summary>Every tile made so far.</summary>
    internal IReadOnlyCollection<FilesTile> Tiles => _tiles.Made;

    /// <summary>
    ///     The nodes Select all checks while the search or the type filter is on, as BMT's: the rows they show. While a
    ///     large level's order is still being worked out, the rows shown are not yet this search's, so the level is
    ///     searched now, as BMT searches the box's own text then. Makes no tile.
    /// </summary>
    /// <returns>The shown nodes, or null while neither search nor the type filter is on.</returns>
    internal BrowseNode[]? FilteredNodes()
    {
        var (query, shownTypes) = _asked;
        if (string.IsNullOrWhiteSpace(query) && shownTypes is null)
        {
            return null;
        }

        if (_rows is not { } rows)
        {
            return [];
        }

        if (_answered != _request)
        {
            return rows.Order(query, shownTypes, default, _typeTexts, CancellationToken.None);
        }

        var nodes = new BrowseNode[_items.Count];
        for (var row = 0; row < nodes.Length; row++)
        {
            nodes[row] = _items.NodeAt(row);
        }

        return nodes;
    }

    /// <summary>
    ///     Adopts a level's rows; they are shown when <see cref="OrderAsync" /> publishes their order. Until then a
    ///     new level shows no rows, and the same level listed again keeps its previous rows.
    /// </summary>
    /// <param name="rows">The level listed on a worker.</param>
    /// <param name="newLevel">Whether the level changed, so the previous rows are taken away at once.</param>
    /// <exception cref="ArgumentNullException">The rows are null.</exception>
    internal void Show(FilesLevelRows rows, bool newLevel)
    {
        ArgumentNullException.ThrowIfNull(rows);
        CancelOrdering();
        _request++;
        _rows = rows;
        ResolveTypeTexts();
        if (newLevel)
        {
            Publish([]);
        }
    }

    /// <summary>
    ///     Applies search, the type filter and the sort to the level's rows and publishes the order, unless a newer
    ///     call replaced this one. A level of up to <see cref="FilesLevelRows.SynchronousRows" /> rows is ordered at
    ///     once; a larger one on a worker.
    /// </summary>
    /// <param name="query">The search text.</param>
    /// <param name="shownTypes">The type ids the filter shows, or null for every type; not changed afterwards.</param>
    /// <param name="sort">The sorted column and direction.</param>
    /// <param name="lifetime">The source's lifetime, which stops a worker order.</param>
    /// <returns>Completion after the order was published or replaced.</returns>
    internal async Task OrderAsync(string query, IReadOnlySet<string>? shownTypes, FilesSort sort,
        CancellationToken lifetime)
    {
        _asked = (query, shownTypes);
        if (_rows is not { } rows)
        {
            return;
        }

        CancelOrdering();
        var request = ++_request;
        var typeTexts = _typeTexts;
        if (rows.Count <= FilesLevelRows.SynchronousRows)
        {
            Publish(rows.Order(query, shownTypes, sort, typeTexts, CancellationToken.None));
            _answered = request;
            return;
        }

        var ordering = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _ordering = ordering;
        BrowseNode[]? order = null;
        try
        {
            var token = ordering.Token;
            order = await Task.Run(() => rows.Order(query, shownTypes, sort, typeTexts, token), token);
        }
        catch (OperationCanceledException) when (ordering.IsCancellationRequested)
        {
            // A newer order, a new level or a closing source replaced this one.
        }
        finally
        {
            if (ReferenceEquals(_ordering, ordering))
            {
                _ordering = null;
            }

            ordering.Dispose();
        }

        if (order is not null && request == _request && ReferenceEquals(rows, _rows))
        {
            Publish(order);
            _answered = request;
        }
    }

    /// <summary>The row a node is shown at, or -1; makes no tile.</summary>
    /// <param name="node">Any node.</param>
    /// <returns>The row, or -1 when search, the type filter or the level hides the node.</returns>
    internal int RowOf(BrowseNode node) => _items.RowOf(node);

    /// <summary>The tile of a shown row, made now if the table did not read it yet.</summary>
    /// <param name="row">A row from <see cref="RowOf" />.</param>
    /// <returns>The row's tile.</returns>
    internal FilesTile TileAt(int row) => _items[row];

    /// <summary>Whether a gallery tile is one of the shown tree's tiles.</summary>
    /// <param name="tile">Any gallery tile.</param>
    /// <returns>True for a tile of the shown tree.</returns>
    internal bool Owns(ThumbnailTile tile) => _tiles.Owns(tile);

    /// <summary>Shows a node's kind again on its row after an open settled it; a row never read has no tile to change.</summary>
    /// <param name="node">The opened node.</param>
    internal void RefreshRow(BrowseNode node)
    {
        _tiles.Find(node)?.UpdateLanguage(_catalog());
        if (!_typeTexts.ContainsKey((node.Kind, node.Media)))
        {
            // A new dictionary: a worker order may still read the old one.
            _typeTexts = new Dictionary<(BrowseNodeKind Kind, BrowseMedia Media), string>(_typeTexts)
            {
                [(node.Kind, node.Media)] = FilesDisplayText.Type(node.Kind, node.Media).Resolve(_catalog())
            };
        }
    }

    /// <summary>Resolves every made tile's texts, and the Type texts a sort compares, in a new language.</summary>
    internal void UpdateLanguage()
    {
        _tiles.UpdateLanguage(_catalog());
        ResolveTypeTexts();
    }

    /// <summary>Forgets the level and every tile, when the tree is replaced.</summary>
    internal void Clear()
    {
        CancelOrdering();
        _request++;
        _rows = null;
        _typeTexts = [];
        Publish([]);
        _tiles.Clear();
    }

    /// <summary>The node's tile with its Folder text for the shown level; made on first use.</summary>
    /// <param name="node">A row's node.</param>
    /// <returns>The node's one tile.</returns>
    private FilesTile TileFor(BrowseNode node)
    {
        var tile = _tiles.Get(node, _catalog());
        tile.FolderDisplay = _rows?.FolderOf(node) ?? string.Empty;
        return tile;
    }

    /// <summary>Publishes an order; the table reads the rows it shows from here on.</summary>
    /// <param name="order">The shown rows.</param>
    private void Publish(BrowseNode[] order)
    {
        _publishing = true;
        try
        {
            _items.Publish(order);
        }
        finally
        {
            _publishing = false;
        }
    }

    /// <summary>Resolves the Type text of every kind and media among the rows, for a sort by Type on a worker.</summary>
    private void ResolveTypeTexts()
    {
        var catalog = _catalog();
        var texts = new Dictionary<(BrowseNodeKind Kind, BrowseMedia Media), string>();
        if (_rows is { } rows)
        {
            foreach (var (kind, media) in rows.TypeKeys)
            {
                texts[(kind, media)] = FilesDisplayText.Type(kind, media).Resolve(catalog);
            }
        }

        _typeTexts = texts;
    }

    /// <summary>Cancels a worker order in progress; its own call disposes it.</summary>
    private void CancelOrdering()
    {
        var ordering = _ordering;
        _ordering = null;
        ordering?.Cancel();
    }
}
