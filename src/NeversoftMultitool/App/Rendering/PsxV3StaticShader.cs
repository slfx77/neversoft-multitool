// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
namespace NeversoftMultitool.Rendering;

/// <summary>Implements the existing compatibility renderer's unlit PS1 packet arithmetic on native targets.</summary>
/// <remarks>Packet colors interpolate in screen space. PS1 v4 can also interpolate texel addresses in screen space,
/// as the console does, when the surface flags ask for warped textures (64); the historical v3 compatibility profile
/// retains its perspective-correct UVs. The console's 15-bit frame buffer and its dither apply when the surface flags
/// ask for reduced colors (128); otherwise the same display value keeps its precision.
/// <see cref="NeversoftMultitool.Core.Rendering.OriginalHardwareLook" /> names both.
/// A semi-transparent group is drawn twice: its ordinary texels solid, then its STP texels through the group's
/// blend state. With PSX_DISPLAY_TARGET the output stays display-encoded so that blending happens on the values
/// the PS1 frame buffer holds. With PSX_SPRITE_CORNER the vertex stage places each vertex as the PS1 block path
/// places a sprite corner: at its anchor's depth, moved in the image plane across the anchor-to-mate line; see
/// <see cref="NeversoftMultitool.Core.Formats.Mesh.Conversion.PsxSpriteCornerProjection" />, whose ExpandInClip is
/// the same arithmetic. With PSX_ORDERING each pixel's depth is its face's ordering-table key
/// (<see cref="PsxOrderingDraw" />; <see cref="NeversoftMultitool.Core.Formats.Mesh.Conversion.PsxSceneOrdering.Key" />
/// is the same arithmetic on the CPU). That stage assumes a symmetric perspective lens behind a rigid view and a node of uniform
/// scale, which the route checks before each draw. This does not qualify original-console rasterization, lighting
/// or animation.</remarks>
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
        #ifdef PSX_SPRITE_CORNER
            // The node's world transform, then c and s of the corner rule in x and y.
            row_major float4x4 SpriteWorld;
            float4 SpriteScale;
        #endif
        #ifdef PSX_ORDERING
            // The camera and the raw depth units per level unit, the camera's forward axis, then the placed
            // primitive's first record and the build's negative-depth rule.
            float4 OrderEye;
            float4 OrderForward;
            uint4 OrderWords;
        #endif
        };
        Texture2D<float4> SourceTexture : register(t0);
        SamplerState SourceSampler : register(s0);
        #ifdef PSX_ORDERING
        // One record per triangle: its face's four corners in the level, with the bias, the rank and the flags in w.
        struct OrderFace { float4 A; float4 B; float4 C; float4 D; };
        StructuredBuffer<OrderFace> OrderFaces : register(t2);
        float OrderReach(float3 corner)
        {
            // Depth along the forward axis in raw units, truncated as the GTE shifts it.
            return floor(dot(corner - OrderEye.xyz, OrderForward.xyz) * OrderEye.w);
        }
        float OrderKey(uint primitiveId)
        {
            OrderFace face = OrderFaces[OrderWords.x + primitiveId];
            int bias = asint(face.A.w);
            // A background face sits at 0x7FFF; any other takes its farthest corner, saturated to 16 bits as IR3 is.
            bool background = (asuint(face.C.w) & 1u) != 0u;
            float reach = background ? 32767.0 : max(max(OrderReach(face.A.xyz), OrderReach(face.B.xyz)),
                max(OrderReach(face.C.xyz), OrderReach(face.D.xyz)));
            int biased = (int)clamp(reach, -32768.0, 32767.0) + bias;
            uint entry;
            if (biased < 0)
            {
                entry = (OrderWords.y & 1u) != 0u ? 0u : 4095u;
            }
            else if (background && biased >= 16380)
            {
                // The sky in the console's last entry, where it is painted first: behind every far entry.
                entry = 8063u;
            }
            else if (background || reach + bias <= 16383.0)
            {
                entry = (uint)min(biased, 16383) >> 2;
            }
            else
            {
                // Past the table's reach, where the game's camera never leaves a face: a far entry by log depth.
                entry = 4096u + (uint)min(3966.0, floor(log2((reach + bias) / 16384.0) * 256.0));
            }
            // The entry, then the rank: a smaller key is painted later. The bit pattern keeps the depth normal.
            return asfloat(0x00800000u + ((entry << 17) | asuint(face.B.w)));
        }
        #define PSX_ORDER_COLOR_ARGS , uint orderPrimitive : SV_PrimitiveID, out float orderDepth : SV_Depth
        #define PSX_ORDER_COLOR_WRITE orderDepth = OrderKey(orderPrimitive);
        #define PSX_ORDER_INSPECTION_ARGS , out float orderDepth : SV_Depth
        #define PSX_ORDER_INSPECTION_WRITE orderDepth = OrderKey(primitiveId);
        #else
        #define PSX_ORDER_COLOR_ARGS
        #define PSX_ORDER_COLOR_WRITE
        #define PSX_ORDER_INSPECTION_ARGS
        #define PSX_ORDER_INSPECTION_WRITE
        #endif
        struct VertexInput
        {
            float3 Position : POSITION0;
            float2 TexCoord : TEXCOORD0;
            float4 PacketColor : COLOR1;
            float3 PrimitiveFlags : TEXCOORD1;
        #ifdef PSX_SPRITE_CORNER
            // Mesh-space anchor with the signed half-width in w, and mesh-space mate.
            float4 SpriteAnchor : TEXCOORD3;
            float4 SpriteMate : TEXCOORD4;
        #endif
        };
        struct PixelInput
        {
            float4 Position : SV_Position;
        #ifdef PSX_INSPECTION_FILL
            float3 PosedPosition : TEXCOORD2;
        #endif
            float2 TexCoord : TEXCOORD0;
        #ifdef PSX_AFFINE_UV
            noperspective float2 AffineTexCoord : TEXCOORD5;
        #endif
            noperspective float4 PacketColor : COLOR1;
            nointerpolation float3 PrimitiveFlags : TEXCOORD1;
            // The near plane, kept when a background pipeline turns depth clipping off to draw past the far plane.
            float ClipNear : SV_ClipDistance0;
        };
        PixelInput VSMain(VertexInput input)
        {
            PixelInput output;
        #ifdef PSX_SPRITE_CORNER
            // The posed position is the head-on bake and is not drawn. The corner sits at its anchor's depth,
            // moved across the anchor-to-mate line as that line appears on screen.
            float4 anchorWorld = mul(float4(input.SpriteAnchor.xyz, 1), SpriteWorld);
            float4 mateWorld = mul(float4(input.SpriteMate.xyz, 1), SpriteWorld);
            float sigma = length(SpriteWorld._11_12_13);
            float4 anchorClip = mul(anchorWorld, ViewProjection);
            float4 mateClip = mul(mateWorld, ViewProjection);
            float3 clipRight = ViewProjection._11_21_31;
            float3 clipUp = ViewProjection._12_22_32;
            float p00 = length(clipRight);
            float p11 = length(clipUp);
            // The screen difference times both clip w's: while both ends are in front it points the same way, and
            // when one end is behind the camera plane it does not turn the corner to the other side of the axis.
            float du = (mateClip.x * anchorClip.w - anchorClip.x * mateClip.w) / p00;
            float dv = (mateClip.y * anchorClip.w - anchorClip.y * mateClip.w) / p11;
            float n = sqrt(SpriteScale.y * du * SpriteScale.y * du + dv * dv);
            // An axis with no length on screen leaves the corner on its anchor.
            float2 across = n > 0.0
                ? sigma * input.SpriteAnchor.w * float2(SpriteScale.x * dv, -SpriteScale.y * du) / n
                : float2(0.0, 0.0);
            output.Position = anchorClip + float4(p00 * across.x, p11 * across.y, 0.0, 0.0);
        #ifdef PSX_INSPECTION_FILL
            // The fill reads the surface that is drawn: the corner's own world position.
            output.PosedPosition = anchorWorld.xyz + across.x * clipRight / p00 + across.y * clipUp / p11;
        #endif
        #else
            output.Position = mul(float4(input.Position, 1), ViewProjection);
        #ifdef PSX_INSPECTION_FILL
            output.PosedPosition = input.Position;
        #endif
        #endif
            output.ClipNear = output.Position.z;
            output.TexCoord = input.TexCoord;
        #ifdef PSX_AFFINE_UV
            output.AffineTexCoord = input.TexCoord;
        #endif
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
        float3 FullColor(float3 display8)
        {
            // The same display value before the 15-bit buffer cuts it: d / 248 is the 5-bit value d / 8 / 31.
            return saturate(display8 / 248.0);
        }
        float4 SampleSurface(PixelInput input)
        {
        #ifdef PSX_AFFINE_UV
            float2 address = (SurfaceFlags & 64u) != 0u ? input.AffineTexCoord : input.TexCoord;
        #else
            float2 address = input.TexCoord;
        #endif
            float4 texel = (SurfaceFlags & 1u) != 0u
                ? SourceTexture.Sample(SourceSampler, address) : float4(1, 1, 1, 1);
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
        float4 PSColor(PixelInput input PSX_ORDER_COLOR_ARGS) : SV_Target
        {
            PSX_ORDER_COLOR_WRITE
        #ifdef PSX_INSPECTION_FILL
            float fill = InspectionFill(input.PosedPosition);
        #endif
            float4 texel = SampleSurface(input);
            float3 packet8 = floor(saturate(input.PacketColor.rgb) * 255.0 + 0.0001);
            float3 packetFull = saturate(input.PacketColor.rgb) * 255.0;
            bool reduced = (SurfaceFlags & 128u) != 0u;
            float dither = DitherValue(input.Position.xy);
            float3 display;
            if (input.PrimitiveFlags.x >= 0.5)
            {
                float3 texel5 = floor(saturate(texel.rgb) * 31.0 + 0.5);
                float3 modulated8 = floor(texel5 * packet8 / 16.0);
                display = reduced ? Quantize5(modulated8, dither) : FullColor(texel5 * packetFull / 16.0);
            }
            else
            {
                display = reduced ? Quantize5(packet8, input.PrimitiveFlags.y >= 0.5 ? dither : 0.0)
                    : FullColor(packetFull);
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
        uint4 PSInspection(PixelInput input, uint primitiveId : SV_PrimitiveID, bool frontFace : SV_IsFrontFace
            PSX_ORDER_INSPECTION_ARGS) : SV_Target
        {
            PSX_ORDER_INSPECTION_WRITE
            SampleSurface(input);
            if ((InspectionFaces == 1 && !frontFace) || (InspectionFaces == 2 && frontFace)) discard;
            uint depth = asuint(input.Position.z);
            return uint4(InstanceWord, primitiveId + 1u, depth, depth);
        }
        """;
}
#endif
