// SPDX-License-Identifier: 0BSD

using System.Globalization;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The export checks of one opened source in Explore &gt; Assets, as BMT's asset tree has them: a three-state check
///     on every node of the Files tree, independent of the selection and the preview. Checking a folder, an archive or a
///     listed container (a PSX, a texture bank) checks every entry listed under it, and unchecking one entry makes its
///     levels mixed. The tree's boxes and the gallery's boxes show the same checks.
/// </summary>
/// <remarks>
///     <para>
///         Shared's owner (<see cref="AssetCheckSelection{TNode}" />) holds one fixed tree, while the Files tree grows
///         when an archive or a container opens. <see cref="Sync" /> hands over a new owner built over the tree as it is
///         now, with the same checks: a checked node that has opened since checks its new entries.
///     </para>
///     <para>
///         What a check extracts: every node with bytes of its own (a loose file, an archive entry, an archive) and
///         every member, which stands for its container (<see cref="CaptureFiles" />), as BMT extracts every checked
///         node with payload bytes. Extract writes each as it is; the Extraction page's Convert boxes decide which
///         are converted (<see cref="FilesExtractionRules" />). The kinds checked now (<see cref="CheckedKinds" />)
///         decide which sections that page shows.
///     </para>
///     <para>
///         Use on the UI thread, where the Files tree adopts opened children. Once the source is retired the checks do
///         nothing and capture nothing.
///     </para>
/// </remarks>
internal sealed class FilesChecks
{
    private readonly FilesCheckedKinds _kinds = new();
    private readonly BrowserSnapshot _snapshot;
    private bool _retired;
    private BrowseNode[] _unopened = [];

