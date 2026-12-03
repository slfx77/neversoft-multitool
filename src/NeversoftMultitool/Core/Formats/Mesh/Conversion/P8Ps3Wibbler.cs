// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.P8Ps3ParkSamplerBindings;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Original diffuse and mask coordinates of the qualified Project 8 PS3 Wibbler draws.</summary>
internal sealed record P8Ps3Wibbler(Vector2[] DiffuseUvs, Vector2[] MaskUvs)
{
    internal readonly record struct Material(NextGenPs3MaterialInfo Shader, bool SourceAlpha, byte AlphaReference);

    internal static Material? FindMaterial(P8Ps3ParkMaterialInfo? source, NextGenPs3MaterialInfo? inputs)
    {
        if (source is not { IsShortRecord: false, SamplerRoles: [WibblerDiffuse, WibblerMask] } || inputs is not
            {
                ShaderChecksum: Wibbler,
                RenderState: [2, var flags, 0, var order, var blend, var packed, 0, 0, 0, 0, 0, 0],
                TextureChecksums: [not 0, not 0],
                PixelProperties: [],
                VertexProperties.Count: 8
            } || !inputs.VertexProperties.All(static value => float.IsFinite(value.X)))
        {
            return null;
        }

        // This is the same packed alpha-reference byte as the PS3 terrain coverage records.
        // Leave the additional low-state bits in other variants to a matching runtime trace.
        return (flags, order, blend, packed) switch
        {
            (5, 0, 0, 0x32020000) => new(inputs, SourceAlpha: false, AlphaReference: 50),
            (5, 0 or 0x40A00000 or 0x42480000, 3, 0x00020000) or
                (0xD, 0x437A0000, 3, 0x00020000) => new(inputs, SourceAlpha: true, AlphaReference: 0),
            (0xD, 0x43480000, 3, 0x01020000) => new(inputs, SourceAlpha: true, AlphaReference: 1),
            _ => null
        };
    }

    internal static P8Ps3Wibbler? Select(XbxMesh mesh, XbxMaterial material)
    {
        // 0x02A8 has no physical UV0. Technique 2 takes diffuse from UV1 and mask from UV2.
        if (mesh.P8Ps3UvDeclarations != 0x02A8 || FindMaterial(material.P8Ps3Park, material.NextGenPs3) is null ||
            mesh.ExtraTexCoords is not [var diffuse, var mask, ..] ||
            !CoversDraw(diffuse, mesh.Vertices.Length) || !CoversDraw(mask, mesh.Vertices.Length))
        {
            return null;
        }

        return new(diffuse, mask);
    }

    internal P8Ps3Wibbler CopyForModel(IReadOnlyList<int> corners) =>
        new(Copy(DiffuseUvs, corners), Copy(MaskUvs, corners));

    private static Vector2[] Copy(Vector2[] source, IReadOnlyList<int> corners)
    {
        var coordinates = new Vector2[corners.Count];
        for (var i = 0; i < coordinates.Length; i++)
        {
            coordinates[i] = XbxTriangleWriter.ToModelUv(source[corners[i]], sourceBottomUp: true);
        }
        return coordinates;
    }

    private static bool CoversDraw(Vector2[] lane, int vertexCount) => lane.Length == vertexCount &&
        Array.TrueForAll(lane, static uv => float.IsFinite(uv.X) && float.IsFinite(uv.Y));
}
