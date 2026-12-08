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
///         What a check exports so far: a texture file (<see cref="FilesTextureFiles.IsTextureFile" />), each member
///         listed under one, a bitmap file (<see cref="FilesBitmapFiles.IsBitmapFile" />), a video file
///         (<see cref="FilesVideoFiles.IsVideoFile" />), and an archive an Extract opens first
///         (<see cref="FilesTextureFiles.OpensForTextures" />), as BMT counts a checked archive. The other media join
///         as their extraction sections move into Assets (plan A.5 N4a and N5); until then their boxes still check,
///         as BMT's do for an asset it does not extract.
///     </para>
///     <para>
///         Use on the UI thread, where the Files tree adopts opened children. Once the source is retired the checks do
///         nothing and capture nothing.
///     </para>
/// </remarks>
internal sealed class FilesChecks
{
    private readonly BrowserSnapshot _snapshot;
    private Dictionary<AssetReference, BrowseNode> _exports = [];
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

    /// <summary>
    ///     How many checked nodes an export reads or opens first: texture files, texture members, bitmap files, video
    ///     files, and archives an Extract opens; 0 once retired.
    /// </summary>
    internal int CheckedCount => Usable()?.SelectedCount ?? 0;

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
    ///     The highest checked nodes: every checked node whose level is not checked whole, in tree order. An export
    ///     lists the archives under these before it captures what to read.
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
    ///     The texture files the checks export, captured now in tree order: each checked texture file, and the container
    ///     of each checked member, once. The texture exporters read a file whole, so a PSX or texture bank with only some
    ///     of its textures checked is exported whole, as the Textures view exported its checked containers. A texture
    ///     file checked whole that was opened as an archive (a GBA cart showing its carved levels) is exported as
    ///     itself, as the Textures view exported the cart, not also entry by entry; an entry checked alone is exported
    ///     alone. An archive an Extract did not open adds nothing.
    /// </summary>
    /// <returns>The files; empty when nothing exportable is checked or the source is retired.</returns>
    internal IReadOnlyList<BrowseNode> CaptureTextureFiles()
    {
        if (Usable() is not { } checks)
        {
            return [];
        }

        List<BrowseNode> files = [];
        HashSet<BrowseNode> seen = new(ReferenceEqualityComparer.Instance);
        foreach (var identity in checks.CaptureSelected(_snapshot))
        {
            var node = _exports[identity];
            var file = node.Kind == BrowseNodeKind.Member && node.Parent is { } container ? container : node;
            if (FilesTextureFiles.IsTextureFile(file) && !InTextureFileCheckedWhole(checks, file) && seen.Add(file))
            {
                files.Add(file);
            }
        }

        return files;
    }

    /// <summary>
    ///     The bitmap files the checks export, captured now in tree order, each once: every checked bitmap file,
    ///     however it was checked (alone, or under a checked folder or archive). An archive an Extract did not open adds
    ///     nothing.
    /// </summary>
    /// <returns>The files; empty when no bitmap file is checked or the source is retired.</returns>
    internal IReadOnlyList<BrowseNode> CaptureBitmapFiles()
    {
        if (Usable() is not { } checks)
        {
            return [];
        }

        List<BrowseNode> files = [];
        foreach (var identity in checks.CaptureSelected(_snapshot))
        {
            var node = _exports[identity];
            if (FilesBitmapFiles.IsBitmapFile(node))
            {
                files.Add(node);
            }
        }

        return files;
    }

    /// <summary>
    ///     The video files the checks export, captured now in tree order, each once: every checked video file,
    ///     however it was checked (alone, or under a checked folder or archive). An archive an Extract did not open
    ///     adds nothing.
    /// </summary>
    /// <returns>The files; empty when no video file is checked or the source is retired.</returns>
    internal IReadOnlyList<BrowseNode> CaptureVideoFiles()
    {
        if (Usable() is not { } checks)
        {
            return [];
        }

        List<BrowseNode> files = [];
        foreach (var identity in checks.CaptureSelected(_snapshot))
        {
            var node = _exports[identity];
            if (FilesVideoFiles.IsVideoFile(node))
            {
                files.Add(node);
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
    ///     Whether a node is read by an export: a texture file, a member listed under one, a bitmap file, a video
    ///     file, or an archive an Extract opens first (a .pre in an opened WAD, a DS cart in the opened folder), whose
    ///     entries take its check once listed.
    /// </summary>
    /// <param name="node">Any node.</param>
    /// <returns>True for a node that gets an export identity.</returns>
    private static bool IsExported(BrowseNode node) =>
        FilesTextureFiles.IsTextureFile(node) || FilesBitmapFiles.IsBitmapFile(node) ||
        FilesVideoFiles.IsVideoFile(node) || FilesTextureFiles.OpensForTextures(node) ||
        (node.Kind == BrowseNodeKind.Member && node.Parent is { } container &&
         FilesTextureFiles.IsTextureFile(container));

    /// <summary>Whether a file lies inside a texture file that is checked whole, and so is exported with it.</summary>
    /// <param name="checks">The current owner, which holds the file.</param>
    /// <param name="file">A captured texture file.</param>
    /// <returns>True when an ancestor is a texture file checked whole.</returns>
    private static bool InTextureFileCheckedWhole(AssetCheckSelection<BrowseNode> checks, BrowseNode file)
    {
        for (var ancestor = file.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (FilesTextureFiles.IsTextureFile(ancestor) && checks.GetState(ancestor) == true)
            {
                return true;
            }
        }

        return false;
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

        Dictionary<AssetReference, BrowseNode> exports = [];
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

        _exports = exports;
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
                "checks/" + exports.Count.ToString("D8", CultureInfo.InvariantCulture));
            exports.Add(identity, node);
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

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The current owner while its source is open.</summary>
    /// <returns>The owner, or null once retired.</returns>
    private AssetCheckSelection<BrowseNode>? Usable() =>
        _retired || _snapshot.CancellationToken.IsCancellationRequested ? null : Current;

    /// <summary>Forwards a committed change of the current owner.</summary>
    /// <param name="sender">The owner.</param>
    /// <param name="args">The changes.</param>
    private void OnOwnerChanged(object? sender, AssetChecksChangedEventArgs<BrowseNode> args)
    {
        if (ReferenceEquals(sender, Current))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