    /// <summary>Starts with nothing checked over the tree as it is listed now.</summary>
    /// <param name="snapshot">The source generation the tree was listed from.</param>
    /// <param name="root">The tree's root.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal FilesChecks(BrowserSnapshot snapshot, BrowseNode root)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(root);
        _snapshot = snapshot;
        Root = root;
        Replace(Build(null));
    }

    /// <summary>The tree's root, which Select all checks while nothing is hidden.</summary>
    internal BrowseNode Root { get; }

    /// <summary>The owner the boxes follow now; null once the source is retired.</summary>
    internal AssetCheckSelection<BrowseNode>? Current { get; private set; }

    /// <summary>How many checked files, archives and members an Extract writes; 0 once retired.</summary>
    internal int CheckedCount => Usable()?.SelectedCount ?? 0;

    /// <summary>
    ///     The kinds the checked nodes hold, which decide the Extraction sections: an archive checked whole counts as
    ///     one archive, not as its entries (<see cref="FilesCheckedKinds" />); none once retired.
    /// </summary>
    internal FilesExtractionKinds CheckedKinds => Usable() is null ? FilesExtractionKinds.None : _kinds.Current;

    /// <summary>Raised after checks changed, and after a new owner was handed over.</summary>
    internal event EventHandler? Changed;

    /// <summary>A node's box: checked, unchecked, or null when only some of its entries are checked.</summary>
    /// <param name="node">Any node.</param>
    /// <returns>The state; false for a node the owner does not hold yet and once retired.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    internal bool? StateOf(BrowseNode node) => BrowserTreeChecks.StateOf(Current, node);

    /// <summary>Checks or clears a node and every entry listed under it; a node the owner does not hold is ignored.</summary>
    /// <param name="node">The node.</param>
    /// <param name="isChecked">True to check.</param>
    internal void Set(BrowseNode node, bool isChecked) => Set([node], isChecked);

    /// <summary>Checks or clears several nodes in one change, as Select all over the rows a search shows.</summary>
    /// <param name="nodes">The nodes; those the owner does not hold are ignored.</param>
    /// <param name="isChecked">True to check.</param>
    /// <exception cref="ArgumentNullException">The sequence is null.</exception>
    internal void Set(IEnumerable<BrowseNode> nodes, bool isChecked)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        if (Usable() is not { } checks)
        {
            return;
        }

        var changes = nodes.Where(checks.ContainsNode)
            .Select(node => new AssetCheckChange<BrowseNode>(node, isChecked)).ToArray();
        if (changes.Length > 0)
        {
            checks.Apply(_snapshot, changes);
        }
    }

    /// <summary>Clears every check, hidden rows included (BMT's Clear selection).</summary>
    internal void Clear() => Usable()?.Clear(_snapshot);

    /// <summary>
    ///     Hands over a new owner when a node listed without entries has listed some since (an archive or a container
    ///     opened), carrying every check over: a checked node checks its new entries.
    /// </summary>
    /// <returns>True when a new owner was handed over; the tree pane must then be refreshed to follow it.</returns>
    internal bool Sync()
    {
        if (Usable() is not { } previous ||
            !_unopened.Any(static node => node.ChildState == BrowseChildState.Loaded && node.Children.Count > 0))
        {
            return false;
        }

        Replace(Build(previous));
        return true;
    }

    /// <summary>
    ///     The highest checked nodes: every checked node whose level is not checked whole, in tree order. With
    ///     Recursively extract archives on, an Extract opens the archives under these before it captures what to write.
    /// </summary>
    /// <returns>The nodes; empty without checks.</returns>
    internal IReadOnlyList<BrowseNode> CheckedBranches()
    {
        if (Usable() is not { } checks)
        {
            return [];
        }

        List<BrowseNode> branches = [];
        Stack<BrowseNode> pending = new();
        pending.Push(Root);
        while (pending.TryPop(out var node))
        {
            if (!checks.ContainsNode(node))
            {
                continue;
            }

            var state = checks.GetState(node);
            if (state == true)
            {
                branches.Add(node);
            }
            else if (state is null && node.ChildState == BrowseChildState.Loaded)
            {
                for (var index = node.Children.Count - 1; index >= 0; index--)
                {
                    pending.Push(node.Children[index]);
                }
            }
        }

        return branches;
    }

    /// <summary>
    ///     The files the checks write, captured now in tree order, each once, as BMT's extraction visits its checked
    ///     nodes with bytes (AssetNode.IsExtractable): every checked loose file and archive entry, and the container of
    ///     each checked member (a member's only bytes are its container's, so the container is written once however
    ///     many of its members are checked, and converts whole). A checked archive is one file, as BMT copies an opaque
    ///     archive, even when it was opened and its entries show checked; only a mixed archive is visited entry by
    ///     entry. Folders and the source root have no bytes and give what lies under them.
    /// </summary>
    /// <param name="archiveContents">
    ///     Recursively extract archives: an opened archive checked whole gives its checked entries instead of itself.
    ///     A texture file opened as an archive (a GBA cart) stays one file either way.
    /// </param>
    /// <returns>The files; empty when nothing is checked or the source is retired.</returns>
    internal IReadOnlyList<BrowseNode> CaptureFiles(bool archiveContents)
    {
        if (Usable() is not { } checks)
        {
            return [];
        }

        List<BrowseNode> files = [];
        HashSet<BrowseNode> seen = new(ReferenceEqualityComparer.Instance);
        Stack<BrowseNode> pending = new();
        pending.Push(Root);
        while (pending.TryPop(out var node))
        {
            if (!checks.ContainsNode(node))
            {
                continue;
            }

            var state = checks.GetState(node);
            if (state == false)
            {
                continue;
            }

            if (state == true && Writes(checks, node, archiveContents))
            {
                var file = node.Kind == BrowseNodeKind.Member && node.Parent is { } container ? container : node;
                if (seen.Add(file))
                {
                    files.Add(file);
                }

                continue;
            }

            if (node.ChildState == BrowseChildState.Loaded)
            {
                for (var index = node.Children.Count - 1; index >= 0; index--)
                {
                    pending.Push(node.Children[index]);
                }
            }
        }

        return files;
    }

    /// <summary>The source is being replaced: the boxes stop following these checks, which do nothing from now on.</summary>
    internal void Retire()
    {
        _retired = true;
        Replace(null);
    }

    /// <summary>
    ///     Whether a node is extracted when checked: it has bytes of its own (a loose file, an archive entry, an
    ///     archive), or it is a member, which stands for its container. Folders and the root are not.
    /// </summary>
    /// <param name="node">Any node.</param>
    /// <returns>True for a node that gets an export identity.</returns>
    private static bool IsExported(BrowseNode node) =>
        node.Kind == BrowseNodeKind.Member || node.Origin is SourceEntryOrigin or ArchiveEntryOrigin;

    /// <summary>
    ///     Whether a checked node is written itself rather than visited: a member (as its container), or a node with
    ///     bytes, except an opened archive whose contents are asked for (one that is not a texture file) and whose
    ///     entries the owner holds; an archive the owner holds no entry of is written whole.
    /// </summary>
    /// <param name="checks">The current owner.</param>
    /// <param name="node">A node checked whole.</param>
    /// <param name="archiveContents">Whether Recursively extract archives is on.</param>
    /// <returns>True when the node is captured; false when its entries are visited instead.</returns>
    private static bool Writes(AssetCheckSelection<BrowseNode> checks, BrowseNode node, bool archiveContents)
    {
        if (node.Kind == BrowseNodeKind.Member)
        {
            return true;
        }

        if (node.Origin is not (SourceEntryOrigin or ArchiveEntryOrigin))
        {
            return false;
        }

        // An owner is built over a whole level at once, so it holds all of an archive's entries or none.
        return !(archiveContents && node.Kind == BrowseNodeKind.Archive && !FilesTextureFiles.IsTextureFile(node) &&
                 node.ChildState == BrowseChildState.Loaded && node.Children.Count > 0 &&
                 checks.ContainsNode(node.Children[0]));
    }

    /// <summary>
    ///     The checks to carry into a new owner: every highest checked node the previous owner held (its new entries
    ///     follow it), found by descending only through mixed levels.
    /// </summary>
    /// <param name="previous">The owner being replaced.</param>
    /// <param name="root">The tree's root.</param>
    /// <returns>The commands, none overlapping.</returns>
    private static AssetCheckChange<BrowseNode>[] Carried(AssetCheckSelection<BrowseNode> previous, BrowseNode root)
    {
        List<AssetCheckChange<BrowseNode>> carried = [];
        Stack<BrowseNode> pending = new();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            if (!previous.ContainsNode(node))
            {
                continue;
            }

            var state = previous.GetState(node);
            if (state == true)
            {
                carried.Add(new AssetCheckChange<BrowseNode>(node, true));
            }
            else if (state is null)
            {
                foreach (var child in node.Children)
                {
                    pending.Push(child);
                }
            }
        }

        return [.. carried];
    }

    /// <summary>
    ///     Builds an owner over the tree as it is listed now, with an opaque identity per exported node, and carries the
    ///     previous owner's checks into it.
    /// </summary>
    /// <param name="previous">The owner being replaced, or null for the first.</param>
    /// <returns>The owner, or null when the source is retired.</returns>
    private AssetCheckSelection<BrowseNode>? Build(AssetCheckSelection<BrowseNode>? previous)
    {
        if (_retired || _snapshot.CancellationToken.IsCancellationRequested)
        {
            return null;
        }

        var exported = 0;
        List<BrowseNode> unopened = [];
        var sourceId = _snapshot.Source.Id;
        AssetCheckSelection<BrowseNode> checks;
        try
        {
            checks = new AssetCheckSelection<BrowseNode>(_snapshot, [Root], Listed, Identity);
        }
        catch (InvalidOperationException) when (_snapshot.CancellationToken.IsCancellationRequested)
        {
            return null;
        }

        if (previous is not null && Carried(previous, Root) is { Length: > 0 } carried)
        {
            checks.Apply(_snapshot, carried);
        }

        _unopened = [.. unopened];
        return checks;

        IEnumerable<BrowseNode> Listed(BrowseNode node)
        {
            if (node.ChildState == BrowseChildState.Loaded)
            {
                return node.Children;
            }

            unopened.Add(node);
            return [];
        }

        AssetReference? Identity(BrowseNode node)
        {
            if (!IsExported(node))
            {
                return null;
            }

            // Private keys per owner: an export reads the captured nodes, never these paths.
            var identity = new AssetReference(sourceId,
                "checks/" + exported.ToString("D8", CultureInfo.InvariantCulture));
            exported++;
            return identity;
        }
    }

    /// <summary>Follows a new owner, or none, and says so.</summary>
    /// <param name="next">The new owner, or null.</param>
    private void Replace(AssetCheckSelection<BrowseNode>? next)
    {
        if (Current is { } previous)
        {
            previous.Changed -= OnOwnerChanged;
        }

        Current = next;
        if (next is not null)
        {
            next.Changed += OnOwnerChanged;
        }

        _kinds.Reset(next, Root);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The current owner while its source is open.</summary>
    /// <returns>The owner, or null once retired.</returns>
    private AssetCheckSelection<BrowseNode>? Usable() =>
        _retired || _snapshot.CancellationToken.IsCancellationRequested ? null : Current;

    /// <summary>Counts the checked kinds from a committed change of the current owner, then forwards it.</summary>
    /// <param name="sender">The owner.</param>
    /// <param name="args">The changes.</param>
    private void OnOwnerChanged(object? sender, AssetChecksChangedEventArgs<BrowseNode> args)
    {
        if (sender is AssetCheckSelection<BrowseNode> checks && ReferenceEquals(checks, Current))
        {
            _kinds.Apply(checks, args.Changes);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
