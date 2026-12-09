// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     Which kinds the checked nodes hold, kept incrementally from the checks' change batches, as BMT's settings pane
///     counts its checked categories (AssetExtractionSettingsPane.cs:159-170): the Extraction page shows a section only
///     while a node of its kind is checked. An archive checked whole (one that is not a texture file) counts as one
///     Archive item and its entries do not count, since Extract writes it whole unless Recursively extract archives is
///     on, which shows every section; while it is mixed its checked entries count, as Extract then writes them.
/// </summary>
/// <remarks>
///     A node's kinds are read when it is counted and kept with it, so an archive that later turns out to be a plain
///     file is still uncounted under the kind it was counted as. Use on the thread that changes the checks.
/// </remarks>
internal sealed class FilesCheckedKinds
{
    private static readonly FilesExtractionKinds[] Flags =
    [
        FilesExtractionKinds.Texture, FilesExtractionKinds.Bitmap, FilesExtractionKinds.Video,
        FilesExtractionKinds.Audio, FilesExtractionKinds.Archive
    ];

    private readonly Dictionary<BrowseNode, FilesExtractionKinds> _checked = new(ReferenceEqualityComparer.Instance);
    private readonly int[] _counts = new int[Flags.Length];

    /// <summary>The kinds at least one checked node holds.</summary>
    internal FilesExtractionKinds Current
    {
        get
        {
            var kinds = FilesExtractionKinds.None;
            for (var index = 0; index < Flags.Length; index++)
            {
                if (_counts[index] > 0)
                {
                    kinds |= Flags[index];
                }
            }

            return kinds;
        }
    }

    /// <summary>Follows one committed change batch of the checks.</summary>
    /// <param name="checks">The owner the batch was committed to, which gives every node's box after it.</param>
    /// <param name="changes">Every node whose state changed, with its final state.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal void Apply(AssetCheckSelection<BrowseNode> checks, IEnumerable<AssetCheckChange<BrowseNode>> changes)
    {
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(changes);
        foreach (var change in changes)
        {
            var node = change.Node;
            if (change.IsChecked == true && !InArchiveCheckedWhole(checks, node))
            {
                Add(node);
            }
            else
            {
                Remove(node);
            }

            if (!IsArchive(node))
            {
                continue;
            }

            if (change.IsChecked == true)
            {
                // Checked whole, the archive stands for its entries.
                foreach (var entry in Below(node))
                {
                    Remove(entry);
                }
            }
            else if (change.IsChecked is null)
            {
                // Mixed, its checked entries count, as Extract writes them.
                foreach (var entry in Counted(checks, node.Children))
                {
                    Add(entry);
                }
            }
        }
    }

    /// <summary>Counts again from the checks of a new owner.</summary>
    /// <param name="checks">The new owner; null after the source retired, which counts nothing.</param>
    /// <param name="root">The tree's root.</param>
    /// <exception cref="ArgumentNullException">The root is null.</exception>
    internal void Reset(AssetCheckSelection<BrowseNode>? checks, BrowseNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        _checked.Clear();
        Array.Clear(_counts);
        if (checks is null)
        {
            return;
        }

        foreach (var node in Counted(checks, [root]))
        {
            Add(node);
        }
    }

    /// <summary>Every node listed under a node, at any depth.</summary>
    /// <param name="node">The node.</param>
    /// <returns>The nodes below it.</returns>
    private static IEnumerable<BrowseNode> Below(BrowseNode node)
    {
        Stack<BrowseNode> pending = new(node.Children);
        while (pending.TryPop(out var next))
        {
            yield return next;
            foreach (var child in next.Children)
            {
                pending.Push(child);
            }
        }
    }

    /// <summary>
    ///     The nodes that count at and under some levels: every checked node, except the entries of an archive checked
    ///     whole, which counts as one item.
    /// </summary>
    /// <param name="checks">The owner.</param>
    /// <param name="levels">The levels to start from.</param>
    /// <returns>The nodes, in no particular order.</returns>
    private static IEnumerable<BrowseNode> Counted(AssetCheckSelection<BrowseNode> checks,
        IEnumerable<BrowseNode> levels)
    {
        Stack<BrowseNode> pending = new(levels);
        while (pending.TryPop(out var node))
        {
            var state = BrowserTreeChecks.StateOf(checks, node);
            if (state == false)
            {
                continue;
            }

            if (state == true)
            {
                yield return node;
                if (IsArchive(node))
                {
                    continue;
                }
            }

            foreach (var child in node.Children)
            {
                pending.Push(child);
            }
        }
    }

    /// <summary>Whether a node lies inside an archive checked whole, which counts for it.</summary>
    /// <param name="checks">The owner.</param>
    /// <param name="node">The node.</param>
    /// <returns>True when an ancestor is an archive checked whole.</returns>
    private static bool InArchiveCheckedWhole(AssetCheckSelection<BrowseNode> checks, BrowseNode node)
    {
        for (var ancestor = node.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (IsArchive(ancestor) && BrowserTreeChecks.StateOf(checks, ancestor) == true)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a node is an archive Extract writes whole while checked whole: not a texture file.</summary>
    /// <param name="node">The node.</param>
    /// <returns>True for an archive of the Archives section.</returns>
    private static bool IsArchive(BrowseNode node) =>
        node.Kind == BrowseNodeKind.Archive && (FilesExtractionRules.KindsOf(node) & FilesExtractionKinds.Archive) != 0;

    /// <summary>Counts a newly checked node under its kinds.</summary>
    /// <param name="node">The node.</param>
    private void Add(BrowseNode node)
    {
        var kinds = FilesExtractionRules.KindsOf(node);
        if (kinds != FilesExtractionKinds.None && _checked.TryAdd(node, kinds))
        {
            Count(kinds, 1);
        }
    }

    /// <summary>Uncounts a node that is no longer checked, under the kinds it was counted as.</summary>
    /// <param name="node">The node.</param>
    private void Remove(BrowseNode node)
    {
        if (_checked.Remove(node, out var kinds))
        {
            Count(kinds, -1);
        }
    }

    /// <summary>Changes the count of each kind a node holds.</summary>
    /// <param name="kinds">The node's kinds.</param>
    /// <param name="delta">1 or -1.</param>
    private void Count(FilesExtractionKinds kinds, int delta)
    {
        for (var index = 0; index < Flags.Length; index++)
        {
            if ((kinds & Flags[index]) != 0)
            {
                _counts[index] += delta;
            }
        }
    }
}
