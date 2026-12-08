// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool;

/// <summary>
///     The Textures row (<see cref="PsxFileEntry" />) of each texture file node of the shown tree, so the member
///     listing, the picture preview and the tile pictures of one file read the same row and list its textures once.
///     A row lives as long as its node.
/// </summary>
/// <remarks>Safe on any thread. A row only describes the file; nothing is read until a reader asks.</remarks>
internal sealed class FilesTextureRows
{
    private readonly ConditionalWeakTable<BrowseNode, PsxFileEntry> _rows = new();

    /// <summary>The row of a texture file node, made on first use from the node's own bytes.</summary>
    /// <param name="file">A file, container or archive-named file node; not a member.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <returns>The row, or null when the node has no bytes the texture readers can borrow.</returns>
    /// <exception cref="ArgumentNullException">The node or tree is null.</exception>
    internal PsxFileEntry? Get(BrowseNode file, BrowseTree tree)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(tree);
        if (_rows.TryGetValue(file, out var known))
        {
            return known;
        }

        return BrowseAssetSources.Create(file, tree) is { } source ? Get(file, source) : null;
    }

    /// <summary>The row of a texture file node whose bytes the caller already has, made on first use.</summary>
    /// <param name="file">The file node.</param>
    /// <param name="source">The file's bytes; kept by a new row, ignored when the node has a row.</param>
    /// <returns>The node's one row.</returns>
    /// <exception cref="ArgumentNullException">The node or source is null.</exception>
    internal PsxFileEntry Get(BrowseNode file, AssetSource source)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(source);
        if (_rows.TryGetValue(file, out var known))
        {
            return known;
        }

        var row = new PsxFileEntry
        {
            FileName = file.Name,
            Source = source,
            RelativePath = file.Path,
            Format = TextureTabTextureOperations.ClassifyFormat(file.Name)
        };
        return _rows.GetValue(file, _ => row);
    }

    /// <summary>
    ///     What a node shows without reading the tree: a member is one texture of its container's row; a file is its
    ///     row, if <see cref="Get(BrowseNode, BrowseTree)" /> made one.
    /// </summary>
    /// <param name="node">A texture file or member node.</param>
    /// <param name="parent">The file's row.</param>
    /// <param name="texture">The member's texture, or null for the file itself (its first texture is shown).</param>
    /// <returns>False when the node has no row yet or its member is not a texture.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    internal bool TryFind(BrowseNode node, [MaybeNullWhen(false)] out PsxFileEntry parent,
        out PsxTextureEntry? texture)
    {
        ArgumentNullException.ThrowIfNull(node);
        texture = null;
        if (node.Origin is MemberOrigin member)
        {
            if (member.Item is PsxTextureEntry item)
            {
                parent = item.Parent;
                texture = item;
                return true;
            }

            parent = null;
            return false;
        }

        return _rows.TryGetValue(node, out parent);
    }

    /// <summary>What a node shows, making the file's row when it has none; read on the thread that reads the tree.</summary>
    /// <param name="node">A texture file or member node.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <param name="parent">The file's row.</param>
    /// <param name="texture">The member's texture, or null for the file itself.</param>
    /// <returns>False when the node has no bytes the texture readers can borrow.</returns>
    /// <exception cref="ArgumentNullException">The node or tree is null.</exception>
    internal bool TryResolve(BrowseNode node, BrowseTree tree, [MaybeNullWhen(false)] out PsxFileEntry parent,
        out PsxTextureEntry? texture)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(tree);
        if (node.Origin is MemberOrigin)
        {
            return TryFind(node, out parent, out texture);
        }

        texture = null;
        parent = Get(node, tree);
        return parent is not null;
    }
}
