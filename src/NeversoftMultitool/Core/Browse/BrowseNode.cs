// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Documents;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     One folder, archive or file of the Files tree, in the original structure of the opened source. Nodes are
///     compared by reference: two archive entries with the same path stay two nodes.
/// </summary>
/// <remarks>
///     A tree is built on a worker and then read on the UI thread. Children are set once, before the tree is
///     published. An archive opened later gets its children, and its kind when the open settles it, on the context
///     that reads the tree (the UI thread), before the archive is entered; its new descendants are complete before
///     they become reachable. Sorting happens on the worker (<see cref="Order" />); the reading thread only adopts.
/// </remarks>
internal sealed class BrowseNode
{
    private IReadOnlyList<BrowseNode> _children = [];
    private string? _levelName;

    /// <summary>Creates a node without children.</summary>
    /// <param name="name">The display name, one path segment.</param>
    /// <param name="path">The '/'-separated path from the source root; empty for the root.</param>
    /// <param name="classification">The kind, media and archive name from the name classifier.</param>
    /// <param name="size">The byte length the source listed, or null when it is unknown or the node is a folder.</param>
    /// <param name="parent">The containing level, or null for the root.</param>
    /// <param name="origin">Where the node's bytes come from.</param>
    /// <exception cref="ArgumentNullException">The name, path or origin is null.</exception>
    internal BrowseNode(string name, string path, BrowseClassification classification, long? size,
        BrowseNode? parent, BrowseOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(origin);
        Name = name;
        DisplayName = name;
        Path = path;
        Kind = classification.Kind;
        Media = classification.Media;
        HasArchiveName = classification.HasArchiveName;
        MemberProvider = classification.Members;
        Size = size;
        Parent = parent;
        Origin = origin;
    }

    /// <summary>The display name, one path segment.</summary>
    public string Name { get; }

    /// <summary>The '/'-separated path from the source root; empty for the root.</summary>
    public string Path { get; }

    /// <summary>
    ///     The in-game name the disc's executable gives this level file, or null. Set by
    ///     <see cref="BrowseLevelNames" /> on the worker that lists the node's level, before the level is published.
    /// </summary>
    public string? LevelName
    {
        get => _levelName;
        internal set
        {
            _levelName = value;
            DisplayName = value is null ? Name : PsxLevelName.Title(value, Name);
        }
    }

    /// <summary>The label of the node's rows: "In-game name (file)" for a named level file, else the name.</summary>
    public string DisplayName { get; private set; }

    /// <summary>What the node is; an open settles it: an archive that does not open becomes a file, a file
    ///     with an archive name that opens becomes an archive, and a file whose members are listed becomes a
    ///     container.</summary>
    public BrowseNodeKind Kind { get; internal set; }

    /// <summary>What the node holds, from its name.</summary>
    public BrowseMedia Media { get; internal set; }

    /// <summary>Whether the name is an archive name, even when a media rule made the node a file.</summary>
    public bool HasArchiveName { get; }

    /// <summary>The provider that lists the file's members when it is activated, or null when none claims its name.</summary>
    public IBrowseMemberProvider? MemberProvider { get; }

    /// <summary>The byte length the source listed, or null.</summary>
    public long? Size { get; }

    /// <summary>The containing level, or null for the root.</summary>
    public BrowseNode? Parent { get; }

    /// <summary>The children in display order: folders first, then natural name order; empty until loaded.</summary>
    public IReadOnlyList<BrowseNode> Children => _children;

    /// <summary>Number of members confirmed from the file's metadata without entering it.</summary>
    internal int? MemberCount { get; set; }

    /// <summary>Whether the children are known.</summary>
    public BrowseChildState ChildState { get; private set; }

    /// <summary>Why opening failed, when <see cref="ChildState" /> is Failed: a catalog expression or the error's own text.</summary>
    public DocumentText? FailureReason { get; private set; }

    /// <summary>Where the node's bytes come from.</summary>
    public BrowseOrigin Origin { get; }

