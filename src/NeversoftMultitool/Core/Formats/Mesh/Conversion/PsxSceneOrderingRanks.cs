// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Numbers a level's faces in the order the engine submits them to its ordering table.</summary>
/// <remarks>
///     A face's rank is its submission group's base plus its raw face ordinal, so one object's faces keep their disc
///     order across the meshes NMT splits them into. Groups are numbered by list (environment, objects, items, sky),
///     then object ordinal, then first node (placements of one object tie and take node order, as the creation order
///     at trigger nodes was not read). Sky layers are numbered in reverse registration order, so within the last
///     entry layer 0 is painted first and each layer's faces from its last to its first (findings B4).
/// </remarks>
internal static class PsxSceneOrderingRanks
{
    /// <summary>Gives every node its group's first rank and whether it is a background layer.</summary>
    /// <param name="document">The parsed level, or its subset.</param>
    /// <param name="native">The level's native source, with its ordering faces and node ranges.</param>
    /// <param name="token">Cancels the traversal.</param>
    /// <param name="count">The number of ranks given out.</param>
    /// <returns>Per node, its base rank and background flag; nodes without a mesh hold zero.</returns>
    internal static (int Base, bool Background)[] Bases(ModelDocument document, PsxNativeSource native,
        CancellationToken token, out int count)
    {
        var groups = new Dictionary<(PsxNodeRange? Range, int Node), Group>();
        for (var node = 0; node < document.Nodes.Count; node++)
        {
            token.ThrowIfCancellationRequested();
            if (document.Nodes[node].MeshIndex is not { } mesh || (uint)mesh >= (uint)document.Meshes.Count)
            {
                continue;
            }
            var primitives = document.Meshes[mesh].Primitives;
            var range = native.NodeMembership.Find(node);
            var layers = primitives.SelectMany(static primitive => primitive.NativeMetadata)
                .OfType<PsxSkyRenderMetadata>().Select(static layer => layer.LayerIndex).ToArray();
            var sky = range?.Kind == PsxNodeRangeKind.Sky || layers.Length != 0;
            var list = (sky, range) switch
            {
                (true, _) => PsxOrderingList.Sky,
                (_, { } member) => PsxOrderingFaces.ListOf(member),
                _ => PsxOrderingList.Objects
            };
            // A sky layer is a group of its own; any other node joins its range's group.
            (PsxNodeRange? Range, int Node) key = sky || range is null ? (null, node) : (range, -1);
            var order = sky
                ? ((int)list, -(layers.Length == 0 ? 0 : layers.Min()), -node)
                : ((int)list, range?.ObjectIndex ?? (range is null ? int.MaxValue : 0), range?.FirstNode ?? node);
            if (!groups.TryGetValue(key, out var group))
            {
                group = new Group(order, sky);
                groups.Add(key, group);
            }
            group.Nodes.Add(node);
            foreach (var primitive in primitives)
            {
                if (native.OrderingFaces.Find(primitive) is { RawFaces.Length: > 0 } faces)
                {
                    group.Extent = Math.Max(group.Extent, faces.RawFaces.Max() + 1);
                }
            }
        }
        var bases = new (int, bool)[document.Nodes.Count];
        var next = 0L;
        foreach (var group in groups.Values.OrderBy(static group => group.Order))
        {
            foreach (var node in group.Nodes)
            {
                bases[node] = ((int)Math.Min(next, int.MaxValue), group.Background);
            }
            next += group.Extent;
        }
        count = (int)Math.Min(next, int.MaxValue);
        return bases;
    }

    /// <summary>One submission group: its sort key, nodes and raw face extent.</summary>
    /// <param name="Order">List, object ordinal (or negated sky layer), then first node.</param>
    /// <param name="Background">Whether the group is a sky layer.</param>
    private sealed record Group((int List, int Object, int Node) Order, bool Background)
    {
        /// <summary>The group's nodes.</summary>
        internal List<int> Nodes { get; } = [];

        /// <summary>One past the largest raw face ordinal among the group's faces.</summary>
        internal int Extent { get; set; }
    }
}
