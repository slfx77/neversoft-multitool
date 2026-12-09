// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
namespace NeversoftMultitool.Rendering;

/// <summary>Draws a static v6 surface: prepared portable colour, optionally pulsed, with texture-alpha coverage.</summary>
/// <remarks>v6 PC/DC modulation uses ordinary display components, not the PS1's 128-neutral packet scale. With
/// PSX_COLOUR_PULSE the vertex stage samples the retained pulse table on the surface clock
/// (<see cref="PsxNativeColourPulseShader" />).</remarks>
internal static class PsxV6StaticShader
{
    /// <summary>Gets colour and picking programs sharing the same texture-alpha coverage function.</summary>
    internal const string Source = """
        cbuffer SourceConstants : register(b0)
        {
            row_major float4x4 ViewProjection;
            uint InstanceWord;
            uint InspectionFaces;
            uint SurfaceFlags;
            float AlphaCutoff;
            #ifdef PSX_COLOUR_PULSE
            uint SurfaceFrame;
            #endif
        };
        Texture2D<float4> SourceTexture : register(t0);
        SamplerState SourceSampler : register(s0);
        struct VertexInput
        {
            float3 Position : POSITION0; float4 Color : COLOR0; float2 TexCoord : TEXCOORD0;
            #ifdef PSX_COLOUR_PULSE
            uint PulseCode : COLOR2;
            #endif
        };
        struct PixelInput { float4 Position : SV_Position; float3 DisplayColor : COLOR0; float2 TexCoord : TEXCOORD0; };
        float ToDisplay(float value)
        {
            return value <= 0.0031308 ? 12.92 * value : 1.055 * pow(value, 1.0 / 2.4) - 0.055;
        }
        float ToLinear(float value)
        {
            return value <= 0.04045 ? value / 12.92 : pow((value + 0.055) / 1.055, 2.4);
        }
        PixelInput VSMain(VertexInput input)
        {
            PixelInput output;
            output.Position = mul(float4(input.Position, 1), ViewProjection);
            // The parser's portable color was linearized per source corner. Undo that before interpolation.
            float4 color = input.Color;
            #ifdef PSX_COLOUR_PULSE
            color = SamplePulse(color, input.PulseCode, SurfaceFrame);
            #endif
            output.DisplayColor = float3(ToDisplay(color.r), ToDisplay(color.g), ToDisplay(color.b));
            output.TexCoord = input.TexCoord;
            return output;
        }
        float4 SampleSurface(PixelInput input)
        {
            // v6 PC/DC modulation uses ordinary display components, not PS1's 128-neutral packet scale.
            float4 texel = (SurfaceFlags & 1u) != 0u
                ? SourceTexture.Sample(SourceSampler, input.TexCoord) : float4(1, 1, 1, 1);
            if ((SurfaceFlags & 2u) != 0u) clip(texel.a - AlphaCutoff);
            return texel;
        }
        float4 PSColor(PixelInput input) : SV_Target
        {
            float4 texel = SampleSurface(input);
            // Shared's sRGB target performs the final encoding after display-domain modulation.
            float3 color = saturate(texel.rgb * saturate(input.DisplayColor));
            return float4(ToLinear(color.r), ToLinear(color.g), ToLinear(color.b), 1);
        }
        uint4 PSInspection(PixelInput input, uint primitiveId : SV_PrimitiveID, bool frontFace : SV_IsFrontFace) : SV_Target
        {
            // The same texture, sampler and cutoff leave holes out of both color depth and picking.
            SampleSurface(input);
            if ((InspectionFaces == 1 && !frontFace) || (InspectionFaces == 2 && frontFace)) discard;
            uint depth = asuint(input.Position.z);
            return uint4(InstanceWord, primitiveId + 1u, depth, depth);
        }
        """;
}
#endif
