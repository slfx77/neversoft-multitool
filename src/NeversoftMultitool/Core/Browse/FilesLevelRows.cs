// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The rows of one Files level and the order the table shows them in: the level's listing, then search, the type
///     filter and the sort applied to the nodes. Everything here reads nodes only and makes no tile, so a level of
///     tens of thousands of rows is listed, filtered and sorted on a worker and reaches the UI thread as one array.
/// </summary>
/// <remarks>
///     Immutable after <see cref="Create" />. <see cref="Order" /> may run on any thread and several at a time.
///     A node's kind can change while an order is computed (an archive that opens); the order then shows the kind it
///     read, and the next order shows the new one.
/// </remarks>
internal sealed class FilesLevelRows
{
    /// <summary>Up to this many rows an order is computed where it is asked for; above it, on a worker.</summary>
    public const int SynchronousRows = 10_000;

    private const int CancellationStride = 4096;

    private readonly Dictionary<BrowseNode, string> _folderOfParent;

    /// <summary>Adopts a listing with its lookups.</summary>
    /// <param name="listing">The level's listing.</param>
    /// <param name="folderOfParent">The Folder text of each row's parent.</param>
    /// <param name="typeKeys">Every kind and media combination among the rows.</param>
    private FilesLevelRows(FilesLevelListing listing, Dictionary<BrowseNode, string> folderOfParent,
        IReadOnlyList<(BrowseNodeKind Kind, BrowseMedia Media)> typeKeys)
    {
        Listing = listing;
        _folderOfParent = folderOfParent;
        TypeKeys = typeKeys;
    }

    /// <summary>The level's rows in listing order, their folders and the type census.</summary>
    public FilesLevelListing Listing { get; }

    /// <summary>How many rows the level lists before search and the type filter.</summary>
    public int Count => Listing.Nodes.Count;

    /// <summary>
    ///     Every kind and media combination among the rows, so the caller resolves the few Type texts the sort needs
    ///     in the window's language before it asks for an order.
    /// </summary>
    public IReadOnlyList<(BrowseNodeKind Kind, BrowseMedia Media)> TypeKeys { get; }

