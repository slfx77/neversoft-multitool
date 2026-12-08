// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     What a writer emits of a <see cref="ModelDocument" /> under the document's own visibility group states
///     (<see cref="ModelVisibilityMembership" />). A document without member groups shows everything, and every
///     question below then answers true without reading the document.
/// </summary>
internal sealed class ModelShownContent
{
    private static readonly ModelShownContent Everything = new(null, null, null);

    /// <summary>One flag per node, or null when every node is shown.</summary>
    private readonly bool[]? _nodes;

    /// <summary>One flag per mesh: a shown node draws it. Null when every mesh is shown.</summary>
    private readonly bool[]? _meshes;

    /// <summary>The skeletons bound only by meshes no shown node draws. Null when none is hidden.</summary>
    private readonly HashSet<int>? _hiddenSkeletons;

    private ModelShownContent(bool[]? nodes, bool[]? meshes, HashSet<int>? hiddenSkeletons)
    {
        _nodes = nodes;
        _meshes = meshes;
        _hiddenSkeletons = hiddenSkeletons;
    }

    /// <summary>Whether the document has member groups, so a writer may leave content out.</summary>
    internal bool HasMembers => _nodes is not null;

    /// <summary>Reads the document's groups with their own <see cref="ModelVisibilityGroup.IsEnabled" /> states.</summary>
    /// <param name="document">The document a writer is about to emit.</param>
    /// <returns>The shown content; the same all-shown instance for every document without member groups.</returns>
    internal static ModelShownContent FromDocument(ModelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!ModelVisibilityMembership.HasMemberGroups(document))
        {
            return Everything;
        }

        var nodes = ModelVisibilityMembership.ShownNodes(
            document, ModelVisibilityMembership.ResolveStates(document, null));
        var drawn = new bool[document.Meshes.Count];
        var meshes = new bool[document.Meshes.Count];
        for (var nodeIndex = 0; nodeIndex < document.Nodes.Count; nodeIndex++)
        {
            if (document.Nodes[nodeIndex].MeshIndex is not { } meshIndex ||
                (uint)meshIndex >= (uint)document.Meshes.Count)
            {
                continue;
            }

            drawn[meshIndex] = true;
            meshes[meshIndex] |= nodes[nodeIndex];
        }

        var boundByDrawn = new HashSet<int>();
        var boundByShown = new HashSet<int>();
        for (var meshIndex = 0; meshIndex < document.Meshes.Count; meshIndex++)
        {
            if (!drawn[meshIndex])
            {
                continue;
            }

            foreach (var primitive in document.Meshes[meshIndex].Primitives)
            {
                if (primitive.Skin is not { } skin)
                {
                    continue;
                }

                boundByDrawn.Add(skin.SkeletonIndex);
                if (meshes[meshIndex])
                {
                    boundByShown.Add(skin.SkeletonIndex);
                }
            }
        }

        boundByDrawn.ExceptWith(boundByShown);
        return new ModelShownContent(nodes, meshes, boundByDrawn);
    }

    /// <summary>Returns whether the node's mesh is emitted. An index outside the document answers true.</summary>
    /// <param name="nodeIndex">An index into <see cref="ModelDocument.Nodes" />.</param>
    /// <returns>False only for a node the groups hide.</returns>
    internal bool IsNodeShown(int nodeIndex) =>
        _nodes is null || (uint)nodeIndex >= (uint)_nodes.Length || _nodes[nodeIndex];

    /// <summary>
    ///     Returns whether a shown node draws the mesh. With member groups, a mesh no node draws is not shown. An index
    ///     outside the document answers true.
    /// </summary>
    /// <param name="meshIndex">An index into <see cref="ModelDocument.Meshes" />.</param>
    /// <returns>False for a mesh that only hidden nodes, or no node, draw.</returns>
    internal bool IsMeshShown(int meshIndex) =>
        _meshes is null || (uint)meshIndex >= (uint)_meshes.Length || _meshes[meshIndex];

    /// <summary>
    ///     Returns whether the skeleton is emitted: false only for a skeleton that drawn meshes bind and no shown mesh
    ///     binds. A skeleton no drawn mesh binds (a camera rig or a bare skeleton) is shown.
    /// </summary>
    /// <param name="skeletonIndex">An index into <see cref="ModelDocument.Skeletons" />.</param>
    /// <returns>False for a skeleton that only hidden meshes use.</returns>
    internal bool IsSkeletonShown(int skeletonIndex) =>
        _hiddenSkeletons is null || !_hiddenSkeletons.Contains(skeletonIndex);
}
