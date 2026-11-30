// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record BlendWaterSampler(string Name, int TextureUnit, string Checksum, string? Face, string? PngPath);

internal sealed record BlendProvingGroundWater(string MaterialChecksum, List<BlendWaterSampler> Samplers,
    Dictionary<string, float[]> Parameters)
{
    private static readonly string[] CubeFaces = ["+X", "-X", "+Y", "-Y", "+Z", "-Z"];

    internal static BlendProvingGroundWater Write(ZipArchive archive, int materialIndex, ProvingGroundPs3WaterSource source)
    {
        var inputs = source.Inputs;
        var samplers = new List<BlendWaterSampler>();
        var directory = $"native-water/{materialIndex:D4}";
        var saved = new Dictionary<uint, string?>();
        AddImage("m_sampLerpMap", inputs.LerpMap);
        AddImage("m_sampWaterNormal", inputs.WaterNormal);
        AddImage("m_sampNoisyNormal", inputs.NoisyNormal);

        var cubeSlot = inputs.EnvironmentCube;
        if (source.Cube is { ChannelRemap: 0xAAE4 } cube && cube.Checksum == cubeSlot.Checksum)
        {
            for (var face = 0; face < CubeFaces.Length; face++)
            {
                var rgba = DxtDecoder.DecodeDxt1(cube.GetFace(face).Span, cube.Size, cube.Size);
                var path = $"{directory}/{cube.Checksum:X8}-{face}.png";
                Save(path, ImageWriter.WritePngToMemory(cube.Size, cube.Size, rgba));
                samplers.Add(new("m_sampPass0Cube", cubeSlot.TextureUnit, cube.Checksum.ToString("X8"), CubeFaces[face], path));
            }
        }
        else
        {
            samplers.Add(new("m_sampPass0Cube", cubeSlot.TextureUnit, cubeSlot.Checksum.ToString("X8"), null, null));
        }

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
            if (!saved.TryGetValue(slot.Checksum, out var path))
            {
                path = null;
                if (source.Textures?.Invoke(slot.Checksum) is { Length: > 0 } png)
                {
                    path = $"{directory}/{slot.Checksum:X8}.png";
                    Save(path, png);
                }
                saved.Add(slot.Checksum, path);
            }
            samplers.Add(new(role, slot.TextureUnit, slot.Checksum.ToString("X8"), null, path));
        }

        void Save(string path, byte[] png)
        {
            using var stream = archive.CreateEntry(path, CompressionLevel.NoCompression).Open();
            stream.Write(png);
        }
    }

    private static float[] Components(Vector4 value) => [value.X, value.Y, value.Z, value.W];
}
