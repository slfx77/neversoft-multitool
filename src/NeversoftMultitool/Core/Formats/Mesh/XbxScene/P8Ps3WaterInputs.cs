// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>The inputs bound by the retail Project 8 PS3 water technique 1.</summary>
internal sealed record P8Ps3WaterInputs(string Template, NextGenPs3MaterialInfo Shader,
    IReadOnlyList<string> PixelParameters, bool RequiresRippleTexture)
{
    internal const uint Water = 0x04CCEB25;
    internal const uint WaterCubeRefraction = 0x2858C985;
    internal const uint WaterCubeRefractionInteractive = 0x31DD1AE0;
    internal const string WaterNormal = "m_sampWaterNormal";
    internal const string NoisyNormal = "m_sampNoisyNormal";
    internal const string LerpMap = "m_sampLerpMap";
    internal const string EnvironmentCube = "m_sampPass0Cube";

    // MATL technique pixel-property slots, in scene record order. P8 binds the
    // velocity vectors here, unlike the later Proving Ground vertex bindings.
    private static readonly string[] WaterParameters =
    [
        "m_psSpecularPower", "m_WaterColor0", "m_WaterColor1", "m_psPass0SpecularColor",
        "m_normalMapBumpiness1", "m_Velocity1", "m_normalMapBumpiness2", "m_Velocity2",
        "m_normalMapOffsetScale", "m_envMapIntensity", "m_fresnelAmount", "m_fresnelPower", "m_indexOfRefraction"
    ];

    private static readonly string[] RefractionParameters =
    [
        "m_psSpecularPower", "m_WaterAlpha", "m_WaterColor0", "m_WaterColor1", "m_psPass0SpecularColor",
        "m_normalMapBumpiness1", "m_Velocity1", "RippleHeight", "m_normalMapBumpiness2", "m_Velocity2",
        "m_normalMapOffsetScale", "m_envMapIntensity", "m_fresnelAmount", "m_fresnelPower", "m_indexOfRefraction"
    ];

    internal uint CubeChecksum => Shader.TextureChecksums[3];

    internal static P8Ps3WaterInputs? From(XbxMaterial material)
    {
        if (material.P8Ps3Park is not
            { IsShortRecord: false, SamplerRoles: [WaterNormal, NoisyNormal, LerpMap, EnvironmentCube] } ||
            material.NextGenPs3 is not { RenderState: [1, ..], TextureChecksums: [not 0, not 0, not 0, not 0],
                VertexProperties: [] } shader || !shader.PixelProperties.All(IsFinite))
        {
            return null;
        }

        return (shader.ShaderChecksum, shader.PixelProperties.Count) switch
        {
            (Water, 13) => new("Water", shader, WaterParameters, false),
            (WaterCubeRefraction, 15) => new("WaterCubeRefraction", shader, RefractionParameters, true),
            (WaterCubeRefractionInteractive, 15) => new("WaterCubeRefractionInteractive", shader, RefractionParameters, true),
            _ => null
        };
    }

    private static bool IsFinite(Vector4 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W);
}
