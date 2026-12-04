cbuffer DdmConstants : register(b0)
{
    row_major float4x4 ViewProjection;
    uint InstanceWord;
    uint InspectionFaces;
    uint AlphaMode;
    float DetailScale;
};
Texture2D<float4> BaseTexture : register(t0);
Texture2D<float4> DetailTexture : register(t1);
SamplerState BaseSampler : register(s0);
SamplerState DetailSampler : register(s1);
struct VertexInput { float3 Position : POSITION0; float4 Color : COLOR0; float2 UV : TEXCOORD0; };
struct PixelInput { float4 Position : SV_Position; float4 Color : COLOR0; float2 UV : TEXCOORD0; };
PixelInput VSMain(VertexInput input)
{
    PixelInput output;
    output.Position = mul(float4(input.Position, 1), ViewProjection);
    output.Color = input.Color;
    output.UV = input.UV;
    return output;
}
float4 Surface(PixelInput input)
{
    float4 value = saturate(input.Color * BaseTexture.Sample(BaseSampler, input.UV));
    if ((AlphaMode & 256u) != 0)
        value.rgb = saturate(2 * value.rgb * DetailTexture.Sample(DetailSampler, input.UV * DetailScale).rgb);
    if ((AlphaMode & 255u) == 2 && value.a <= 149.0 / 255.0) discard;
    if ((AlphaMode & 255u) == 3 && value.a <= 0) discard;
    return value;
}
float4 PSColor(PixelInput input) : SV_Target { return Surface(input); }
uint4 PSInspection(PixelInput input, uint primitiveId : SV_PrimitiveID, bool frontFace : SV_IsFrontFace) : SV_Target
{
    Surface(input);
    if ((InspectionFaces == 1 && !frontFace) || (InspectionFaces == 2 && frontFace)) discard;
    uint depth = asuint(input.Position.z);
    return uint4(InstanceWord, primitiveId + 1u, depth, depth);
}