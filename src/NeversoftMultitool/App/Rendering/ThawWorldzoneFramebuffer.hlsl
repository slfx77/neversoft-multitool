// SPDX-License-Identifier: 0BSD

#ifndef NMT_THAW_WORLDZONE_FRAMEBUFFER_HLSL
#define NMT_THAW_WORLDZONE_FRAMEBUFFER_HLSL

// state: TEST low word, FBMSK, PSM plus write flags, ALPHA selectors plus FIX in bits 8–15.
// RGBA8 words have red in the low byte. Larger unsigned Z values are closer.
static const uint WorldzonePsmct32 = 0x00u;
static const uint WorldzonePsmct24 = 0x01u;
static const uint WorldzonePsmct16 = 0x02u;
static const uint WorldzonePsmct16s = 0x0Au;
static const uint WorldzoneRgbMask = 0x00FFFFFFu;
static const uint WorldzoneAlphaMask = 0xFF000000u;
static const uint WorldzoneColor16Mask = 0x80F8F8F8u;
static const uint WorldzoneBlendEnabled = 1u << 8u;
static const uint WorldzoneDepthWriteEnabled = 1u << 9u;
static const uint WorldzoneForceAlpha = 1u << 10u;
static const uint WorldzoneDitherEnabled = 1u << 11u;
// Not a GS register but the viewer's choice: a 16-bit buffer keeps 8-bit channels and is not dithered.
static const uint WorldzoneFullColor = 1u << 12u;

static const uint WorldzoneFailKeep = 0u;
static const uint WorldzoneFailFramebufferOnly = 1u;
static const uint WorldzoneFailZBufferOnly = 2u;
static const uint WorldzoneFailRgbOnly = 3u;
static const uint WorldzoneAlphaPass = 4u;

bool WorldzoneIsColor16(uint psm)
{
    return psm == WorldzonePsmct16 || psm == WorldzonePsmct16s;
}

// The bits a 16-bit buffer keeps: five per colour channel and one of alpha, or all colour bits in full color.
uint WorldzoneColor16Bits(uint formatFlags)
{
    return (formatFlags & WorldzoneFullColor) != 0u ? 0x80FFFFFFu : WorldzoneColor16Mask;
}

bool WorldzoneUsesDither(uint formatFlags)
{
    return (formatFlags & (WorldzoneDitherEnabled | WorldzoneFullColor)) == WorldzoneDitherEnabled &&
        WorldzoneIsColor16(formatFlags & 0x3Fu);
}

int WorldzoneDitherOffset(uint2 packedDimx, uint2 pixel)
{
    uint shift = (pixel.y & 3u) * 16u + (pixel.x & 3u) * 4u;
    uint word = shift < 32u ? packedDimx.x : packedDimx.y;
    int value = int((word >> (shift & 31u)) & 7u);
    return value < 4 ? value : value - 8;
}

bool WorldzoneAcceptsTarget(uint4 state, uint z, uint destinationRgba, uint destinationZ)
{
    uint psm = state.z & 0x3Fu;
    if (psm != WorldzonePsmct32 && psm != WorldzonePsmct24 && !WorldzoneIsColor16(psm))
    {
        return false;
    }

    uint test = state.x;
    uint datm = (test >> 15u) & 1u;
    if ((test & (1u << 14u)) != 0u && (psm == WorldzonePsmct24 || (destinationRgba >> 31u) != datm))
    {
        return false;
    }

    if ((test & (1u << 16u)) == 0u)
    {
        return true;
    }

    switch ((test >> 17u) & 3u)
    {
        case 0u: return false;
        case 2u: return z >= destinationZ;
        case 3u: return z > destinationZ;
        default: return true;
    }
}

bool WorldzoneAlphaPasses(uint test, uint sourceAlpha)
{
    if ((test & 1u) == 0u)
    {
        return true;
    }

    uint reference = (test >> 4u) & 0xFFu;
    switch ((test >> 1u) & 7u)
    {
        case 0u: return false;
        case 1u: return true;
        case 2u: return sourceAlpha < reference;
        case 3u: return sourceAlpha <= reference;
        case 4u: return sourceAlpha == reference;
        case 5u: return sourceAlpha >= reference;
        case 6u: return sourceAlpha > reference;
        default: return sourceAlpha != reference;
    }
}

