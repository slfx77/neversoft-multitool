// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record BlendProvingGroundWater(string MaterialChecksum, List<BlendPs3Sampler> Samplers,
    Dictionary<string, float[]> Parameters)
{
    internal static BlendProvingGroundWater Write(ZipArchive archive, int materialIndex, ProvingGroundPs3WaterSource source)
    {
        var inputs = source.Inputs;
        var samplers = new List<BlendPs3Sampler>();
        var directory = $"native-water/{materialIndex:D4}";
        var images = new BlendPs3SourceImages(archive, directory, source.Textures);
        AddImage("m_sampLerpMap", inputs.LerpMap);
        AddImage("m_sampWaterNormal", inputs.WaterNormal);
        AddImage("m_sampNoisyNormal", inputs.NoisyNormal);

        var cubeSlot = inputs.EnvironmentCube;
        samplers.AddRange(images.WriteCubemap("m_sampPass0Cube", cubeSlot.TextureUnit, cubeSlot.Checksum, source.Cube));

        return new(source.MaterialChecksum.ToString("X8"), samplers, new()
        {
            ["m_Velocity1"] = Components(inputs.Velocity1), ["m_Velocity2"] = Components(inputs.Velocity2),
            ["m_psSpecularPower"] = [inputs.SpecularPower], ["m_WaterAlpha"] = [inputs.WaterAlpha],
            ["m_WaterColor0"] = Components(inputs.WaterColor0), ["m_WaterColor1"] = Components(inputs.WaterColor1),
            ["m_psPass0SpecularColor"] = Components(inputs.SpecularColor),
            ["m_normalMapBumpiness1"] = [inputs.NormalBumpiness1], ["m_normalMapBumpiness2"] = [inputs.NormalBumpiness2],
            ["m_normalMapOffsetScale"] = [inputs.NormalOffsetScale], ["m_envMapIntensity"] = [inputs.EnvironmentIntensity],
            ["m_fresnelAmount"] = [inputs.FresnelAmount], ["m_fresnelPower"] = [inputs.FresnelPower],
            ["m_indexOfRefraction"] = [inputs.IndexOfRefraction],
            ["m_ProcedureNormalmapBumpiness"] = [inputs.ProceduralNormalBumpiness]
        });

        void AddImage(string role, ProvingGroundPs3WaterInputs.Sampler slot)
        {
            samplers.Add(images.Write(role, slot.TextureUnit, slot.Checksum));
        }
    }

    private static float[] Components(Vector4 value) => [value.X, value.Y, value.Z, value.W];
}
