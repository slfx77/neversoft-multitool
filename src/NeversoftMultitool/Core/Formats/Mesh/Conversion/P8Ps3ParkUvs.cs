// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Projects the active Cg diffuse coordinates and one other finite source set into the portable UV layout.</summary>
internal static class P8Ps3ParkUvs
{
    internal static bool IsUniformWhiteDiffuseCandidate(XbxMaterial material) => material is
    {
        Checksum: 0x29D52799,
        P8Ps3Park: { IsShortRecord: false, DiffuseUvSet: 0, DiffuseUvScale: 1f, SamplerRoles: ["m_sampPass0Diffuse"] },
        NextGenPs3:
        {
            ShaderChecksum: 0xA61354DB, DiffuseTextureIndex: 0, TextureChecksums: [0x281566A3],
            PixelProperties: [{ X: 1f, Y: 1f, Z: 1f, W: 1f }],
            RenderState: [1, 0x44, 0, 0, 0, 0x00020000, 0, 0, 0, 0, 0, 0]
        },
        Passes: [{ TextureChecksum: 0x281566A3 }]
    };

    internal static (Vector2[]? Diffuse, Vector2[]? Secondary) Select(XbxMesh mesh, XbxMaterial material)
    {
        var pg = mesh.ProvingGroundPs3UvDeclarations;
        if (!pg.HasValue && material.P8Ps3Park is null)
        {
            throw new InvalidDataException("PS3 park draw lacks its original material.");
        }
        var diffuseSet = pg.HasValue ? material.ProvingGroundDiffuseUv : material.P8Ps3Park!.DiffuseUvSet;
        var primary = diffuseSet ?? 0;
        var scale = pg.HasValue ? material.ProvingGroundDiffuseTiling : material.P8Ps3Park!.DiffuseUvScale;
        var declarations = pg.HasValue ? pg.Value << 1 : mesh.P8Ps3UvDeclarations.GetValueOrDefault();
        if (mesh.P8Ps3UvDeclarations == 0 && material.P8Ps3DiffuseIsUniformWhite && IsUniformWhiteDiffuseCandidate(material))
        {
            // The original draw has no UV stream. Every texel in the verified image and mip chain is white.
            return (null, null);
        }
        var hasUv0 = (declarations & 3) == 2;
        if (!float.IsFinite(scale) || primary is < 0 or > 7 ||
            (diffuseSet.HasValue && (declarations & (2 << (primary * 2))) == 0))
        {
            throw new InvalidDataException("PS3 diffuse sampler does not have its declared UV input.");
        }
        var source = primary == 0 ? ReadPbBridgeRepeatedUv(mesh, material) : mesh.ExtraTexCoords[primary - 1];
        if (source is not null && source.Length != mesh.Vertices.Length)
        {
            throw new InvalidDataException("PS3 diffuse UV stream does not cover its vertices.");
        }
        var diffuse = source is not null || scale != 1f ? new Vector2[mesh.Vertices.Length] : null;
        for (var i = 0; i < mesh.Vertices.Length; i++)
        {
            var uv = source is null ? mesh.Vertices[i].TexCoord : source[i];
            // Two Bedroom draws contain the same four half2 (7fff,3c00)
            // corners in both retail releases. Each incident triangle's other U values
            // are zero or one half subnormal. Keep the original NaN in the native mesh
            // and project this edge to U=0 for finite display/export coordinates.
            if (pg.HasValue && primary == 0 && uv.Y == 1f && float.IsNaN(uv.X) &&
                BitConverter.HalfToUInt16Bits((Half)uv.X) == 0x7FFF)
            {
                diffuse ??= Array.ConvertAll(mesh.Vertices, static vertex => vertex.TexCoord);
                uv.X = 0f;
            }
            uv *= scale;
            if (!IsFinite(uv))
            {
                throw new InvalidDataException("PS3 diffuse coordinates are nonfinite.");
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

    private static Vector2[]? ReadPbBridgeRepeatedUv(XbxMesh mesh, XbxMaterial material)
    {
        if (mesh.ProvingGroundPs3UvDeclarations != 0x0111 || material.Checksum != 0xA4C762B1 ||
            material.NextGenPs3?.ShaderChecksum != 0x35A9B5D3 || material.ProvingGroundDiffuseUv != 0 ||
            mesh.Vertices.Length != 12 || mesh.ExtraTexCoords is not [_, { Length: 12 } duplicate, _, _])
        {
            return null;
        }

        // Both retail releases store this same draw with a single FFFF/3C00 UV0 pair.
        // Authored UV2 repeats the other 11 pairs and supplies the missing U for the portable outputs.
        var hasMissingU = false;
        for (var i = 0; i < duplicate.Length; i++)
        {
            var original = mesh.Vertices[i].TexCoord;
            if (duplicate[i] != Vector2.UnitY || original.Y != duplicate[i].Y)
            {
                return null;
            }
            if (original.X != duplicate[i].X)
            {
                if (hasMissingU || !float.IsNaN(original.X) || BitConverter.HalfToUInt16Bits((Half)original.X) != 0xFFFF)
                {
                    return null;
                }
                hasMissingU = true;
            }
        }
        return hasMissingU ? duplicate : null;
    }

    private static bool IsFinite(Vector2 uv) => float.IsFinite(uv.X) && float.IsFinite(uv.Y);
}
