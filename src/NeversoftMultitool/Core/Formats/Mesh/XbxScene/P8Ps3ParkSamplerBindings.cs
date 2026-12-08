// SPDX-License-Identifier: 0BSD
using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Numerics;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.P8Ps3WaterInputs;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
/// Source-slot to Cg parameter bindings for the retail techniques selected by supported Project 8 PS3 parks.
/// A technique number belongs to its shader. The original property block selects it in its first state word.
/// </summary>
internal static class P8Ps3ParkSamplerBindings
{
    private const uint Decal = 0x2BE4DCB2;
    private const uint DiffuseSpecTerrain3 = 0xB4593E1B;
    private const uint DiffuseTerrain3 = 0x961C0A84;
    private const uint NormalMapEnvMap3 = 0xDAC6AFD3;
    private const uint NormalMapTerrainPoster4 = 0xD7C38057;
    private const uint NormalMapTerrain3 = 0x52F1394B;
    private const uint NormalMapTerrain4 = 0xE0D1E55B;
    private const uint NormalMapSeparateChannels = 0x43A2DD72;
    private const uint NormalMapPropSeparateChannels = 0x26F5778B;
    private const uint NormalMapProp4 = 0x9924AC78;
    private const uint NormalMapRoad3 = 0xF465AF9C;
    private const uint EnvironmentMap = 0x9A2DAAE0;
    private const uint VertexColorOnly = 0xA61354DB;
    internal const uint Wibbler = 0x0FC2292C;

    private const string NormalSampler = "m_NormalSampler";
    private const string SpecularSampler = "m_SpecularSampler";
    private const string TopSampler = "m_TopSampler";
    private const string AmbientMap = "m_sampAmbientMap";
    private const string Pass0Cube = "m_sampPass0Cube";
    private const string Pass0Diffuse = "m_sampPass0Diffuse";
    private const string Pass0Mask = "m_sampPass0Mask";
    private const string Pass0Normal = "m_sampPass0Normal";
    private const string Pass0Spec = "m_sampPass0Spec";
    private const string Pass1Diffuse = "m_sampPass1Diffuse";
    private const string Pass1Mask = "m_sampPass1Mask";
    private const string Pass1Normal = "m_sampPass1Normal";
    private const string Pass1Spec = "m_sampPass1Spec";
    private const string Pass2Diffuse = "m_sampPass2Diffuse";
    private const string Pass2Mask = "m_sampPass2Mask";
    private const string Pass3Diffuse = "m_sampPass3Diffuse";
    private const string Pass3Mask = "m_sampPass3Mask";
    private const string ShadowMap = "m_sampShadowMap";
    internal const string WibblerDiffuse = "m_sampPassWibbleDiffuse";
    internal const string WibblerMask = "m_sampPassWibbleMask";

