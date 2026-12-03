// SPDX-License-Identifier: 0BSD

#ifndef NMT_THAW_WORLDZONE_TEXTURE_HLSL
#define NMT_THAW_WORLDZONE_TEXTURE_HLSL

int WorldzoneTextureWrap(int texel, int size, uint mode, int lower, int upper)
{
    int last = size - 1;
    switch (mode)
    {
        case 0u:
        {
            // Compute nonnegative modulo even for negative texel indices.
            bool negative = texel < 0;
            uint magnitude = negative ? 0u - asuint(texel) : asuint(texel);
            uint remainder = magnitude % uint(size);
            return int(negative && remainder != 0u ? uint(size) - remainder : remainder);
        }
        case 1u:
            return clamp(texel, 0, last);
        case 2u:
        {
            int low = clamp(lower, 0, last);
            int high = clamp(upper, 0, last);
            return clamp(texel, min(low, high), max(low, high));
        }
        default:
            return clamp((texel & lower) | upper, 0, last);
    }
}

int WorldzoneTextureNearest(float coordinate, int size, uint mode, int lower, int upper)
{
    if (mode == 0u)
    {
        precise float fraction = coordinate - floor(coordinate);
        precise float scaled = fraction * float(size);
        return clamp(int(floor(scaled)), 0, size - 1);
    }

    precise float scaled = coordinate * float(size);
    return WorldzoneTextureWrap(int(floor(scaled)), size, mode, lower, upper);
}

float4 WorldzoneTextureTexel(ByteAddressBuffer textures, uint baseOffset, uint4 level, int column, int row)
{
    // Uploads carry bounded dimensions, so the flattened index fits in uint.
    uint index = uint(row) * level.x + uint(column);
    if (index >= level.z)
    {
        return 0.0f;
    }

    uint rgba = textures.Load(baseOffset + level.w + index * 4u);
    return float4(rgba & 0xFFu, (rgba >> 8u) & 0xFFu, (rgba >> 16u) & 0xFFu, rgba >> 24u);
}

float4 WorldzoneTextureLevel(ByteAddressBuffer textures, uint baseOffset, uint levelIndex,
    uint2 clampWords, float2 uv, bool bilinear, bool useAlpha)
{
    uint4 level = textures.Load4(baseOffset + 4u + levelIndex * 16u);
    int2 size = int2(level.xy);
    if (any(size <= 0))
    {
        return float4(0.0f, 0.0f, 0.0f, useAlpha ? 0.0f : 255.0f);
    }

    uint2 mode = uint2(clampWords.x, clampWords.x >> 2u) & 3u;
    uint2 minField = uint2(clampWords.x >> 4u, (clampWords.x >> 24u) | (clampWords.y << 8u));
    uint2 maxField = uint2(clampWords.x >> 14u, clampWords.y >> 2u);
    int2 lower = int2((minField & 0x3FFu) >> levelIndex);
    int2 upper = int2((maxField & 0x3FFu) >> levelIndex);

    precise float2 scale = float2(size) * 16.0f;
    precise float2 snapped = floor(uv * scale) / scale;
    if (!bilinear)
    {
        int column = WorldzoneTextureNearest(snapped.x, size.x, mode.x, lower.x, upper.x);
        int row = WorldzoneTextureNearest(snapped.y, size.y, mode.y, lower.y, upper.y);
        float4 texel = WorldzoneTextureTexel(textures, baseOffset, level, column, row);
        return float4(texel.rgb, useAlpha ? texel.a : 255.0f);
    }

    precise float2 position = snapped * float2(size) - 0.5f;
    int2 first = int2(floor(position));
    precise float2 fraction = position - float2(first);
    precise float2 complement = 1.0f - fraction;
    int left = WorldzoneTextureWrap(first.x, size.x, mode.x, lower.x, upper.x);
    int right = WorldzoneTextureWrap(first.x + 1, size.x, mode.x, lower.x, upper.x);
    int top = WorldzoneTextureWrap(first.y, size.y, mode.y, lower.y, upper.y);
    int bottom = WorldzoneTextureWrap(first.y + 1, size.y, mode.y, lower.y, upper.y);
    float4 topLeft = WorldzoneTextureTexel(textures, baseOffset, level, left, top);
    float4 topRight = WorldzoneTextureTexel(textures, baseOffset, level, right, top);
    float4 bottomLeft = WorldzoneTextureTexel(textures, baseOffset, level, left, bottom);
    float4 bottomRight = WorldzoneTextureTexel(textures, baseOffset, level, right, bottom);

    precise float w00 = complement.x * complement.y;
    precise float w10 = fraction.x * complement.y;
    precise float w01 = complement.x * fraction.y;
    precise float w11 = fraction.x * fraction.y;
    precise float4 texel = topLeft * w00 + topRight * w10 + bottomLeft * w01 + bottomRight * w11;
    return float4(texel.rgb, useAlpha ? texel.a : 255.0f);
}

