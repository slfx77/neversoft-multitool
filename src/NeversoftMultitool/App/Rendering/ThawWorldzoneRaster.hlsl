// SPDX-License-Identifier: 0BSD

#include "ThawWorldzoneCoverage.hlsl"
#include "ThawWorldzoneFragment.hlsl"

ByteAddressBuffer WorldzoneTextures : register(t0);
ByteAddressBuffer WorldzoneTriangles : register(t1);
ByteAddressBuffer WorldzoneDraws : register(t2);
ByteAddressBuffer WorldzoneTiles : register(t3);
RWByteAddressBuffer WorldzonePixels : register(u0);

cbuffer WorldzoneViewport : register(b0)
{
    uint Width;
    uint Height;
    uint TileColumns;
    uint SkyTriangleCount;
    uint2 TileOrigin;
    // Zero keeps a 16-bit buffer's full colour and skips its dither (OriginalHardwareLook.ReducedColors).
    uint ReducedColors;
};

[numthreads(8, 8, 1)]
void RasterizeWorldzone(uint3 group : SV_GroupID, uint3 thread : SV_DispatchThreadID)
{
    uint2 pixel = thread.xy + TileOrigin * 8u;
    if (pixel.x >= Width || pixel.y >= Height)
    {
        return;
    }

    uint2 position = group.xy + TileOrigin;
    uint2 tile = WorldzoneTiles.Load2((position.y * TileColumns + position.x) * 8u);
    uint rgba = 0u;
    uint depth = 0u;
    uint lastColorWriter = 0xffffffffu;
    bool world = SkyTriangleCount == 0u;
    for (uint index = 0u; index < tile.y; index++)
    {
        uint triangleIndex = WorldzoneTiles.Load((tile.x + index) * 4u);
        if (!world && triangleIndex >= SkyTriangleCount)
        {
            // The background pass leaves its color and framebuffer alpha in place.
            depth = 0u;
            world = true;
        }

        uint triangleOffset = triangleIndex * 256u;
        WorldzoneCoveredPoint coverage;
        if (!WorldzoneCoverPoint(WorldzoneTriangles, triangleOffset, pixel, coverage))
        {
            continue;
        }

        // Framebuffer uint4, DIMX uint2, then two shading uint4s.
        uint draw = coverage.DrawIndex * 56u;
        uint4 framebuffer = WorldzoneDraws.Load4(draw);
        if (ReducedColors == 0u)
        {
            framebuffer.z |= WorldzoneFullColor;
        }

        if (!WorldzoneAcceptsTarget(framebuffer, coverage.Depth, rgba, depth))
        {
            continue;
        }

        uint4 flags = WorldzoneDraws.Load4(draw + 40u);
        bool textured = (flags.w & WorldzoneTextureEnabled) != 0u;
        WorldzoneShadingState shading;
        shading.TextureRegisters = textured ? WorldzoneDraws.Load4(draw + 24u) : uint4(0u, 0u, 0u, 0u);
        shading.ClampHigh = flags.x;
        shading.TextureOffset = flags.y;
        shading.FogRgb = flags.z;
        shading.Flags = flags.w;

        WorldzoneShadingSample sample = WorldzoneInterpolateShading(WorldzoneTriangles, triangleOffset, coverage,
            textured, (flags.w & WorldzoneFogEnabled) != 0u, WorldzoneNeedsMinificationHint(shading.TextureRegisters.y));
        uint source = WorldzoneShadeFragment(WorldzoneTextures, shading, sample.VertexRgba, sample.Uv,
            sample.Minifying, sample.Q, sample.Fog);
        int dither = 0;
        [branch]
        if (WorldzoneUsesDither(framebuffer.z))
        {
            dither = WorldzoneDitherOffset(WorldzoneDraws.Load2(draw + 16u), pixel);
        }

        uint writes = WorldzoneApplySample(framebuffer, source, coverage.Depth, dither, rgba, depth);
        if ((writes & 1u) != 0u)
        {
            lastColorWriter = triangleIndex;
        }
    }

    uint scanout = (rgba & 0x00ffffffu) | (lastColorWriter == 0xffffffffu ? 0u : 0xff000000u);
    uint destination = (pixel.y * Width + pixel.x) * 16u;
    WorldzonePixels.Store4(destination, uint4(scanout, rgba, world ? depth : 0u, lastColorWriter));
}
