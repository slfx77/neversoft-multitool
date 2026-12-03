// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The extra diffuse passes of SkinShader_VertexColor_Pass1_Pass2_Pass3.</summary>
internal sealed record ProvingGroundPs3SkinLayers(uint MaterialChecksum, ProvingGroundPs3SkinLayers.Layer[] Samplers,
    MeshChecksumTextureResolver? Textures, float? Pass3Tiling)
{
    internal sealed record Layer(string Name, int TextureUnit, int UvInput, uint Checksum);

    internal static ProvingGroundPs3SkinLayers? From(XbxMaterial material, MeshChecksumTextureResolver? textures)
    {
        if (material.NextGenPs3 is not
            {
                ShaderChecksum: ProvingGroundSkinMaterials.LayeredSkinShader,
                DiffuseTextureIndex: 1,
                ProvingGroundAlphaReference: not null,
                TextureChecksums: { Count: 6 } keys
            } inputs)
        {
            return null;
        }

        // The retail MATL sampler properties give the texture slots and UVIn values.
        // The matching fragment program binds these three slots to TEXUNIT3, 4 and 5.
        // The retail Tony torso record owns m_psPass3Tiling in pixel vector 12.
        float? pass3Tiling = null;
        if (material.Checksum == 0x15AA8666 && keys[5] == 0x38325D62 &&
            inputs.RenderState is [0, 0x47, 0, 0, 0, 0] && inputs.PixelProperties.Count == 13 &&
            inputs.PixelProperties[12] is { X: 15f, Y: 0f, Z: 0f, W: 0f } tiling)
        {
            pass3Tiling = tiling.X;
        }
        return new(material.Checksum, [
            new("m_sampPass1Diffuse", 3, 3, keys[3]),
            new("m_sampPass2Diffuse", 4, 4, keys[4]),
            new("m_sampPass3Diffuse", 5, 0, keys[5])
        ], textures, pass3Tiling);
    }
}

internal sealed record BlendProvingGroundSkinLayers(string MaterialChecksum, List<BlendPs3Sampler> Samplers,
    float? Pass3Tiling)
{
    internal static BlendProvingGroundSkinLayers Write(ZipArchive archive, int materialIndex, ProvingGroundPs3SkinLayers source)
    {
        var images = new BlendPs3SourceImages(archive, $"native-skin/{materialIndex:D4}", source.Textures);
        return new(source.MaterialChecksum.ToString("X8"),
            source.Samplers.Select(s => images.Write(s.Name, s.TextureUnit, s.Checksum, s.UvInput)).ToList(), source.Pass3Tiling);
    }
}
