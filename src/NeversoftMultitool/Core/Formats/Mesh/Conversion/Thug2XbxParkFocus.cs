// SPDX-License-Identifier: 0BSD
using System.Numerics;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Optional framing of authored main draws whose local script does not unconditionally kill a skater in water.</summary>
internal static class Thug2XbxParkFocus
{
    /// <summary>Measures the remaining indexed main geometry without modifying any draw, source or export.</summary>
    /// <param name="composed">The caller-owned THUG2 main/sky composition, possibly with a collision overlay.</param>
    /// <param name="nodeQb">The exact level's borrowed legacy NodeArray QB bytes.</param>
    /// <param name="scriptStem">The exact authored NodeArray prefix, independent of the display title.</param>
    /// <param name="token">Cancels interpretation and geometry traversal.</param>
    /// <returns>Finite world-space document bounds, or null when optional proof is absent or ambiguous.</returns>
    /// <exception cref="ArgumentNullException">An input is null.</exception>
    /// <exception cref="ArgumentException">The script stem is blank.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels the operation.</exception>
    /// <remarks>Time is linear in QB parsing, bounded template expansion, source sectors, graph and indexed corners.
    /// Temporary space is linear in QB tokens, sectors and graph. No input streams or decoded images are acquired.</remarks>
    internal static Bounds3? Measure(ModelDocument composed, byte[] nodeQb, string scriptStem, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(composed);
        ArgumentNullException.ThrowIfNull(nodeQb);
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptStem);
        token.ThrowIfCancellationRequested();
        if (composed.SourceKind != ModelSourceKind.XbxScene || composed.NativeSource is not XbxSceneNativeSource source
            || composed.NativeMetadata.OfType<Thug2XbxLevelCompositionMetadata>().Count() != 1
            || composed.Scenes.Count != 1 || composed.Skeletons.Count != 0 || composed.Animations.Count != 0)
        {
            return null;
        }
        var excluded = Thug2XbxParkFocusScripts.Read(nodeQb, scriptStem, token);
        if (excluded is null || excluded.Count == 0)
        {
            return null;
        }
        var sectors = new Dictionary<string, uint>(StringComparer.Ordinal);
        var checksums = new HashSet<uint>();
        foreach (var sector in source.Scene.Sectors)
        {
            token.ThrowIfCancellationRequested();
            if (!checksums.Add(sector.Checksum)
                || !sectors.TryAdd(XbxGeometryWriter.SectorMeshName(sector, "level__"), sector.Checksum))
            {
                return null;
            }
        }

        var visited = new bool[composed.Nodes.Count];
        var pending = new Stack<(int Index, Matrix4x4 Parent)>();
        foreach (var root in composed.Scenes[0].RootNodeIndices)
        {
            pending.Push((root, Matrix4x4.Identity));
        }
        var minimum = new Vector3(float.PositiveInfinity);
        var maximum = new Vector3(float.NegativeInfinity);
        var removed = false;
        var measured = false;
        while (pending.TryPop(out var item))
        {
            token.ThrowIfCancellationRequested();
            if ((uint)item.Index >= (uint)visited.Length || visited[item.Index])
            {
                return null;
            }
            visited[item.Index] = true;
            var node = composed.Nodes[item.Index];
            var world = node.Transform * item.Parent;
            foreach (var child in node.ChildNodeIndices)
            {
                pending.Push((child, world));
            }
            if (node.MeshIndex is not { } meshIndex)
            {
                continue;
            }
            if ((uint)meshIndex >= (uint)composed.Meshes.Count)
            {
                return null;
            }
            var mesh = composed.Meshes[meshIndex];
            // Only identities emitted from the retained main-sector table participate.
            // Sky and appended collision meshes have independent owners, even if spatially coincident.
            if (!sectors.TryGetValue(mesh.Name, out var checksum))
            {
                continue;
            }
            foreach (var primitive in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                if (primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>().Any())
                {
                    return null;
                }
                if (primitive.Indices.Length == 0)
                {
                    continue;
                }
                if (primitive.Topology != ModelPrimitiveTopology.Triangles || primitive.Indices.Length % 3 != 0
                    || primitive.Skin is not null || primitive.MorphTargets is { Count: > 0 })
                {
                    return null;
                }
                if (excluded.Contains(checksum))
                {
                    removed = true;
                    continue;
                }
                foreach (var index in primitive.Indices)
                {
                    token.ThrowIfCancellationRequested();
                    if ((uint)index >= (uint)primitive.Vertices.Length)
                    {
                        return null;
                    }
                    var position = Vector3.Transform(primitive.Vertices[index].Position, world);
                    if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
                    {
                        return null;
                    }
                    minimum = Vector3.Min(minimum, position);
                    maximum = Vector3.Max(maximum, position);
                    measured = true;
                }
            }
        }
        token.ThrowIfCancellationRequested();
        return removed && measured ? new Bounds3(minimum, maximum) : null;
    }
}
