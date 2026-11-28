// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Projects the active Cg diffuse coordinates and one other finite source set into the portable UV layout.</summary>
internal static class P8Ps3ParkUvs
{
    internal static (Vector2[]? Diffuse, Vector2[]? Secondary) Select(XbxMesh mesh, XbxMaterial material)
    {
        var shader = material.P8Ps3Park ?? throw new InvalidDataException("PS3 park draw lacks its original material.");
        var primary = shader.DiffuseUvSet ?? 0;
        var scale = shader.DiffuseUvScale;
        var declarations = mesh.P8Ps3UvDeclarations.GetValueOrDefault();
        var hasUv0 = (declarations & 3) == 2;
        if (!float.IsFinite(scale) || primary is < 0 or > 7 ||
            (shader.DiffuseUvSet.HasValue && (declarations & (2 << (primary * 2))) == 0))
        {
            throw new InvalidDataException("Project 8 PS3 diffuse sampler does not have its declared UV input.");
        }
        var source = primary == 0 ? null : mesh.ExtraTexCoords[primary - 1];
        if (source is not null && source.Length != mesh.Vertices.Length)
        {
            throw new InvalidDataException("Project 8 PS3 diffuse UV stream does not cover its vertices.");
        }
        var diffuse = primary != 0 || scale != 1f ? new Vector2[mesh.Vertices.Length] : null;
        for (var i = 0; i < mesh.Vertices.Length; i++)
        {
            var uv = (source is null ? mesh.Vertices[i].TexCoord : source[i]) * scale;
            if (!IsFinite(uv))
            {
                throw new InvalidDataException("Project 8 PS3 diffuse coordinates are nonfinite.");
            }
            if (diffuse is not null)
            {
                diffuse[i] = uv;
            }
        }

        // Retain UV0 when UV1 was promoted, otherwise the first other declared,
        // finite lane. Some unused original half2 lanes contain NaNs. They stay
        // on XbxMesh without entering portable encoders that require finite UVs.
        if (primary != 0 && hasUv0 && mesh.Vertices.All(static vertex => IsFinite(vertex.TexCoord)))
        {
            return (diffuse, Array.ConvertAll(mesh.Vertices, static vertex => vertex.TexCoord));
        }
        for (var i = 0; i < mesh.ExtraTexCoords.Length; i++)
        {
            var lane = mesh.ExtraTexCoords[i];
            if (i + 1 != primary && lane.Length == mesh.Vertices.Length && Array.TrueForAll(lane, IsFinite))
            {
                return (diffuse, lane);
            }
        }
        return (diffuse, null);
    }

    private static bool IsFinite(Vector2 uv) => float.IsFinite(uv.X) && float.IsFinite(uv.Y);
}
