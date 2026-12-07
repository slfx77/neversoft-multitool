// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.WinUI.Images;

namespace NeversoftMultitool;

/// <summary>The one tile per node that the Files browser keeps while a tree is shown.</summary>
/// <remarks>Use on the UI thread.</remarks>
internal sealed class FilesTileSet
{
    private readonly Dictionary<BrowseNode, FilesTile> _tiles = new(ReferenceEqualityComparer.Instance);

    /// <summary>The tile of a node, made on first use.</summary>
    /// <param name="node">A listed node.</param>
    /// <param name="catalog">The current catalog.</param>
    /// <returns>The node's one tile.</returns>
    internal FilesTile Get(BrowseNode node, IStringCatalog catalog)
    {
        if (_tiles.TryGetValue(node, out var tile))
        {
            return tile;
        }

        tile = new FilesTile(node, catalog);
        _tiles.Add(node, tile);
        return tile;
    }

    /// <summary>The node's tile, or null when it was never listed.</summary>
    /// <param name="node">Any node.</param>
    /// <returns>The tile or null.</returns>
    internal FilesTile? Find(BrowseNode node) => _tiles.GetValueOrDefault(node);

    /// <summary>Whether a gallery tile is one of these tiles.</summary>
    /// <param name="tile">Any gallery tile.</param>
    /// <returns>True for a tile of the shown tree.</returns>
    internal bool Owns(ThumbnailTile tile) =>
        tile is FilesTile files && _tiles.TryGetValue(files.Node, out var own) && ReferenceEquals(own, files);

    /// <summary>Resolves every tile's type and size in a new language.</summary>
    /// <param name="catalog">The new catalog.</param>
    internal void UpdateLanguage(IStringCatalog catalog)
    {
        foreach (var tile in _tiles.Values)
        {
            tile.UpdateLanguage(catalog);
        }
    }

    /// <summary>Releases and forgets every tile, when the tree is replaced.</summary>
    internal void Clear()
    {
        foreach (var tile in _tiles.Values)
        {
            tile.Dispose();
        }

        _tiles.Clear();
    }
}
