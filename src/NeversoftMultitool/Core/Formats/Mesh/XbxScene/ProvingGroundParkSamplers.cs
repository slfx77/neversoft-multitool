// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Source texture slot, coordinate input and pixel constant slots in a v4 material.</summary>
internal readonly record struct ProvingGroundDiffuseBinding(int Sampler, int UvSet, int? TilingRegister, int? ColorRegister);

/// <summary>Named base diffuse samplers, UVIn / UVTiling annotations, and material colors in the PS3
/// MATERIALLIBRARY.BIN default techniques used by the original zone materials.</summary>
internal static class ProvingGroundParkSamplers
{
    internal static ProvingGroundDiffuseBinding? Get(uint shader) => shader switch
    {
        // m_sampPass0Diffuse, m_psPass0Tiling.x and m_psPass0MaterialColor.
        0x0543D52D or 0x078B2497 or 0x0E19906E or 0x142E8E00 or 0x1611ED79 or 0x1F7A935A or
        0x300A6423 or 0x34ABCFB0 or 0x35A9B5D3 or 0x3B589F65 or 0x4612FCF3 or 0x48F6BA65 or
        0x67AA2AE2 or 0x6C12D228 or 0x7244E5BB or 0x739EE1F9 or 0x976C6B62 or 0xA45C7090 or
        0xACA0E469 or 0xB52F4CFE or 0xB9DF8FEC or 0xF4E6DB51 or 0xFCC5667F => new(0, 0, 2, 1),
        0x0BA67E59 or 0x253CD303 or 0x295D9C09 or 0x92AF2FE3 or 0xE0AB9772 => new(0, 0, null, 0),
        0x97ACA7E4 or 0xADD175ED => new(0, 1, null, 0),
        // D_N_S_Prop_ChkBox uses its single authored coordinate set in both original zones.
        0x2D29C7A8 => new(0, 0, null, 1),
        0xE2D4E7A3 => new(0, 1, null, null),
        0x2C9189EB or 0x605717BF or 0xD825B71C => new(0, 0, 1, 0),
        0x10AD1A74 or 0x99E76240 => new(0, 1, 2, 1),
        0x6D5FCB35 or 0x9DDE0964 or 0x9DF83EDE => new(3, 1, 5, 4),
        0x0EA5F65E => new(0, 3, null, 0),
        // PB Bridge's Default/P0 techniques bind the base diffuse to sampler 0,
        // with the explicitly declared UV input, tiling vector 2 and color vector 1.
        0x3FF18AF3 or 0x42AE8545 or 0x8D27DFBA or 0x8FDEBE0D or 0x9F837779 or 0xA699384E => new(0, 0, 2, 1),
        0xE06B5BF4 => new(0, 1, 2, 1),
        // Env_D_N_S_Decal_3ChkBox_Pass1_Pass2 declares its base independently of the decal layers.
        0x2269508B => new(0, 0, 2, 1),
        // D_S_3ChkBox_Pass0_Pass2 declares the base independently of its second layer.
        0xA251CEDF => new(0, 0, 2, 1),
        // D_N_S_Prop_ChkBox_Pass1 packs mesh UV0 into TEXCOORD0.xy. Its TEX0 instruction
        // samples that pair after m_psPass0Tiling.x, then applies m_psPass0MaterialColor.
        0xC73EA4C2 => new(0, 0, 2, 1),
        // WaterCubeRefraction has no base diffuse. Its original texture/register lists remain in NextGenPs3.
        _ => null
    };
}
