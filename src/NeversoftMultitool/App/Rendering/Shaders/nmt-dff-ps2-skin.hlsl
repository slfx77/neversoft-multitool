cbuffer SkinConstants : register(b0)
{
    row_major float4x4 ViewProjection;
    float4 MaterialFactor;
    float4 LightDirection;
    float4 Ambient;
    uint InstanceWord;
    uint InspectionFaces;
    uint LinearFilter;
    uint HasTexture;
    uint RepeatU;
    uint RepeatV;
    uint BlendFactor;
    uint Padding1;
};
Texture2D<float4> SourceTexture : register(t0);
struct VertexInput
{
    float3 Position : POSITION0;
    float3 Normal : NORMAL0;
    float4 Color : COLOR0;
    float2 UV : TEXCOORD0;
};
struct PixelInput
{
    float4 Position : SV_Position;
    noperspective float4 Color : COLOR0;
    float2 UV : TEXCOORD0;
};
PixelInput VSMain(VertexInput input)
{
    PixelInput output;
    output.Position = mul(float4(input.Position, 1), ViewProjection);
    float diffuse = max(0, dot(normalize(input.Normal), LightDirection.xyz)) * LightDirection.w;
    // Prelit vertices start with authored RGB. Lighting here belongs to the viewer.
    precise float3 lit = min(255, max(0, (input.Color.rgb + Ambient.rgb + diffuse) * 255));
    precise float4 packet = float4(lit, input.Color.a * 255) * MaterialFactor;
    output.Color = trunc(packet);
    output.UV = input.UV;
    return output;
}
int Address(int value, int extent, uint repeat)
{
    int address;
    if (repeat == 0)
    {
        address = clamp(value, 0, extent - 1);
    }
    else
    {
        // Reduced UVs and the linear half-texel offset bound every input to [-1, extent].
        address = value < 0 ? extent - 1 : (value >= extent ? 0 : value);
    }
    return address;
}
uint4 ReadTexel(int2 position, int2 extent)
{
    int2 address = int2(Address(position.x, extent.x, RepeatU), Address(position.y, extent.y, RepeatV));
    return (uint4)round(SourceTexture.Load(int3(address, 0)) * 255);
}
uint4 FilterTexture(float2 uv)
{
    uint width, height;
    SourceTexture.GetDimensions(width, height);
    int2 extent = int2(width, height);
    // Reduce before integer conversion; repeat and edge clamp need no unbounded integer coordinates.
    float2 coordinate = float2(RepeatU != 0 ? frac(uv.x) : saturate(uv.x),
                               RepeatV != 0 ? frac(uv.y) : saturate(uv.y)) * float2(extent);
    uint4 filtered;
    if (LinearFilter == 0)
    {
        filtered = ReadTexel((int2)floor(coordinate), extent);
    }
    else
    {
        coordinate -= 0.5;
        int2 lower = (int2)floor(coordinate);
        uint2 fraction = (uint2)floor(frac(coordinate) * 16);
        // GS linear filtering keeps four fractional bits and truncates each separable interpolation.
        uint4 upper = (ReadTexel(lower, extent) * (16 - fraction.x) +
                       ReadTexel(lower + int2(1, 0), extent) * fraction.x) >> 4;
        uint4 lowerRow = (ReadTexel(lower + int2(0, 1), extent) * (16 - fraction.x) +
                          ReadTexel(lower + int2(1, 1), extent) * fraction.x) >> 4;
        filtered = (upper * (16 - fraction.y) + lowerRow * fraction.y) >> 4;
    }
    return filtered;
}
float4 Surface(PixelInput input)
{
    precise float4 value = input.Color;
    if (HasTexture != 0) value = value * float4(FilterTexture(input.UV)) / 128;
    value = min(255, max(0, trunc(value)));
    // The original TEST is GREATER with AREF zero and KEEP on failure, including inspection depth.
    if (value.a <= 0) discard;
    return value;
}
float4 PSColor(PixelInput input) : SV_Target { return float4(Surface(input).rgb / 255, 1); }
float4 PSDecal(PixelInput input) : SV_Target
{
    float4 value = Surface(input);
    // 0x44 uses filtered As. 0x64 uses FIX after testing the fragment's actual alpha.
    float alpha = BlendFactor <= 128 ? (float)BlendFactor : value.a;
    return float4(value.rgb / 255, alpha / 128);
}
uint4 PSInspection(PixelInput input, uint primitiveId : SV_PrimitiveID, bool frontFace : SV_IsFrontFace) : SV_Target
{
    Surface(input);
    if ((InspectionFaces == 1 && !frontFace) || (InspectionFaces == 2 && frontFace)) discard;
    uint depth = asuint(input.Position.z);
    return uint4(InstanceWord, primitiveId + 1u, depth, depth);
}