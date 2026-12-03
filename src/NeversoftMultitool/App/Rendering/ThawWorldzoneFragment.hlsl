// SPDX-License-Identifier: 0BSD

#ifndef NMT_THAW_WORLDZONE_FRAGMENT_HLSL
#define NMT_THAW_WORLDZONE_FRAGMENT_HLSL

#include "ThawWorldzoneFramebuffer.hlsl"
#include "ThawWorldzoneTexture.hlsl"

static const uint WorldzoneTextureEnabled = 1u;
static const uint WorldzoneFogEnabled = 2u;

struct WorldzoneShadingState
{
    uint4 TextureRegisters; // TEX0 high, TEX1 low, TEX1 high, CLAMP low.
    uint ClampHigh;
    uint TextureOffset; // Byte offset of the original mip-level record.
    uint FogRgb;
    uint Flags; // bit 0: texture enabled, bit 1: fog enabled.
};

uint4 WorldzoneUnpackRgba(uint rgba)
{
    return uint4(rgba & 0xffu, (rgba >> 8u) & 0xffu, (rgba >> 16u) & 0xffu, rgba >> 24u);
}

uint4 WorldzoneApplyTexture(uint tex0High, uint4 vertex, float4 texel)
{
    uint4 textureColor = uint4(floor(texel));
    bool textureAlpha = (tex0High & 4u) != 0u;
    uint function = (tex0High >> 3u) & 3u;

    uint3 modulated = (textureColor.rgb * vertex.rgb) >> 7u;
    uint3 color = function == 1u ? textureColor.rgb : modulated;
    if (function >= 2u)
    {
        color += vertex.a;
    }

    uint alpha = vertex.a;
    if (textureAlpha)
    {
        switch (function)
        {
            case 0u: alpha = (textureColor.a * vertex.a) >> 7u; break;
            case 2u: alpha = textureColor.a + vertex.a; break;
            default: alpha = textureColor.a; break;
        }
    }

    return min(uint4(color, alpha), 255u);
}

uint WorldzoneShadeFragment(ByteAddressBuffer textures, WorldzoneShadingState state, uint vertexRgba,
    float2 uv, bool minifying, float q, float fog)
{
    uint4 color = WorldzoneUnpackRgba(vertexRgba);
    if ((state.Flags & WorldzoneTextureEnabled) != 0u)
    {
        uint4 registers = state.TextureRegisters;
        float4 texel = WorldzoneSampleTexture(textures, state.TextureOffset, registers.x, registers.y,
            registers.z, registers.w, state.ClampHigh, uv, minifying, q);
        color = WorldzoneApplyTexture(registers.x, color, texel);
    }

    if ((state.Flags & WorldzoneFogEnabled) != 0u)
    {
        float3 fogColor = float3(WorldzoneUnpackRgba(state.FogRgb).rgb);
        float weight = saturate(fog / 256.0f);
        precise float3 rgb = fogColor + (float3(color.rgb) - fogColor) * weight;
        color.rgb = uint3(rgb);
    }

    return color.r | (color.g << 8u) | (color.b << 16u) | (color.a << 24u);
}

#endif
