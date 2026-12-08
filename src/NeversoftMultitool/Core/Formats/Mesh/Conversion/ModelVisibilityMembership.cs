// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Decides which nodes of a <see cref="ModelDocument" /> are shown when its visibility groups list their member
///     nodes (<see cref="ModelVisibilityGroup.MemberNodeIndices" />). A group without members is still a parse option
///     and takes no part here. The node rule is Shared's
///     <see cref="SceneLayerVisibility.ResolveLocal(ReadOnlySpan{int}, IReadOnlyList{IReadOnlyList{int}}, ReadOnlySpan{bool})" />:
///     a node listed by one or more groups is shown when any of them is on, an unlisted node follows its parent and
///     an unlisted root is shown. Content several groups share is listed by their cell
///     (<see cref="ModelVisibilityGroup.CellGroupIds" />), whose state is the AND of theirs. Holds no state beyond
///     its inputs.
/// </summary>
internal static class ModelVisibilityMembership
{
    /// <summary>Returns whether any of the document's groups lists the nodes it shows.</summary>
    /// <param name="document">The document to inspect.</param>
    /// <returns>True when at least one group carries member nodes.</returns>
    internal static bool HasMemberGroups(ModelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.VisibilityGroups.Exists(static group => group.MemberNodeIndices is not null);
    }

    /// <summary>
    ///     Returns every group's effective state. Without overrides it is the group's own
    ///     <see cref="ModelVisibilityGroup.IsEnabled" />. With overrides it is the override, else the group's
    ///     <see cref="ModelVisibilityGroup.DefaultEnabled" />, as <see cref="MeshImportRequest.VisibilityOverrides" />
    ///     is read, so the result matches the parse with the same overrides. Either is normalised within exclusive sets
    ///     by <see cref="ModelVisibilityExclusiveSets" />, then ANDed with the effective state of the group named by
    ///     <see cref="ModelVisibilityGroup.ParentGroupId" /> and of every group named by
    ///     <see cref="ModelVisibilityGroup.CellGroupIds" />.
    /// </summary>
    /// <param name="document">The document whose groups are resolved.</param>
    /// <param name="overrides">
    ///     The caller's states by group identifier, where a group without one takes its authored default; or null to
    ///     use the groups' own states.
    /// </param>
    /// <returns>The effective state of every group by identifier.</returns>
    /// <exception cref="InvalidDataException">
    ///     Two groups share an identifier, a group names a parent or cell group the document does not hold, or the
    ///     groups a state depends on form a cycle.
    /// </exception>
    internal static IReadOnlyDictionary<string, bool> ResolveStates(
        ModelDocument document,
        IReadOnlyDictionary<string, bool>? overrides)
    {
        ArgumentNullException.ThrowIfNull(document);
        var groups = document.VisibilityGroups;
        var indexById = new Dictionary<string, int>(groups.Count, StringComparer.Ordinal);
        var slots = new ModelVisibilityExclusiveSets.Slot[groups.Count];
        for (var index = 0; index < groups.Count; index++)
        {
            var group = groups[index];
            if (!indexById.TryAdd(group.Id, index))
            {
                throw new InvalidDataException($"Visibility group '{group.Id}' is listed twice.");
            }

            bool? requested = overrides is not null && overrides.TryGetValue(group.Id, out var selected)
                ? selected
                : null;
            slots[index] = new ModelVisibilityExclusiveSets.Slot(
                group.ExclusiveSetId,
                group.ExclusiveSetNeedsOne,
                group.DefaultEnabled,
                requested,
                overrides is null ? group.IsEnabled : group.DefaultEnabled);
        }

        var own = ModelVisibilityExclusiveSets.Select(slots);
        var effective = new bool?[groups.Count];
        var resolving = new bool[groups.Count];
        for (var index = 0; index < groups.Count; index++)
        {
            ResolveEffective(groups, indexById, own, effective, resolving, index);
        }

        var states = new Dictionary<string, bool>(groups.Count, StringComparer.Ordinal);
        for (var index = 0; index < groups.Count; index++)
        {
            states[groups[index].Id] = effective[index]!.Value;
        }

        return states;
    }

    /// <summary>Returns which nodes are shown under the given group states.</summary>
    /// <param name="document">The document whose nodes are resolved.</param>
    /// <param name="states">The effective state of every member group, as <see cref="ResolveStates" /> returns.</param>
    /// <returns>
    ///     One flag per <see cref="ModelDocument.Nodes" /> entry. Every flag is true for a document without member
    ///     groups.
    /// </returns>
    /// <exception cref="ArgumentException">A member group has no state, or a member index is out of range.</exception>
    internal static bool[] ShownNodes(ModelDocument document, IReadOnlyDictionary<string, bool> states)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(states);
        var members = new List<IReadOnlyList<int>>();
        var selected = new List<bool>();
        foreach (var group in document.VisibilityGroups)
        {
            if (group.MemberNodeIndices is not { } nodes)
            {
                continue;
            }

            if (!states.TryGetValue(group.Id, out var on))
            {
                throw new ArgumentException($"No state was given for visibility group '{group.Id}'.", nameof(states));
            }

            members.Add(nodes);
            selected.Add(on);
        }

