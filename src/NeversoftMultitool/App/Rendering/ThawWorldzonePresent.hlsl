// SPDX-License-Identifier: 0BSD

ByteAddressBuffer WorldzoneScanout : register(t0);

cbuffer WorldzonePresentConstants : register(b0)
{
    uint Width;
    uint Height;
};

float4 WorldzonePresentVertex(uint vertex : SV_VertexID) : SV_Position
{
    float2 corner = float2((vertex << 1u) & 2u, vertex & 2u);
    return float4(corner * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f), 0.0f, 1.0f);
}

float4 WorldzonePresentPixel(float4 position : SV_Position) : SV_Target0
{
    // A helper lane can run outside the last covered 2x2 quad on an odd-sized viewport.
    uint2 pixel = min(uint2(position.xy), uint2(Width - 1u, Height - 1u));
    uint scanout = WorldzoneScanout.Load((pixel.y * Width + pixel.x) * 16u);
    uint3 rgb = uint3(scanout, scanout >> 8u, scanout >> 16u) & 0xFFu;
    return float4(float3(rgb) / 255.0f, 1.0f);
}
