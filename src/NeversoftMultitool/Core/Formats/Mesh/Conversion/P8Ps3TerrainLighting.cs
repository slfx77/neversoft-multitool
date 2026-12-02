// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Original Project 8 PS3 terrain texture bindings and their physical UV inputs.</summary>
internal sealed record P8Ps3TerrainLighting(uint Ambient, uint Shadow, Vector2[] Uv5, Vector2[] Uv6)
{
    internal static P8Ps3TerrainLighting? Select(XbxMesh mesh, XbxMaterial material)
    {
        const int lightingInputs = (2 << (5 * 2)) | (2 << (6 * 2));
        if (mesh.P8Ps3UvDeclarations is not { } declarations || (declarations & lightingInputs) != lightingInputs ||
            material.NextGenPs3 is not
            {
                ShaderChecksum: 0x961C0A84,
                RenderState: [15, ..],
                TextureChecksums: [_, var ambient, var shadow]
            } || ambient == 0 || shadow == 0 ||
            mesh.ExtraTexCoords is not [_, _, _, _, var uv5, var uv6, ..] ||
            !CoversDraw(uv5) || !CoversDraw(uv6))
        {
            return null;
        }

        // The vertex program copies physical UV5 and UV6 to the ambient and shadow samplers.
        return new(ambient, shadow, uv5, uv6);

        bool CoversDraw(Vector2[] lane) => lane.Length == mesh.Vertices.Length &&
            Array.TrueForAll(lane, static uv => float.IsFinite(uv.X) && float.IsFinite(uv.Y));
    }

    internal P8Ps3TerrainLighting CopyForModel(IReadOnlyList<int> corners) =>
        this with { Uv5 = Copy(Uv5, corners), Uv6 = Copy(Uv6, corners) };

    private static Vector2[] Copy(Vector2[] lane, IReadOnlyList<int> corners)
    {
        var coordinates = new Vector2[corners.Count];
        for (var i = 0; i < coordinates.Length; i++)
        {
            coordinates[i] = XbxTriangleWriter.ToModelUv(lane[corners[i]], sourceBottomUp: true);
        }
        return coordinates;
    }
}
