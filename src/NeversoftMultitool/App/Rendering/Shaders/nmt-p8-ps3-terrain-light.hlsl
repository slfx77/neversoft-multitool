cbuffer Terrain : register(b0)
{
    row_major float4x4 ViewProjection;
    float4 BaseColor;
    uint InstanceWord;
    uint Faces;
};
Texture2D<float4> Diffuse : register(t0);
Texture2D<float4> AmbientMap : register(t1);
Texture2D<float4> ShadowMap : register(t2);
SamplerState DiffuseSampler : register(s0);
SamplerState AmbientSampler : register(s1);
SamplerState ShadowSampler : register(s2);

struct Varyings
{
    float4 Position : SV_Position;
    float3 Color : COLOR0;
    float2 Uv : TEXCOORD0;
    float2 AmbientUv : TEXCOORD5;
    float2 ShadowUv : TEXCOORD6;
};

Varyings VSMain(float3 position : POSITION, float4 color : COLOR0, float2 uv : TEXCOORD0,
                float2 ambientUv : TEXCOORD5, float2 shadowUv : TEXCOORD6)
{
    Varyings output;
    output.Position = mul(float4(position, 1), ViewProjection);
    output.Color = color.rgb;
    output.Uv = uv;
    output.AmbientUv = ambientUv;
    output.ShadowUv = shadowUv;
    return output;
}

float4 PSColor(Varyings input) : SV_Target
{
    float3 diffuse = Diffuse.Sample(DiffuseSampler, input.Uv).rgb;
    float3 ambient = AmbientMap.Sample(AmbientSampler, input.AmbientUv).rgb;
    float3 shadow = max(ShadowMap.Sample(ShadowSampler, input.ShadowUv).rgb, 0.3f);
    float3 lit = 2.0f * BaseColor.rgb * input.Color * diffuse * ambient * shadow;
    // Opaque admission retains the host's full coverage independently of stored alpha.
    return float4(lit, 1.0f);
}

uint4 PSInspection(Varyings input, uint primitive : SV_PrimitiveID, bool front : SV_IsFrontFace) : SV_Target
{
    if ((Faces == 1 && !front) || (Faces == 2 && front)) discard;
    uint depth = asuint(input.Position.z);
    return uint4(InstanceWord, primitive + 1u, depth, depth);
}