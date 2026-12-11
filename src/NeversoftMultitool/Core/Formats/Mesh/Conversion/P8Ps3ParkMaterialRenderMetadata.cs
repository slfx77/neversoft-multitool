// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Preserves a retail park’s material and selected-technique inputs alongside the portable diffuse pass.</summary>
public sealed record P8Ps3ParkMaterialRenderMetadata(
    uint Checksum, P8Ps3ParkMaterialInfo Source, NextGenPs3MaterialInfo? Shader)
    : NativeRenderMetadata("p8_ps3_park_material")
{
    internal bool UsesAdditiveInspection => !Source.IsShortRecord && Shader is
    {
        ShaderChecksum: 0xA61354DB,
        TextureChecksums: [var texture],
        DiffuseTextureIndex: 0
    } shader && (Checksum, texture) switch
    {
        (0xF9067CA7, 0xE893F0D3) => shader.RenderState is [1, 8, 0, 0x43760000, 1, 0, 0, 0, 0, 0, 0, 0],
        // The five lamp quads share the cones' blend value. Their diffuse alpha,
        // vertex alpha and shader alpha multiplier are one, above the stored 50/255 reference.
        (0xB6541A1D, 0x636679FA) => shader.PixelProperties is [{ X: 1f, Y: 1f, Z: 1f, W: 1f }] &&
                                  shader.RenderState is [1, 0, 0, 0, 1, 0x32000000, 0, 0, 0, 0, 0, 0],
        _ => false
    };

    // The original Decal T1 samples diffuse RGBA, applies m_psPass0Color, then
    // multiplies only RGB by vertex color (retail MATL at 0x110F7C–0x110FCC).
    internal (uint Texture, Vector4 Color, byte Reference, ModelAlphaMode Mode)? Decal
    {
        get
        {
            if (Source is not
                {
                    IsShortRecord: false, DiffuseUvSet: 0, DiffuseUvScale: 1f, SamplerRoles: ["m_sampPass0Diffuse"]
                } || Shader is not
                {
                    ShaderChecksum: 0x2BE4DCB2, DiffuseTextureIndex: 0, TextureChecksums: [var texture],
                    PixelProperties: [{ X: >= 0f and <= 1f, Y: >= 0f and <= 1f, Z: >= 0f and <= 1f, W: >= 0f and <= 1f } color],
                    RenderState: [1, var flags, var word2, var word3, var blend, var packed, 0, 0, 0, 0, 0, 0]
                } || texture == 0)
            {
                return null;
            }

            // BLUS30011 reads blend mode at +0x30 and the reference byte at +0x34.
            ModelAlphaMode? mode = (flags, word2, word3, blend, packed) switch
            {
                (4 or 5, 0, 0 or 0x40000000 or 0x40400000, 3, 0x03020300) => ModelAlphaMode.Blend,
                (13, 0x52F958E8, 0, 0, 0x0F020000) => ModelAlphaMode.Mask,
                (13, 0x52F958E8, 0x40400000, 3, 0x37020000) => ModelAlphaMode.Blend,
                _ => null
            };
            return mode is { } alpha ? (texture, color, (byte)(packed >> 24), alpha) : null;
        }
    }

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
            // BLUS30011 mode 1 adds source-alpha RGB and replaces framebuffer alpha.
            // These source states are independent of the portable additive preview.
            var state = Shader!.RenderState;
            fields.Add("inspectionBlend", "source_alpha_additive");
            fields.Add("alphaReference", (int)(state[5] >> 24));
            fields.Add("alphaComparison", "greater");
            fields.Add("rsxSourceBlendFactors", 0x00010302);
            fields.Add("rsxDestinationBlendFactors", 0x00000001);
            fields.Add("rsxBlendEquations", 0x80068006u);
            fields.Add("depthTest", true);
            fields.Add("depthWrite", true);
            fields.Add("depthComparison", "less_equal");
            fields.Add("authoredSortOrder", BitConverter.UInt32BitsToSingle(state[3]));
        }
        if (decal is { } coverage)
        {
            if (coverage.Mode == ModelAlphaMode.Blend)
            {
                fields.Add("inspectionBlend", "source_alpha");
            }
            fields.Add("alphaReference", (int)coverage.Reference);
            fields.Add("alphaComparison", "greater");
            fields.Add("rasterStateWord3", Shader!.RenderState[3]);
        }

        return fields;
    }
}
