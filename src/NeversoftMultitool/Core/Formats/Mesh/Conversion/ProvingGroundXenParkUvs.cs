// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Projects the original Xbox material library's selected diffuse UVs for portable writers.</summary>
internal static class ProvingGroundXenParkUvs
{
    internal static (Vector2[] Diffuse, Vector2[]? Secondary) Select(XbxMesh mesh, XbxMaterial material)
    {
        var declarations = mesh.P8XenUvDeclarations.GetValueOrDefault();
        if (material.ProvingGroundDiffuseUv is not { } primary || primary is < 0 or > 7 ||
            (declarations & (2 << (primary * 2))) == 0 || !float.IsFinite(material.ProvingGroundDiffuseTiling))
        {
            throw new InvalidDataException("Xbox 360 diffuse sampler lacks its declared UV input.");
        }
        var source = primary == 0 ? ReadUv0(mesh) : GetExtraLane(mesh, primary);
        if (source is null || source.Length != mesh.Vertices.Length)
        {
            throw new InvalidDataException("Xbox 360 diffuse UV stream does not cover its vertices.");
        }
        var diffuse = Array.ConvertAll(source, uv => uv * material.ProvingGroundDiffuseTiling);
        if (!Array.TrueForAll(diffuse, IsFinite))
        {
            throw new InvalidDataException("Xbox 360 diffuse coordinates are nonfinite.");
        }
        if (primary != 0 && (declarations & 2) != 0)
        {
            return (diffuse, ReadUv0(mesh));
        }
        for (var index = 0; index < mesh.ExtraTexCoords.Length; index++)
        {
            var lane = mesh.ExtraTexCoords[index];
            if (index + 1 != primary && lane.Length == mesh.Vertices.Length && Array.TrueForAll(lane, IsFinite))
            {
                return (diffuse, lane);
            }
        }
        return (diffuse, null);
    }

    private static Vector2[] ReadUv0(XbxMesh mesh)
    {
        var coordinates = Array.ConvertAll(mesh.Vertices, static vertex => vertex.TexCoord);
        for (var index = 0; index < coordinates.Length; index++)
        {
            if (ProvingGroundBedroomUvs.IsUndefinedCorner(mesh.MaterialChecksum, coordinates.Length, mesh.FaceIndices.Length,
                    index, coordinates[index]))
            {
                // The other U values on these triangles are zero or the smallest half subnormal.
                coordinates[index].X = 0f;
            }
        }
        return coordinates;
    }

    private static Vector2[]? GetExtraLane(XbxMesh mesh, int lane) =>
        lane <= mesh.ExtraTexCoords.Length ? mesh.ExtraTexCoords[lane - 1] : null;

    private static bool IsFinite(Vector2 uv) => float.IsFinite(uv.X) && float.IsFinite(uv.Y);
}
