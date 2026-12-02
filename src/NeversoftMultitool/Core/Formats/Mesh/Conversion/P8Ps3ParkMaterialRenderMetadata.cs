// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Preserves a retail park’s material and selected-technique inputs alongside the portable diffuse pass.</summary>
public sealed record P8Ps3ParkMaterialRenderMetadata(
    uint Checksum, P8Ps3ParkMaterialInfo Source, NextGenPs3MaterialInfo? Shader)
    : NativeRenderMetadata("p8_ps3_park_material")
{
    internal Dictionary<string, object?> ToDictionary()
    {
        var colorParameter = Shader is null ? null : P8Ps3ParkSamplerBindings.Pass0ColorParameter(Shader);
        return new()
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
    }
}
