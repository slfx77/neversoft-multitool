// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.P8Ps3WaterInputs;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record BlendP8Ps3Water(string MaterialChecksum, string ShaderChecksum, string Template,
    bool RequiresRippleTexture, List<BlendPs3Sampler> Samplers, Dictionary<string, float[]> Parameters,
    BlendP8Ps3WaterBasis? InspectionBasis)
{
    internal static void WriteMaterials(ZipArchive archive, ModelDocument document, List<BlendMaterialManifest> materials,
        CancellationToken token)
    {
        if (document.NativeSource is not XbxSceneNativeSource { IsP8Ps3Park: true, TextureProvider: { } textures } source)
        {
            return;
        }

        var images = new BlendPs3SourceImages(archive, "native-p8-ps3-water", textures);
        var used = document.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Select(static primitive => primitive.MaterialIndex).Distinct();
        foreach (var index in used)
        {
            token.ThrowIfCancellationRequested();
            if ((uint)index >= (uint)materials.Count || (uint)index >= (uint)source.Scene.Materials.Length ||
                document.Materials[index].NativeMetadata is not [P8Ps3ParkMaterialRenderMetadata material])
            {
                continue;
            }
            var original = source.Scene.Materials[index];
            if (material.Checksum != original.Checksum || From(original) is not { } water)
            {
                continue;
            }

            var binding = water.Shader.TextureChecksums;
            var samplers = new List<BlendPs3Sampler>
            {
                images.Write(WaterNormal, 1, binding[0]),
                images.Write(NoisyNormal, 2, binding[1]),
                images.Write(LerpMap, 0, binding[2])
            };
            samplers.AddRange(images.WriteCubemap(EnvironmentCube, 3, water.CubeChecksum, original.Ps3WaterReflection));

            var parameters = new Dictionary<string, float[]>(water.PixelParameters.Count);
            for (var i = 0; i < water.PixelParameters.Count; i++)
            {
                var vector = water.Shader.PixelProperties[i];
                parameters.Add(water.PixelParameters[i], [vector.X, vector.Y, vector.Z, vector.W]);
            }
            materials[index].P8Ps3Water = new(original.Checksum.ToString("X8"), water.Shader.ShaderChecksum.ToString("X8"),
                water.Template, water.RequiresRippleTexture, samplers, parameters,
                GetInspectionBasis(source, original.Checksum, water, samplers, parameters));
        }
    }

    private static BlendP8Ps3WaterBasis? GetInspectionBasis(XbxSceneNativeSource source, uint checksum,
        P8Ps3WaterInputs water, List<BlendPs3Sampler> samplers, Dictionary<string, float[]> parameters)
    {
        if (checksum != P8Ps3WaterBasis.Material || water.Shader.ShaderChecksum != Water ||
            parameters["m_envMapIntensity"][0] != 1f || samplers is not { Count: 9 } ||
            samplers.Any(static sampler => sampler.PngPath is null))
        {
            return null;
        }
        var draws = source.Scene.Sectors.SelectMany(static sector => sector.Meshes)
            .Where(mesh => mesh.MaterialChecksum == checksum).Take(2).ToArray();
        return draws is [{ P8Ps3WaterBasis: { } basis }]
            ? new(Components(basis.Normal), Components(basis.Binormal))
            : null;
    }

    private static float[] Components(Vector3 value) => [value.X, value.Y, value.Z];
}

internal sealed record BlendP8Ps3WaterBasis(float[] Normal, float[] Binormal);