        if (members.Count == 0)
        {
            var all = new bool[document.Nodes.Count];
            Array.Fill(all, true);
            return all;
        }

        return SceneLayerVisibility.ResolveLocal(NodeParents(document), members, selected.ToArray());
    }

    /// <summary>
    ///     Counts the triangles shown under the given states: each mesh once for every shown node that draws it, by
    ///     <see cref="ModelPrimitive.TriangleCount" />, as the GLB writer adds one instance for each shown node.
    ///     <see cref="ModelDocumentGeometryAdapter.FinalizeTriangleCount" /> instead sums every mesh once, drawn or
    ///     not; the two agree with every group on for a document whose meshes each have one node, as the PS1 writers
    ///     add a new mesh with each node.
    /// </summary>
    /// <param name="document">The document to count.</param>
    /// <param name="states">The effective state of every member group, as <see cref="ResolveStates" /> returns.</param>
    /// <returns>
    ///     The shown triangle count; a document without member groups returns its stored
    ///     <see cref="ModelDocument.TriangleCount" />.
    /// </returns>
    internal static int CountShownTriangles(ModelDocument document, IReadOnlyDictionary<string, bool> states)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!HasMemberGroups(document))
        {
            return document.TriangleCount;
        }

        var shown = ShownNodes(document, states);
        var triangles = 0;
        for (var nodeIndex = 0; nodeIndex < document.Nodes.Count; nodeIndex++)
        {
            if (shown[nodeIndex] &&
                document.Nodes[nodeIndex].MeshIndex is { } meshIndex &&
                (uint)meshIndex < (uint)document.Meshes.Count)
            {
                triangles += document.Meshes[meshIndex].Primitives.Sum(static primitive => primitive.TriangleCount);
            }
        }

        return triangles;
    }

    /// <summary>
    ///     Returns each node's parent: the node that first reaches it in the order the GLB writer walks the document
    ///     (scene roots, else every node, depth first, children in order). Nodes no root reaches become roots in index
    ///     order. A node reached twice keeps its first parent, so the result has no cycle.
    /// </summary>
    /// <param name="document">The document whose hierarchy is read.</param>
    /// <returns>One parent index per node, or -1 for a root.</returns>
    internal static int[] NodeParents(ModelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var count = document.Nodes.Count;
        var parents = new int[count];
        Array.Fill(parents, -1);
        var visited = new bool[count];
        var sceneRoots = document.Scenes.SelectMany(static scene => scene.RootNodeIndices);
        var stack = new Stack<(int Node, int Parent)>();
        foreach (var root in sceneRoots.Concat(Enumerable.Range(0, count)))
        {
            stack.Push((root, -1));
            while (stack.Count > 0)
            {
                var (node, parent) = stack.Pop();
                if ((uint)node >= (uint)count || visited[node])
                {
                    continue;
                }

                visited[node] = true;
                parents[node] = parent;
                var children = document.Nodes[node].ChildNodeIndices;
                for (var child = children.Count - 1; child >= 0; child--)
                {
                    stack.Push((children[child], node));
                }
            }
        }

        return parents;
    }

    /// <summary>
    ///     Resolves one group's effective state after the groups it depends on: its own state ANDed with the effective
    ///     state of its parent and of every group of its cell. The walk is only as deep as the groups nest.
    /// </summary>
    /// <exception cref="InvalidDataException">A named group is missing, or the groups depend on themselves.</exception>
    private static bool ResolveEffective(
        IReadOnlyList<ModelVisibilityGroup> groups,
        Dictionary<string, int> indexById,
        bool[] own,
        bool?[] effective,
        bool[] resolving,
        int index)
    {
        if (effective[index] is { } known)
        {
            return known;
        }

        var group = groups[index];
        if (resolving[index])
        {
            throw new InvalidDataException($"Visibility group '{group.Id}' sits inside itself.");
        }

        resolving[index] = true;
        var on = own[index];
        foreach (var containerId in Containers(group))
        {
            if (!indexById.TryGetValue(containerId, out var container))
            {
                throw new InvalidDataException(
                    $"Visibility group '{group.Id}' names group '{containerId}', which the document does not hold.");
            }

            // Every container is resolved, even after one is off, so a missing group or a cycle is always found.
            on &= ResolveEffective(groups, indexById, own, effective, resolving, container);
        }

        resolving[index] = false;
        effective[index] = on;
        return on;
    }

    /// <summary>Lists the groups one group's state depends on: its parent, then the groups of its cell in order.</summary>
    private static IEnumerable<string> Containers(ModelVisibilityGroup group)
    {
        if (group.ParentGroupId is { } parentId)
        {
            yield return parentId;
        }

        if (group.CellGroupIds is not { } cellGroupIds)
        {
            yield break;
        }

        foreach (var cellGroupId in cellGroupIds)
        {
            yield return cellGroupId;
        }
    }
}
