// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Third and fourth original Wii texture coordinates in emitted vertex order.</summary>
internal sealed record WiiFourLayerUvs(Vector2[] Uv2, Vector2[] Uv3)
{
    internal static bool HasCompleteCoordinates(XbxMesh mesh) =>
        mesh.ExtraTexCoords is [var uv1, var uv2, var uv3] &&
        Array.TrueForAll(mesh.Vertices, static vertex => vertex.HasColor && IsFinite(vertex.TexCoord)) &&
        Covers(uv1, mesh.Vertices.Length) && Covers(uv2, mesh.Vertices.Length) && Covers(uv3, mesh.Vertices.Length);

    internal static WiiFourLayerUvs FromCorners(XbxMesh mesh, IReadOnlyList<int> corners)
    {
        var uv2 = new Vector2[corners.Count];
        var uv3 = new Vector2[corners.Count];
        for (var i = 0; i < corners.Count; i++)
        {
            uv2[i] = mesh.ExtraTexCoords[1][corners[i]];
            uv3[i] = mesh.ExtraTexCoords[2][corners[i]];
        }
        return new WiiFourLayerUvs(uv2, uv3);
    }

    internal void Validate(ModelPrimitive primitive)
    {
        var count = primitive.Vertices.Length;
        if (primitive.SecondaryTexCoords?.Length != count || Uv2.Length != count || Uv3.Length != count)
        {
            throw new InvalidDataException($"Wii primitive '{primitive.Name}' has incomplete texture coordinates.");
        }
    }

    private static bool Covers(Vector2[] lane, int count) => lane.Length == count && Array.TrueForAll(lane, IsFinite);
    private static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
}
