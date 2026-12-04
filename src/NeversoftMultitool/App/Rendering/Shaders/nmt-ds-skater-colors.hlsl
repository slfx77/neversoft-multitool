cbuffer Constants : register(b0) {
    row_major float4x4 ViewProjection;
    uint ColorOffset; float Cutoff; uint InstanceWord; uint Faces; uint ToonRamp;
};
Texture2D<float4> Source : register(t0);
SamplerState PointSampler : register(s0);
ByteAddressBuffer LightColors : register(t1);
struct Varyings { float4 Position : SV_Position; float3 Color : COLOR0; float2 Uv : TEXCOORD0; };
Varyings VSMain(float3 position : POSITION, float2 uv : TEXCOORD0, uint vertex : SV_VertexID) {
    Varyings o;
    o.Position = mul(float4(position, 1), ViewProjection);
    uint index = ColorOffset + vertex;
    uint rgb = LightColors.Load((index >> 1) * 4) >> ((index & 1u) * 16);
    uint red = rgb & 31u;
    o.Color = float3(red, (rgb >> 5) & 31u, (rgb >> 10) & 31u) / 31.0f;
    // Toon lookup uses the interpolated red intensity, with the GX expansion from five to six bits.
    if (ToonRamp != 0u) o.Color.r = red * 2u + uint(red != 0u);
    o.Uv = uv;
    return o;
}
float4 ReadSurface(Varyings i) {
    float4 texel = Source.Sample(PointSampler, i.Uv);
    clip(texel.a - Cutoff);
    float3 light = i.Color;
    if (ToonRamp != 0u) {
        uint index = uint(i.Color.r) >> 1u;
        float shade = (index < 16u ? 8.0f : (index < 28u ? 31.0f : 16.0f)) / 31.0f;
        light = float3(shade, shade, shade);
    }
    return float4(texel.rgb * light, 1.0f);
}
float4 PSColor(Varyings i) : SV_Target { return ReadSurface(i); }
uint4 PSInspection(Varyings i, uint primitive : SV_PrimitiveID, bool front : SV_IsFrontFace) : SV_Target {
    ReadSurface(i);
    if ((Faces == 1 && !front) || (Faces == 2 && front)) discard;
    return uint4(InstanceWord, primitive+1u, asuint(i.Position.z), asuint(i.Position.z));
}