bool WorldzoneMinFilterIsLinear(uint declaredMax, uint minFilter, bool magLinear)
{
    return declaredMax == 0u ? magLinear : minFilter == 1u || minFilter == 4u || minFilter == 5u;
}

bool WorldzoneNeedsMinificationHint(uint tex1Low)
{
    uint declaredMax = (tex1Low >> 2u) & 7u;
    bool magLinear = (tex1Low & 32u) != 0u;
    bool minLinear = WorldzoneMinFilterIsLinear(declaredMax, (tex1Low >> 6u) & 7u, magLinear);
    // With unfixed LOD, the hint can only change a nonpositive LOD from magnification to level-zero minification.
    return (tex1Low & 1u) == 0u && magLinear != minLinear;
}

// The header holds the base level plus any available mip levels. Level offsets are relative to baseOffset.
float4 WorldzoneSampleTexture(ByteAddressBuffer textures, uint baseOffset, uint tex0High, uint tex1Low,
    uint tex1High, uint clampLow, uint clampHigh, float2 uv, bool minifying, float q)
{
    uint levelCount = textures.Load(baseOffset);
    if (levelCount == 0u)
    {
        return 0.0f;
    }
    uint declaredMax = (tex1Low >> 2u) & 7u;
    uint maxLevel = min(declaredMax, levelCount - 1u);
    bool useAlpha = (tex0High & 4u) != 0u;
    bool magLinear = (tex1Low & 32u) != 0u;
    uint minFilter = (tex1Low >> 6u) & 7u;
    bool minLinear = WorldzoneMinFilterIsLinear(declaredMax, minFilter, magLinear);
    uint lower = 0u;
    precise float fraction = 0.0f;
    bool bilinear = magLinear;
    if (maxLevel != 0u || magLinear != minLinear)
    {
        int bias = asint(tex1High << 20u) >> 20;
        precise float lod = float(bias) / 16.0f;
        bool fixedLod = (tex1Low & 1u) != 0u;
        if (!fixedLod && q != 1.0f && q > 0.0f && isfinite(q))
        {
            uint lodScale = 1u << ((tex1Low >> 19u) & 3u);
            lod -= log2(q) * float(lodScale);
        }

        bool magnify = lod <= 0.0f && (fixedLod || !minifying);
        bilinear = magnify ? magLinear : minLinear;
        if (!magnify && minFilter >= 2u && maxLevel != 0u)
        {
            lod = clamp(lod, 0.0f, float(maxLevel));
            if (minFilter == 2u || minFilter == 4u)
            {
                lower = uint(floor(lod + 0.5f));
            }
            else
            {
                lower = uint(lod);
                fraction = lod - float(lower);
            }
        }
    }

    uint2 clampWords = uint2(clampLow, clampHigh);
    float4 first = WorldzoneTextureLevel(textures, baseOffset, lower, clampWords, uv, bilinear, useAlpha);
    if (fraction == 0.0f)
    {
        return first;
    }

    float4 second = WorldzoneTextureLevel(textures, baseOffset, min(lower + 1u, maxLevel), clampWords, uv, bilinear, useAlpha);
    // Single.Lerp uses MultiplyAddEstimate(first, 1 - fraction, second * fraction).
    precise float complement = 1.0f - fraction;
    precise float4 weightedSecond = second * fraction;
    return mad(first, complement, weightedSecond);
}

#endif