    // The MATL technique sampler binding stores the RSX unit at +0 and the scene texture slot at +8.
    // Order by the scene slot, including ambient, shadow, normal and specular roles retained for authoring.
    private static readonly FrozenDictionary<(uint Shader, uint Technique), IReadOnlyList<string>> Techniques =
        new Dictionary<(uint, uint), IReadOnlyList<string>>
        {
            [(Decal, 1)] = Slots(Pass0Diffuse),
            [(NormalMapPropSeparateChannels, 6)] = Slots(TopSampler),
            [(DiffuseSpecTerrain3, 2)] =
                Slots(Pass0Diffuse, Pass0Spec, Pass1Diffuse, Pass1Spec, Pass1Mask, AmbientMap, ShadowMap),
            [(DiffuseSpecTerrain3, 7)] = Slots(Pass0Diffuse, Pass0Spec, Pass2Diffuse, Pass2Mask, AmbientMap, ShadowMap),
            [(DiffuseSpecTerrain3, 8)] = Slots(Pass0Diffuse, Pass0Spec, AmbientMap, ShadowMap),
            [(DiffuseSpecTerrain3, 11)] =
                Slots(Pass0Diffuse, Pass0Spec, Pass1Diffuse, Pass1Spec, Pass1Mask, Pass2Diffuse, Pass2Mask, AmbientMap, ShadowMap),
            [(DiffuseSpecTerrain3, 14)] =
                Slots(Pass0Diffuse, Pass0Spec, Pass1Diffuse, Pass1Spec, Pass1Mask, AmbientMap, ShadowMap),
            [(DiffuseSpecTerrain3, 15)] = Slots(Pass0Diffuse, Pass0Spec, AmbientMap, ShadowMap),
            [(DiffuseTerrain3, 2)] = Slots(Pass0Diffuse, Pass1Diffuse, Pass1Mask, AmbientMap, ShadowMap),
            [(DiffuseTerrain3, 4)] = Slots(Pass1Diffuse, Pass1Mask, Pass2Diffuse, Pass2Mask, AmbientMap, ShadowMap),
            [(DiffuseTerrain3, 7)] = Slots(Pass0Diffuse, Pass2Diffuse, Pass2Mask, AmbientMap, ShadowMap),
            [(DiffuseTerrain3, 8)] = Slots(Pass0Diffuse, AmbientMap, ShadowMap),
            [(DiffuseTerrain3, 9)] = Slots(Pass1Diffuse, Pass1Mask, Pass2Diffuse, Pass2Mask, AmbientMap, ShadowMap),
            [(DiffuseTerrain3, 11)] =
                Slots(Pass0Diffuse, Pass1Diffuse, Pass1Mask, Pass2Diffuse, Pass2Mask, AmbientMap, ShadowMap),
            [(DiffuseTerrain3, 12)] = Slots(Pass1Diffuse, Pass1Mask, AmbientMap, ShadowMap),
            [(DiffuseTerrain3, 15)] = Slots(Pass0Diffuse, AmbientMap, ShadowMap),
            [(NormalMapEnvMap3, 1)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass0Cube, Pass0Mask, Pass1Diffuse, Pass1Normal,
                    Pass1Spec, Pass1Mask, AmbientMap, ShadowMap),
            [(NormalMapEnvMap3, 2)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass0Cube, Pass0Mask, AmbientMap, ShadowMap),
            [(NormalMapEnvMap3, 4)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass0Cube, Pass0Mask, Pass1Diffuse, Pass1Normal,
                    Pass1Spec, Pass1Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrainPoster4, 3)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrainPoster4, 4)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Mask, Pass2Diffuse, Pass2Mask,
                    AmbientMap, ShadowMap),
            [(NormalMapTerrainPoster4, 6)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Mask, Pass2Diffuse, Pass2Mask,
                    Pass3Diffuse, Pass3Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrainPoster4, 13)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Mask, Pass2Diffuse, Pass2Mask,
                    AmbientMap, ShadowMap),
            [(NormalMapTerrainPoster4, 14)] = Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, AmbientMap, ShadowMap),
            [(NormalMapTerrain3, 1)] = Slots(Pass1Diffuse, Pass1Normal, Pass1Spec, Pass1Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrain3, 2)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Normal, Pass1Spec, Pass1Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrain3, 3)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass2Diffuse, Pass2Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrain3, 4)] =
                Slots(Pass1Diffuse, Pass1Normal, Pass1Spec, Pass1Mask, Pass2Diffuse, Pass2Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrain3, 7)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass2Diffuse, Pass2Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrain3, 8)] = Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, AmbientMap, ShadowMap),
            [(NormalMapTerrain3, 11)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Normal, Pass1Spec, Pass1Mask, Pass2Diffuse, Pass2Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrain3, 12)] = Slots(Pass1Diffuse, Pass1Normal, Pass1Spec, Pass1Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrain3, 15)] = Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, AmbientMap, ShadowMap),
            [(NormalMapTerrain4, 1)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass3Diffuse, Pass3Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrain4, 3)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrain4, 4)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Mask, Pass2Diffuse, Pass2Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrain4, 6)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Mask, Pass2Diffuse, Pass2Mask, Pass3Diffuse, Pass3Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrain4, 7)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Mask, Pass3Diffuse, Pass3Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrain4, 8)] = Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, AmbientMap, ShadowMap),
            [(NormalMapTerrain4, 10)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Mask, Pass2Diffuse, Pass2Mask,
                    Pass3Diffuse, Pass3Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrain4, 12)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass2Diffuse, Pass2Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrain4, 13)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Mask, Pass2Diffuse, Pass2Mask,
                    AmbientMap, ShadowMap),
            [(NormalMapTerrain4, 14)] = Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, AmbientMap, ShadowMap),
            [(NormalMapTerrain4, 15)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Mask, AmbientMap, ShadowMap),
            [(NormalMapTerrain4, 16)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass2Diffuse, Pass2Mask, AmbientMap, ShadowMap),
            [(NormalMapProp4, 2)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Mask, Pass2Diffuse, Pass2Mask),
            [(NormalMapProp4, 3)] = Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Mask,
                Pass2Diffuse, Pass2Mask, Pass3Diffuse, Pass3Mask),
            [(NormalMapProp4, 4)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Mask, Pass3Diffuse, Pass3Mask),
            [(NormalMapProp4, 5)] = Slots(Pass0Diffuse, Pass0Normal, Pass0Spec),
            [(NormalMapProp4, 7)] = Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass2Diffuse, Pass2Mask),
            [(NormalMapProp4, 8)] = Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Mask),
            [(NormalMapRoad3, 2)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Normal, Pass1Spec, Pass1Mask, AmbientMap, ShadowMap),
            [(NormalMapRoad3, 11)] = Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass1Diffuse, Pass1Normal, Pass1Spec,
                Pass1Mask, Pass2Diffuse, Pass2Mask, AmbientMap, ShadowMap),
            [(EnvironmentMap, 3)] = Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass0Cube, AmbientMap, ShadowMap),
            [(EnvironmentMap, 4)] =
                Slots(Pass0Diffuse, Pass0Normal, Pass0Spec, Pass0Cube, Pass2Diffuse, Pass2Mask, AmbientMap, ShadowMap),
            [(NormalMapSeparateChannels, 1)] = Slots(NormalSampler, TopSampler, SpecularSampler, AmbientMap, ShadowMap),
            [(NormalMapSeparateChannels, 2)] = Slots(TopSampler, AmbientMap, ShadowMap),
            [(NormalMapSeparateChannels, 3)] = Slots(NormalSampler, TopSampler, AmbientMap, ShadowMap),
            [(NormalMapSeparateChannels, 4)] = Slots(NormalSampler, TopSampler, SpecularSampler, AmbientMap, ShadowMap),
            [(NormalMapSeparateChannels, 8)] = Slots(TopSampler, SpecularSampler, AmbientMap, ShadowMap),
            [(NormalMapSeparateChannels, 10)] = Slots(TopSampler, AmbientMap, ShadowMap),
            [(NormalMapSeparateChannels, 16)] = Slots(TopSampler, AmbientMap, ShadowMap),
            [(VertexColorOnly, 1)] = Slots(Pass0Diffuse),
            [(Wibbler, 2)] = Slots(WibblerDiffuse, WibblerMask),
            [(Water, 1)] = Slots(WaterNormal, NoisyNormal, LerpMap, EnvironmentCube),
            [(WaterCubeRefraction, 1)] = Slots(WaterNormal, NoisyNormal, LerpMap, EnvironmentCube),
            [(WaterCubeRefractionInteractive, 1)] = Slots(WaterNormal, NoisyNormal, LerpMap, EnvironmentCube),
        }.ToFrozenDictionary();

    internal static IReadOnlyList<string> Find(uint shader, uint technique, int textureCount)
        => Techniques.TryGetValue((shader, technique), out var roles) && roles.Count == textureCount ? roles : [];

    internal static int? PrimaryDiffuse(IReadOnlyList<string> roles)
    {
        for (var index = 0; index < roles.Count; index++)
        {
            if (roles[index] is TopSampler or Pass0Diffuse or Pass1Diffuse or Pass2Diffuse or Pass3Diffuse)
            {
                return index;
            }
        }
        return null;
    }

    /// <summary>The authored pixel factor applied to the primary diffuse sample.</summary>
    internal static Vector4? Pass0Color(NextGenPs3MaterialInfo inputs) =>
        Pass0ColorBinding(inputs) is { } binding ? inputs.PixelProperties[binding.Vector] : null;

    internal static string? Pass0ColorParameter(NextGenPs3MaterialInfo inputs) => Pass0ColorBinding(inputs)?.Name;

    private static (string Name, int Vector)? Pass0ColorBinding(NextGenPs3MaterialInfo inputs)
    {
        if (inputs.DiffuseTextureIndex != 0)
        {
            return null;
        }

        const string materialColor = "m_psPass0MaterialColor";
        (string Name, int Vector)? binding = (inputs.ShaderChecksum, inputs.RenderState[0], inputs.TextureChecksums.Count) switch
        {
            (NormalMapPropSeparateChannels, 6, 1) => ("m_d", 0),
            (VertexColorOnly, 1, 1) => ("m_psPass0Color", 0),
            (DiffuseTerrain3, 8 or 15, 3) => (materialColor, 0),
            (NormalMapProp4, 2 or 4, 7) or (NormalMapProp4, 3, 9) or (NormalMapProp4, 5, 3) or
            (NormalMapProp4, 7 or 8, 5) or (DiffuseSpecTerrain3, 14, 7) or (DiffuseSpecTerrain3, 15, 4) or
            (NormalMapTerrain4, 16, 7) or (NormalMapTerrain3, 3, 7) or (NormalMapRoad3, 2, 9) or
            (NormalMapRoad3, 11, 11) or (EnvironmentMap, 3, 6) or (EnvironmentMap, 4, 8) => (materialColor, 1),
            _ => null
        };
        if (binding is not { } selected || inputs.PixelProperties.Count <= selected.Vector ||
            (selected.Vector == 0 && inputs.PixelProperties.Count != 1))
        {
            return null;
        }

        // A nonunit terrain alpha still requires a projection of the final layered coverage.
        var color = inputs.PixelProperties[selected.Vector];
        return color.X is >= 0 and <= 1 && color.Y is >= 0 and <= 1 &&
               color.Z is >= 0 and <= 1 && color.W is >= 0 and <= 1 &&
               (selected.Name != materialColor || color.W == 1f)
            ? selected : null;
    }

    internal static (int? Set, float Scale) DiffuseCoordinates(NextGenPs3MaterialInfo inputs, string role)
    {
        // The vertex program packs ATTR8.xy and ATTR9.xy into TEX0.xy and TEX0.zw.
        // Pass 1 and the separate-channel m_TopSampler sample the latter pair.
        var set = role is Pass1Diffuse or TopSampler ? 1 : 0;
        if (inputs.ShaderChecksum is NormalMapTerrain3 or NormalMapTerrain4 or NormalMapEnvMap3 or
            NormalMapTerrainPoster4 or DiffuseSpecTerrain3 or NormalMapProp4 or NormalMapRoad3 or EnvironmentMap)
        {
            // Their selected fragment program multiplies both components by m_psPass{0,1}Tiling.x.
            // The admitted primary diffuse techniques bind that parameter from original pixel-property vector 2.
            if (inputs.PixelProperties.Count <= 2 || !float.IsFinite(inputs.PixelProperties[2].X))
            {
                return (null, 1f);
            }
            return (set, inputs.PixelProperties[2].X);
        }
        return (set, 1f);
    }

    private static ReadOnlyCollection<string> Slots(params string[] roles) => Array.AsReadOnly(roles);
}