    /// <summary>Lists a level and builds its lookups in one pass off the UI thread.</summary>
    /// <param name="level">The level shown.</param>
    /// <param name="includeSubfolders">Whether files of subfolders are listed.</param>
    /// <param name="cancellationToken">Stops a long listing.</param>
    /// <returns>The rows.</returns>
    /// <exception cref="ArgumentNullException">The level is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    public static FilesLevelRows Create(BrowseNode level, bool includeSubfolders,
        CancellationToken cancellationToken = default)
    {
        var listing = FilesListing.Create(level, includeSubfolders, cancellationToken);
        var nodes = listing.Nodes;
        var folders = listing.Folders;
        var folderOfParent = new Dictionary<BrowseNode, string>(ReferenceEqualityComparer.Instance);
        var keys = new HashSet<(BrowseNodeKind Kind, BrowseMedia Media)>();
        for (var index = 0; index < nodes.Count; index++)
        {
            if (index % CancellationStride == CancellationStride - 1)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var node = nodes[index];
            keys.Add((node.Kind, node.Media));
            if (node.Parent is { } parent)
            {
                folderOfParent.TryAdd(parent, folders[index]);
            }
        }

        return new FilesLevelRows(listing, folderOfParent, [.. keys]);
    }

    /// <summary>A row's Folder text: its folder below the level, empty for the level's own children.</summary>
    /// <param name="node">A row of this level.</param>
    /// <returns>The text, or empty for a node this level does not list.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    public string FolderOf(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Parent is { } parent && _folderOfParent.TryGetValue(parent, out var folder)
            ? folder
            : string.Empty;
    }

    /// <summary>
    ///     The rows the table shows, in order: rows whose name or path contains the search text, of a type the
    ///     filter shows, sorted by a column. Rows that compare equal keep their listing order in both directions.
    /// </summary>
    /// <param name="query">The search text, matched without case; blank shows every row.</param>
    /// <param name="shownTypes">
    ///     The type ids (<see cref="BrowseTypeIds" />) the filter shows; a row is shown when one of its types is
    ///     among them. Null shows every type.
    /// </param>
    /// <param name="sort">The sorted column and direction; no column keeps the listing order.</param>
    /// <param name="typeTexts">
    ///     The Type column's text per kind and media in the window's language, for a sort by Type; a combination
    ///     that is missing sorts as empty text.
    /// </param>
    /// <param name="cancellationToken">Stops a long order when a newer one replaces it.</param>
    /// <returns>A new array of the shown rows.</returns>
    /// <exception cref="ArgumentNullException">The query or the type texts are null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    public BrowseNode[] Order(string query, IReadOnlySet<string>? shownTypes, FilesSort sort,
        IReadOnlyDictionary<(BrowseNodeKind Kind, BrowseMedia Media), string> typeTexts,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(typeTexts);
        var nodes = Listing.Nodes;
        var shown = new List<int>(nodes.Count);
        var searchAll = string.IsNullOrWhiteSpace(query);
        for (var index = 0; index < nodes.Count; index++)
        {
            if (index % CancellationStride == CancellationStride - 1)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var node = nodes[index];
            if ((searchAll || MatchesSearch(node, query)) && (shownTypes is null || HasShownType(node, shownTypes)))
            {
                shown.Add(index);
            }
        }

        var rows = shown.ToArray();
        if (sort.Column != FilesSortColumn.None && rows.Length > 1)
        {
            Sort(rows, sort, typeTexts, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var order = new BrowseNode[rows.Length];
        for (var index = 0; index < order.Length; index++)
        {
            order[index] = nodes[rows[index]];
        }

        return order;
    }

    /// <summary>
    ///     Whether a row's shown name (with a level's in-game name) or path contains the search text, as Shared's
    ///     filter matches its fields.
    /// </summary>
    /// <param name="node">A row.</param>
    /// <param name="query">The search text.</param>
    /// <returns>True for a match.</returns>
    private static bool MatchesSearch(BrowseNode node, string query) =>
        node.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        node.Path.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether one of a row's types is shown.</summary>
    /// <param name="node">A row.</param>
    /// <param name="shownTypes">The shown type ids.</param>
    /// <returns>True when the row passes the type filter.</returns>
    private static bool HasShownType(BrowseNode node, IReadOnlySet<string> shownTypes)
    {
        foreach (var id in BrowseTypeIds.Of(node))
        {
            if (shownTypes.Contains(id))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Sorts listing rows by a column; equal rows keep their listing order.</summary>
    /// <param name="rows">The shown rows as listing indexes, in listing order; sorted in place.</param>
    /// <param name="sort">The column and direction.</param>
    /// <param name="typeTexts">The Type texts.</param>
    /// <param name="cancellationToken">Stops the sort.</param>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    private void Sort(int[] rows, FilesSort sort,
        IReadOnlyDictionary<(BrowseNodeKind Kind, BrowseMedia Media), string> typeTexts,
        CancellationToken cancellationToken)
    {
        var nodes = Listing.Nodes;
        var folders = Listing.Folders;
        var text = NaturalStringComparer.OrdinalIgnoreCase;
        string[]? types = null;
        if (sort.Column == FilesSortColumn.Type)
        {
            // One lookup per row, not one per comparison.
            types = new string[nodes.Count];
            foreach (var row in rows)
            {
                var node = nodes[row];
                types[row] = typeTexts.GetValueOrDefault((node.Kind, node.Media)) ?? string.Empty;
            }
        }

        var steps = 0;
        var direction = sort.Descending ? -1 : 1;
        Comparison<int> compare = (left, right) =>
        {
            if (++steps % CancellationStride == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var result = sort.Column switch
            {
                FilesSortColumn.Name => text.Compare(nodes[left].DisplayName, nodes[right].DisplayName),
                FilesSortColumn.Type => text.Compare(types![left], types[right]),
                FilesSortColumn.Size => (nodes[left].Size ?? -1).CompareTo(nodes[right].Size ?? -1),
                FilesSortColumn.Folder => text.Compare(folders[left], folders[right]),
                _ => 0
            };
            return result != 0 ? Math.Sign(result) * direction : left.CompareTo(right);
        };
        try
        {
            Array.Sort(rows, compare);
        }
        catch (InvalidOperationException) when (cancellationToken.IsCancellationRequested)
        {
            // Array.Sort wraps what its comparison throws.
            throw new OperationCanceledException(cancellationToken);
        }
    }
}
