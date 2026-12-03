// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.P8Ps3ParkSamplerBindings;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record BlendP8Ps3WibblerCoordinates(string DiffuseBuffer, string MaskBuffer);

internal sealed record BlendP8Ps3Wibbler(float[] Parameters, BlendPs3Sampler Diffuse, BlendPs3Sampler Mask,
    bool SourceAlpha, byte AlphaReference)
{
    internal static void WriteMaterials(ZipArchive archive, ModelDocument document, List<BlendMaterialManifest> materials)
    {
        if (document.NativeSource is not XbxSceneNativeSource { IsP8Ps3Park: true, TextureProvider: { } textures })
        {
            return;
        }

        var images = new BlendPs3SourceImages(archive, "native-p8-ps3-wibbler", textures);
        var drawsByMaterial = document.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Where(draw => (uint)draw.MaterialIndex < (uint)materials.Count).GroupBy(static draw => draw.MaterialIndex);
        foreach (var draws in drawsByMaterial)
        {
            if (!draws.All(static draw => draw.P8Ps3Wibbler is not null) ||
                document.Materials[draws.Key].NativeMetadata is not [P8Ps3ParkMaterialRenderMetadata source] ||
                P8Ps3Wibbler.FindMaterial(source.Source, source.Shader) is not { } material)
            {
                continue;
            }

            var diffuse = images.Write(WibblerDiffuse, 0, material.Shader.TextureChecksums[0], uvInput: 1);
            var mask = images.Write(WibblerMask, 1, material.Shader.TextureChecksums[1], uvInput: 2);
            if (diffuse.PngPath is not null && mask.PngPath is not null)
            {
                materials[draws.Key].P8Ps3Wibbler = new(
                    material.Shader.VertexProperties.Select(static value => value.X).ToArray(), diffuse, mask,
                    material.SourceAlpha, material.AlphaReference);
            }
        }
    }
}