int3 WorldzoneUnpackRgb(uint rgba)
{
    return int3(rgba & 0xFFu, (rgba >> 8u) & 0xFFu, (rgba >> 16u) & 0xFFu);
}

uint WorldzonePackClampedRgb(int3 channels, uint sourceRgba)
{
    uint3 rgb = uint3(clamp(channels, 0, 255));
    return rgb.r | (rgb.g << 8u) | (rgb.b << 16u) | (sourceRgba & WorldzoneAlphaMask);
}

int3 WorldzoneBlendOperand(uint selector, int3 source, int3 destination)
{
    if (selector == 0u)
    {
        return source;
    }

    return selector == 1u ? destination : int3(0, 0, 0);
}

int3 WorldzoneBlend(uint alpha, uint sourceRgba, uint destinationRgba)
{
    int factor = 128;
    switch ((alpha >> 4u) & 3u)
    {
        case 0u: factor = int(sourceRgba >> 24u); break;
        case 1u: factor = int(destinationRgba >> 24u); break;
        case 2u: factor = int((alpha >> 8u) & 0xFFu); break;
    }

    int3 source = WorldzoneUnpackRgb(sourceRgba);
    int3 destination = WorldzoneUnpackRgb(destinationRgba);
    int3 first = WorldzoneBlendOperand(alpha & 3u, source, destination);
    int3 second = WorldzoneBlendOperand((alpha >> 2u) & 3u, source, destination);
    int3 added = WorldzoneBlendOperand((alpha >> 6u) & 3u, source, destination);

    // Arithmetic right shift floors signed division by 128, including negative products.
    return (((first - second) * factor) >> 7) + added;
}

// Call after WorldzoneAcceptsTarget. The result marks RGB (1), alpha (2), and depth (4) writes.
uint WorldzoneApplySample(uint4 state, uint sourceRgba, uint z, int dither, inout uint destinationRgba,
    inout uint destinationZ)
{
    uint psm = state.z & 0x3Fu;
    uint test = state.x;
    uint outcome = WorldzoneAlphaPass;
    if (!WorldzoneAlphaPasses(test, sourceRgba >> 24u))
    {
        outcome = (test >> 12u) & 3u;
        if (outcome == WorldzoneFailRgbOnly && psm != WorldzonePsmct32)
        {
            outcome = WorldzoneFailFramebufferOnly;
        }
    }

    uint writes = 0u;
    if ((state.z & WorldzoneDepthWriteEnabled) != 0u &&
        (outcome == WorldzoneAlphaPass || outcome == WorldzoneFailZBufferOnly))
    {
        destinationZ = z;
        writes |= 4u;
    }

    if (outcome == WorldzoneFailKeep || outcome == WorldzoneFailZBufferOnly)
    {
        return writes;
    }

    bool color16 = WorldzoneIsColor16(psm);
    uint color16Bits = WorldzoneColor16Bits(state.z);
    uint storedBits = color16 ? color16Bits : 0xFFFFFFFFu;
    if (psm == WorldzonePsmct24 || outcome == WorldzoneFailRgbOnly)
    {
        storedBits &= WorldzoneRgbMask;
    }

    uint writable = storedBits & ~state.y;
    if (writable == 0u)
    {
        return writes;
    }

    uint color = sourceRgba;
    if ((state.z & WorldzoneBlendEnabled) != 0u)
    {
        uint blendDestination = destinationRgba;
        if (psm == WorldzonePsmct24)
        {
            blendDestination = (destinationRgba & WorldzoneRgbMask) | 0x80000000u;
        }
        else if (color16)
        {
            blendDestination &= color16Bits;
        }

        color = WorldzonePackClampedRgb(WorldzoneBlend(state.w, sourceRgba, blendDestination) + dither, sourceRgba);
    }
    else if (dither != 0)
    {
        color = WorldzonePackClampedRgb(WorldzoneUnpackRgb(sourceRgba) + dither, sourceRgba);
    }

    if ((state.z & WorldzoneForceAlpha) != 0u)
    {
        color |= 0x80000000u;
    }

    destinationRgba = (destinationRgba & ~writable) | (color & writable);
    if (color16)
    {
        destinationRgba &= color16Bits;
    }

    writes |= (writable & WorldzoneRgbMask) != 0u ? 1u : 0u;
    writes |= (writable & WorldzoneAlphaMask) != 0u ? 2u : 0u;
    return writes;
}

#endif
