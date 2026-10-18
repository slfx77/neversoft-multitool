// SPDX-License-Identifier: 0BSD

using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Retains complete original BinMesh declarations without changing the established GLB triangle submission order.</summary>
internal static class DffExportSourceMetadata
{
    /// <summary>Copies original topology and atomic identities after source-complete DFF export admission.</summary>
    /// <param name="document">The admitted prepared source with unchanged original DFF declarations.</param>
    /// <param name="token">Cancels geometry, batch, index and atomic traversal before serialization.</param>
    /// <returns>Versioned source JSON when a BinMesh exists, otherwise null.</returns>
    /// <exception cref="InvalidCastException">The caller bypassed the DFF source-admission boundary.</exception>
    /// <exception cref="OperationCanceledException">Metadata preparation is canceled before publication.</exception>
    /// <remarks>The source batch/strip order is retained as data; ordinary GLB geometry keeps its existing prepared order.
    /// The caller separately refuses unrepresented plugins, incomplete topology and unsupported blended draw order.</remarks>
    internal static string? Create(ModelDocument document, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var source = ((RenderWareDffNativeSource)document.NativeSource!).Clump;
        var geometries = new JsonArray();
        for (var index = 0; index < source.Geometries.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            if (source.Geometries[index].SourceBinMesh is { } topology)
            {
                geometries.Add((JsonNode)new JsonObject
                {
                    ["geometryIndex"] = index,
                    ["binMesh"] = CopyTopology(topology, token)
                });
            }
        }
        if (geometries.Count == 0)
        {
            return null;
        }
        var atomics = new JsonArray();
        for (var index = 0; index < source.Atomics.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var atomic = source.Atomics[index];
            atomics.Add((JsonNode)new JsonObject
            {
                ["atomicIndex"] = index,
                ["frameIndex"] = atomic.FrameIndex,
                ["geometryIndex"] = atomic.GeometryIndex
            });
        }
        token.ThrowIfCancellationRequested();
        return SceneJson.Serialize(new JsonObject
        {
            ["neversoftRwDffSource"] = new JsonObject
            {
                ["version"] = 1,
                ["primitiveOrder"] = "prepared-geometry-material-order",
                ["geometries"] = geometries,
                ["atomics"] = atomics
            }
        });
    }

    /// <summary>Copies complete original list/strip batches, including source material slots and degenerate strip indices.</summary>
    /// <param name="topology">The parser-certified original BinMesh declaration.</param>
    /// <param name="token">Cancels every batch and source index before its owned JSON representation is returned.</param>
    /// <returns>Exact flag, total count and ordered batches without triangulating or reordering them.</returns>
    /// <exception cref="OperationCanceledException">A source batch or index copy is canceled.</exception>
    private static JsonObject CopyTopology(RwBinMesh topology, CancellationToken token)
    {
        var batches = new JsonArray();
        foreach (var batch in topology.Meshes)
        {
            token.ThrowIfCancellationRequested();
            var indices = new JsonArray();
            foreach (var index in batch.Indices)
            {
                token.ThrowIfCancellationRequested();
                indices.Add((JsonNode?)JsonValue.Create(index));
            }
            batches.Add((JsonNode)new JsonObject
            {
                ["materialIndex"] = batch.MaterialIndex,
                ["indices"] = indices
            });
        }
        return new JsonObject
        {
            ["flags"] = topology.Flags,
            ["totalIndexCount"] = topology.TotalIndexCount,
            ["meshes"] = batches
        };
    }
}
