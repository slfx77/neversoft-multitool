// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
namespace NeversoftMultitool.Rendering;

/// <summary>Implements the existing compatibility renderer's unlit PS1 packet arithmetic on native targets.</summary>
/// <remarks>Packet colors interpolate in screen space. PS1 v4 also interpolates texel addresses in screen space.
/// The historical v3 compatibility profile retains its perspective-correct UVs.
/// A semi-transparent group is drawn twice: its ordinary texels solid, then its STP texels through the group's
/// blend state. With PSX_DISPLAY_TARGET the output stays display-encoded so that blending happens on the values
/// the PS1 frame buffer holds. This does not qualify original-console rasterization, lighting or animation.</remarks>
internal static class PsxV3StaticShader
{
    /// <summary>Gets color and picking programs sharing the same texture-alpha coverage function.</summary>
    internal const string Source = """
        cbuffer SourceConstants : register(b0)
        {
            row_major float4x4 ViewProjection;
            uint InstanceWord;
            uint InspectionFaces;
            uint SurfaceFlags;
            float AlphaCutoff;
        #ifdef PSX_INSPECTION_FILL
            float4 ViewDirection;
        #endif
        };
        Texture2D<float4> SourceTexture : register(t0);
        SamplerState SourceSampler : register(s0);
        struct VertexInput
        {
            float3 Position : POSITION0;
            float2 TexCoord : TEXCOORD0;
            float4 PacketColor : COLOR1;
            float3 PrimitiveFlags : TEXCOORD1;
        };
        struct PixelInput
        {
            float4 Position : SV_Position;
        #ifdef PSX_INSPECTION_FILL
            float3 PosedPosition : TEXCOORD2;
        #endif
        #ifdef PSX_AFFINE_UV
            noperspective float2 TexCoord : TEXCOORD0;
        #else
            float2 TexCoord : TEXCOORD0;
        #endif
            noperspective float4 PacketColor : COLOR1;
            nointerpolation float3 PrimitiveFlags : TEXCOORD1;
        };
        PixelInput VSMain(VertexInput input)
        {
            PixelInput output;
            output.Position = mul(float4(input.Position, 1), ViewProjection);
        #ifdef PSX_INSPECTION_FILL
            output.PosedPosition = input.Position;
        #endif
            output.TexCoord = input.TexCoord;
            output.PacketColor = input.PacketColor;
            output.PrimitiveFlags = input.PrimitiveFlags;
            return output;
        }
        float ToLinear(float value)
        {
            return value <= 0.04045 ? value / 12.92 : pow((value + 0.055) / 1.055, 2.4);
        }
        float DitherValue(float2 position)
        {
            // D3D's SV_Position is already top-left based, matching the compatibility shader's Y inversion.
            uint x = (uint)floor(position.x) & 3u;
            uint y = (uint)floor(position.y) & 3u;
            if (y == 0u) { if (x == 0u) return -4; if (x == 1u) return 0; if (x == 2u) return -3; return 1; }
            if (y == 1u) { if (x == 0u) return 2; if (x == 1u) return -2; if (x == 2u) return 3; return -1; }
            if (y == 2u) { if (x == 0u) return -3; if (x == 1u) return 1; if (x == 2u) return -4; return 0; }
            if (x == 0u) return 3; if (x == 1u) return -1; if (x == 2u) return 2; return -2;
        }
        float3 Quantize5(float3 display8, float dither)
        {
            return clamp(floor((display8 + dither) / 8.0), 0.0, 31.0) / 31.0;
        }
        float4 SampleSurface(PixelInput input)
        {
            float4 texel = (SurfaceFlags & 1u) != 0u
                ? SourceTexture.Sample(SourceSampler, input.TexCoord) : float4(1, 1, 1, 1);
            if ((SurfaceFlags & 2u) != 0u) clip(texel.a - AlphaCutoff);
            // The decoder writes alpha 254 for a CLUT entry whose STP bit is set and 253 for an ordinary entry.
            // An untextured semi-transparent primitive blends everywhere.
            bool marked = (SurfaceFlags & 1u) == 0u || abs(texel.a * 255.0 - 254.0) < 0.5;
            if ((SurfaceFlags & 4u) != 0u && marked) discard;
            if ((SurfaceFlags & 8u) != 0u && !marked) discard;
            return texel;
        }
        #ifdef PSX_INSPECTION_FILL
        float InspectionFill(float3 position)
        {
            // The source packet stream has no lighting normals. A geometric normal makes
            // the fill respond to the camera while keeping the authored shading intact.
            float3 normal = cross(ddx(position), ddy(position));
            float3 towardEye = ViewDirection.xyz - position * ViewDirection.w;
            float lengthProduct = dot(normal, normal) * dot(towardEye, towardEye);
            float facing = saturate(abs(dot(normal, towardEye)) * rsqrt(max(lengthProduct, 1e-24)));
            return 0.40 * facing;
        }
        #endif
        float4 PSColor(PixelInput input) : SV_Target
        {
        #ifdef PSX_INSPECTION_FILL
            float fill = InspectionFill(input.PosedPosition);
        #endif
            float4 texel = SampleSurface(input);
            float3 packet8 = floor(saturate(input.PacketColor.rgb) * 255.0 + 0.0001);
            float dither = DitherValue(input.Position.xy);
            float3 display;
            if (input.PrimitiveFlags.x >= 0.5)
            {
                float3 texel5 = floor(saturate(texel.rgb) * 31.0 + 0.5);
                float3 modulated8 = floor(texel5 * packet8 / 16.0);
                display = Quantize5(modulated8, dither);
            }
            else
            {
                display = Quantize5(packet8, input.PrimitiveFlags.y >= 0.5 ? dither : 0.0);
            }
        #ifdef PSX_INSPECTION_FILL
            // Add fill in proportion to the actual texel or untextured packet color.
            // Black stays black, highlights retain their headroom, and coverage is untouched.
            float3 surfaceColor = input.PrimitiveFlags.x >= 0.5 ? texel.rgb : packet8 / 255.0;
            float headroom = 1.0 - max(display.r, max(display.g, display.b));
            display += fill * headroom * surfaceColor;
        #endif
        #ifdef PSX_DISPLAY_TARGET
            // The UNORM target stores and blends display values, as the PS1 frame buffer does.
            float3 target = display;
        #else
            // Encoding occurs once, in Shared's fixed sRGB color target.
            float3 target = float3(ToLinear(display.r), ToLinear(display.g), ToLinear(display.b));
        #endif
            // ABR 3 adds a quarter of the front color. ABR 0 averages through source alpha.
            if ((SurfaceFlags & 16u) != 0u) target *= 0.25;
            return float4(target, (SurfaceFlags & 32u) != 0u ? 0.5 : 1.0);
        }
        uint4 PSInspection(PixelInput input, uint primitiveId : SV_PrimitiveID, bool frontFace : SV_IsFrontFace) : SV_Target
        {
            SampleSurface(input);
            if ((InspectionFaces == 1 && !frontFace) || (InspectionFaces == 2 && frontFace)) discard;
            uint depth = asuint(input.Position.z);
            return uint4(InstanceWord, primitiveId + 1u, depth, depth);
        }
        """;
}
#endif
