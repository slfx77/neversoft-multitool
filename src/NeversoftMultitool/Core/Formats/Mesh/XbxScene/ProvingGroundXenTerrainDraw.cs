// SPDX-License-Identifier: 0BSD
using System.Numerics;
using System.Text.Json.Nodes;
using Slfx77.Multitool.Core.Models;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.NextGenSceneBinary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Original Xbox 360 terrain draw addresses and material inputs to the retail queue key.</summary>
internal readonly record struct ProvingGroundXenTerrainDraw(int PhysicalIndex, int TraversalIndex,
    Vector3 SourceCenter, float SourceRadius, uint SourceFlags, byte MeshMode, byte OrderGroup, uint OrderBits,
    uint DistanceMode)
{
    internal const string ExtrasKey = "neversoftProvingGroundTerrainDraw";

    internal string ToSceneExtras() => SceneJson.Serialize(new JsonObject
    {
        [ExtrasKey] = new JsonObject
        {
            ["physicalIndex"] = PhysicalIndex,
            ["traversalIndex"] = TraversalIndex,
            ["sourceCenter"] = new JsonArray(SourceCenter.X, SourceCenter.Y, SourceCenter.Z),
            ["sourceRadius"] = SourceRadius,
            ["sourceFlags"] = SourceFlags,
            ["meshMode"] = MeshMode,
            ["orderGroup"] = OrderGroup,
            ["orderBits"] = OrderBits,
            ["distanceMode"] = DistanceMode
        }
    });

    internal static int[]? ReadTraversal(byte[] data, int scene, int meshTable, int meshCount,
        CancellationToken token)
    {
        // CScene +0x48 and +0x50 delimit the explicit traversal table. Its words
        // refer to physical SMesh indices even when a draw emits no model primitive.
        var start = scene + (long)ReadUInt32(data, scene + 0x48);
        var end = scene + (long)ReadUInt32(data, scene + 0x50);
        if (start < meshTable + (long)meshCount * SMeshRecordSize || end > data.Length ||
            end - start != (long)meshCount * sizeof(uint))
        {
            return null;
        }
        var ranks = new int[meshCount];
        Array.Fill(ranks, -1);
        for (var rank = 0; rank < ranks.Length; rank++)
        {
            token.ThrowIfCancellationRequested();
            var physical = ReadUInt32(data, (int)start + rank * sizeof(uint));
            if (physical >= ranks.Length || ranks[physical] >= 0)
            {
                return null;
            }
            ranks[physical] = rank;
        }
        return ranks;
    }
}
