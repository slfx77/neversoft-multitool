// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Preserves a retail park’s material and selected-technique inputs alongside the portable diffuse pass.</summary>
public sealed record P8Ps3ParkMaterialRenderMetadata(
    uint Checksum, P8Ps3ParkMaterialInfo Source, NextGenPs3MaterialInfo? Shader)
    : NativeRenderMetadata("p8_ps3_park_material")
{
    internal bool UsesAdditiveInspection => Checksum == 0xF9067CA7 && !Source.IsShortRecord && Shader is
    {
        ShaderChecksum: 0xA61354DB,
        TextureChecksums: [0xE893F0D3],
        DiffuseTextureIndex: 0,
        RenderState: [1, 8, 0, 0x43760000, 1, 0, 0, 0, 0, 0, 0, 0]
    };

    // The original Decal T1 samples diffuse RGBA, applies m_psPass0Color, then
    // multiplies only RGB by vertex color (retail MATL at 0x110F7C–0x110FCC).
    internal (uint Texture, Vector4 Color, byte Reference)? Decal => Source is
    {
        IsShortRecord: false, DiffuseUvSet: 0, DiffuseUvScale: 1f, SamplerRoles: ["m_sampPass0Diffuse"]
    } && Shader is
    {
        ShaderChecksum: 0x2BE4DCB2, DiffuseTextureIndex: 0, TextureChecksums: [var texture],
        PixelProperties: [{ X: >= 0f and <= 1f, Y: >= 0f and <= 1f, Z: >= 0f and <= 1f, W: >= 0f and <= 1f } color],
        RenderState: [1, 4 or 5, 0, 0 or 0x40000000 or 0x40400000, 3, 0x03020300, 0, 0, 0, 0, 0, 0]
    } && texture != 0 ? (texture, color, 3) : null;

    internal Dictionary<string, object?> ToDictionary()
    {
        var decal = Decal;
        var colorParameter = decal.HasValue ? "m_psPass0Color" :
            Shader is null ? null : P8Ps3ParkSamplerBindings.Pass0ColorParameter(Shader);
        var fields = new Dictionary<string, object?>
        {
            ["kind"] = Kind,
            ["checksum"] = Checksum,
            ["shortRecord"] = Source.IsShortRecord,
            ["shaderChecksum"] = Shader?.ShaderChecksum,
            ["techniqueIndex"] = Shader?.RenderState[0],
            ["sourceTextureChecksums"] = Shader?.TextureChecksums.ToArray(),
            ["sourceSamplerRoles"] = Source.SamplerRoles.ToArray(),
            ["diffuseTextureIndex"] = Shader?.DiffuseTextureIndex,
            ["pass0ColorProjected"] = colorParameter is not null,
            ["pass0ColorParameter"] = colorParameter,
            ["diffuseUvSet"] = Source.DiffuseUvSet,
            ["diffuseUvScale"] = Source.DiffuseUvSet.HasValue ? Source.DiffuseUvScale : null,
            // Original byte order also preserves unclassified fields, float bit patterns and padding.
            ["recordBase64"] = Convert.ToBase64String(Source.Record.Span),
            ["propertyBlockBase64"] = Convert.ToBase64String(Source.PropertyBlock.Span)
        };
        if (UsesAdditiveInspection)
        {
            fields.Add("inspectionBlend", "source_alpha_additive");
        }
        if (decal is { } sourceOver)
        {
            fields.Add("inspectionBlend", "source_alpha");
            fields.Add("alphaReference", (int)sourceOver.Reference);
            fields.Add("rasterStateWord3", Shader!.RenderState[3]);
        }

        return fields;
    }
}
