// SPDX-License-Identifier: 0BSD
using System.IO.Compression;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record BlendP8Ps3TerrainCoordinates(string Uv5Buffer, string Uv6Buffer);

internal sealed record BlendP8Ps3TerrainLighting(string MaterialChecksum, BlendPs3Sampler[] Samplers)
{
    internal static void WriteMaterials(ZipArchive archive, ModelDocument document, List<BlendMaterialManifest> materials)
    {
        if (document.NativeSource is not XbxSceneNativeSource { IsP8Ps3Park: true, TextureProvider: { } textures })
        {
            return;
        }

        var images = new BlendPs3SourceImages(archive, "native-p8-ps3-terrain", textures);
        var drawsByMaterial = document.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Where(draw => (uint)draw.MaterialIndex < (uint)materials.Count).GroupBy(static draw => draw.MaterialIndex);
        foreach (var draws in drawsByMaterial)
        {
            if (draws.First().P8Ps3TerrainLighting is not { } lighting ||
                !draws.All(draw => draw.P8Ps3TerrainLighting is { } other &&
                    other.Ambient == lighting.Ambient && other.Shadow == lighting.Shadow))
            {
                continue;
            }

            var source = document.Materials[draws.Key].NativeMetadata.OfType<P8Ps3ParkMaterialRenderMetadata>().SingleOrDefault();
            if (source is not null)
            {
                materials[draws.Key].P8Ps3TerrainLighting = new(source.Checksum.ToString("X8"),
                [
                    images.Write("m_sampAmbientMap", 1, lighting.Ambient, uvInput: 5),
                    images.Write("m_sampShadowMap", 2, lighting.Shadow, uvInput: 6)
                ]);
            }
        }
    }
}
