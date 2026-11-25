// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

internal static class Thps4PcMeshVertexPool
{
    // Each draw indexes a shared sector pool. Remap every attribute with exactly the same index table.
    internal static (XbxVertex[] Vertices, ushort[] Indices, Vector2[][] Uvs) Compact(
        XbxVertex[] source, ushort[] strip, Vector2[][] sourceUvs)
    {
        var remap = new Dictionary<ushort, ushort>();
        var indices = new ushort[strip.Length];
        for (var i = 0; i < strip.Length; i++)
        {
            var original = strip[i];
            if (!remap.TryGetValue(original, out var compact))
            {
                compact = checked((ushort)remap.Count);
                remap.Add(original, compact);
            }
            indices[i] = compact;
        }

        var vertices = new XbxVertex[remap.Count];
        var uvs = new Vector2[sourceUvs.Length][];
        for (var set = 0; set < uvs.Length; set++)
        {
            uvs[set] = new Vector2[remap.Count];
        }
        foreach (var (original, compact) in remap)
        {
            vertices[compact] = source[original];
            for (var set = 0; set < uvs.Length; set++)
            {
                uvs[set][compact] = sourceUvs[set][original];
            }
        }
        return (vertices, indices, uvs);
    }
}