    /// <summary>Whether the node is a folder, the only kind Include subfolders traverses.</summary>
    public bool IsFolder => Kind == BrowseNodeKind.Folder;

    /// <summary>Whether the node is a kind of level: a folder, an archive or a container.</summary>
    public bool IsEnterable => Kind is BrowseNodeKind.Folder or BrowseNodeKind.Archive or BrowseNodeKind.Container;

    /// <summary>Sorts and adopts the children once: folders first, then natural name order, equal names in listed order.</summary>
    /// <param name="children">The children in listed order; each one's parent is this node.</param>
    /// <exception cref="ArgumentNullException">The sequence is null.</exception>
    /// <exception cref="ArgumentException">A child is null or belongs to another node.</exception>
    internal void SetChildren(IEnumerable<BrowseNode> children)
    {
        ArgumentNullException.ThrowIfNull(children);
        var listed = children.ToArray();
        RequireOwnChildren(listed);
        Adopt(Order(listed));
    }

    /// <summary>
    ///     Adopts children already in display order without sorting them again, so a large level sorted on a worker
    ///     costs the reading thread only this check. The node keeps the array; the caller no longer changes it.
    /// </summary>
    /// <param name="ordered">The children as <see cref="Order" /> returns them; each one's parent is this node.</param>
    /// <exception cref="ArgumentNullException">The array is null.</exception>
    /// <exception cref="ArgumentException">A child is null or belongs to another node.</exception>
    internal void AdoptOrderedChildren(BrowseNode[] ordered)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        RequireOwnChildren(ordered);
        Adopt(ordered);
    }

    /// <summary>Children in display order: folders first, then natural name order, equal names in listed order.</summary>
    /// <param name="children">Children of one node in listed order; none is null.</param>
    /// <returns>A new array in display order.</returns>
    /// <exception cref="ArgumentNullException">The sequence is null.</exception>
    internal static BrowseNode[] Order(IEnumerable<BrowseNode> children)
    {
        ArgumentNullException.ThrowIfNull(children);
        return children
            .OrderBy(static child => child.IsFolder ? 0 : 1)
            .ThenBy(static child => child.Name, NaturalStringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    ///     Records an open in progress, a failed open, or an open given up (canceled) that can be tried again; a
    ///     failure keeps no children.
    /// </summary>
    /// <param name="state">Loading, Failed, or NotLoaded for an open given up.</param>
    /// <param name="reason">Why opening failed; required for Failed and ignored otherwise.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     The state is Loaded, which only <see cref="SetChildren" /> and <see cref="AdoptOrderedChildren" /> record.
    /// </exception>
    /// <exception cref="ArgumentNullException">A failure has no reason.</exception>
    internal void SetPending(BrowseChildState state, DocumentText? reason = null)
    {
        if (state is not (BrowseChildState.NotLoaded or BrowseChildState.Loading or BrowseChildState.Failed))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        if (state == BrowseChildState.Failed)
        {
            ArgumentNullException.ThrowIfNull(reason);
            _children = [];
        }

        ChildState = state;
        FailureReason = state == BrowseChildState.Failed ? reason : null;
    }

    /// <summary>Rejects a missing child or one that names another parent.</summary>
    /// <param name="children">The children to adopt.</param>
    /// <exception cref="ArgumentException">A child is null or belongs to another node.</exception>
    private void RequireOwnChildren(BrowseNode[] children)
    {
        foreach (var child in children)
        {
            if (child is null || !ReferenceEquals(child.Parent, this))
            {
                throw new ArgumentException("Every child must exist and name this node as its parent.", nameof(children));
            }
        }
    }

    /// <summary>Keeps checked children in display order and marks them known.</summary>
    /// <param name="ordered">The children in display order.</param>
    private void Adopt(BrowseNode[] ordered)
    {
        _children = ordered;
        ChildState = BrowseChildState.Loaded;
        FailureReason = null;
    }
}
