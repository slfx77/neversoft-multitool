// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
namespace NeversoftMultitool.Rendering;

/// <summary>Draws the opaque faces of an N-Gage level with the pixel arithmetic of the port's software GPU.</summary>
/// <remarks>
///     The pixel stage reads its triangle's face record by primitive id
///     (<see cref="NeversoftMultitool.Core.Formats.Mesh.Conversion.NgageLevelFaces" />), projects the face's corners as
///     the vertex stage does, and evaluates the face as the port does: the back-face test on the whole face, the ring's
///     edges at the pixel's row, the shade tables and the 4-bit channels.
///     <see cref="NeversoftMultitool.Core.Formats.Mesh.Conversion.NgageRasterArithmetic" /> is the same arithmetic on the
///     CPU. The output is display-encoded c4 &lt;&lt; 4 in a UNORM target, without dither. The rasterizer only decides
///     which pixels a face covers: its two triangles, which cover a convex quad's ring.
/// </remarks>
internal static class NgageLevelShader
{
    /// <summary>The root constant words the programs read.</summary>
    internal const int ConstantWordCount = 40;

    /// <summary>Gets the colour and picking programs, which share the face evaluation.</summary>
    internal const string Source = $$"""
        cbuffer NgageConstants : register(b0)
        {
            row_major float4x4 ViewProjection;
            uint InstanceWord;
            uint InspectionFaces;
            // 1 when clockwise screen triangles face front.
            uint FaceWinding;
            uint FirstFace;
            // The node's world transform times ViewProjection, for the record's corners.
            row_major float4x4 FaceToClip;
            // The viewport's origin and size in target pixels.
            float4 Viewport;
        #ifdef PSX_ORDERING
            float4 OrderEye;
            float4 OrderForward;
            uint4 OrderWords;
        #endif
        };
        Texture2D<float4> SourceTexture : register(t0);
        SamplerState SourceSampler : register(s0);
        // One record per triangle: the face's corners in the ring order v1, v0, v2, v3; per corner u | v << 16 as
        // signed texels and R | G << 8 | B << 16; then the flags, the corner count and the triangle's role.
        struct NgageFace { float4 P0; float4 P1; float4 P2; float4 P3; uint4 Uv; uint4 Rgb; uint4 Info; };
        StructuredBuffer<NgageFace> Faces : register(t1);
        #ifdef PSX_ORDERING
        {{PsxOrderingShader.Source}}
        #define NGAGE_ORDER_ARGS , out float orderDepth : SV_Depth
        #define NGAGE_ORDER_WRITE orderDepth = OrderKey(primitiveId);
        #else
        #define NGAGE_ORDER_ARGS
        #define NGAGE_ORDER_WRITE
        #endif
        // Row 3 of the gamma table at 0x4DC3CC, which the start routine selects (0x44F064).
        static const uint GammaRow3[32] =
        {
            0x00, 0x06, 0x0A, 0x0D, 0x10, 0x13, 0x15, 0x18, 0x1A, 0x1C, 0x1E, 0x20, 0x22, 0x24, 0x25, 0x27,
            0x29, 0x2A, 0x2C, 0x2E, 0x2F, 0x31, 0x32, 0x34, 0x35, 0x37, 0x38, 0x39, 0x3B, 0x3C, 0x3E, 0x3F
        };
        // The accumulator start biases, in units of one: 0xFF000, 0x7F000, 0x5F000 and 0xF0000 over 1 << 20.
        static const float IntensityBias = 1044480.0 / 1048576.0;
        static const float GouraudUvBias = 520192.0 / 1048576.0;
        static const float FlatUvBias = 389120.0 / 1048576.0;
        static const float UntexturedBias = 983040.0 / 1048576.0;
        static const uint TexturedFace = 1u;
        static const uint GouraudFace = 2u;
        static const uint PolygonFace = 4u;
        struct VertexInput
        {
            float3 Position : POSITION0;
        };
        struct PixelInput
        {
            float4 Position : SV_Position;
        };
        PixelInput VSMain(VertexInput input)
        {
            PixelInput output;
            output.Position = mul(float4(input.Position, 1), ViewProjection);
            return output;
        }
        // One of the 64 shade tables built at start (0x49052C): min(15, ((8k + 7)(8c5 + 7)) >> 12).
        uint Shade(uint c5, uint k)
        {
            return min(15u, ((8u * k + 7u) * (8u * c5 + 7u)) >> 12);
        }
        // NCLIP's form in pixels with y down: positive when the triangle turns clockwise.
        float Area(float2 a, float2 b, float2 c)
        {
            return (b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y);
        }
        bool Front(float area)
        {
            return FaceWinding != 0u ? area > 0.0 : area < 0.0;
        }
        // The edge walker's value at a pixel (0x4970F8, 0x497688): where the ring's left and right edges cross the
        // pixel's row, then linear across the span. Row and span position are held inside the ring.
        float3 Across(float2 ring[4], float3 values[4], uint count, float2 pixel)
        {
            float top = ring[0].y;
            float bottom = ring[0].y;
            for (uint corner = 1u; corner < count; corner++)
            {
                top = min(top, ring[corner].y);
                bottom = max(bottom, ring[corner].y);
            }
            float y = clamp(pixel.y, top, bottom);
            float left = 3.0e38;
            float right = -3.0e38;
            float3 leftValue = values[0];
            float3 rightValue = values[0];
            for (uint edge = 0u; edge < count; edge++)
            {
                uint next = edge + 1u == count ? 0u : edge + 1u;
                float2 a = ring[edge];
                float2 b = ring[next];
                if (a.y == b.y || y < min(a.y, b.y) || y > max(a.y, b.y)) continue;
                float t = (y - a.y) / (b.y - a.y);
                float x = a.x + (b.x - a.x) * t;
                float3 value = values[edge] + (values[next] - values[edge]) * t;
                if (x < left)
                {
                    left = x;
                    leftValue = value;
                }
                if (x > right)
                {
                    right = x;
                    rightValue = value;
                }
            }
            float s = right > left ? clamp((pixel.x - left) / (right - left), 0.0, 1.0) : 0.0;
            return leftValue + (rightValue - leftValue) * s;
        }
        // The face's 4-bit channels at a pixel, or a discard where the port draws nothing.
        float3 Evaluate(float2 pixel, uint primitiveId)
        {
            NgageFace face = Faces[FirstFace + primitiveId];
            uint flags = face.Info.x;
            uint corners = face.Info.y;
            float4 projected[4];
            projected[0] = mul(face.P0, FaceToClip);
            projected[1] = mul(face.P1, FaceToClip);
            projected[2] = mul(face.P2, FaceToClip);
            projected[3] = mul(face.P3, FaceToClip);
            float2 screen[4];
            for (uint corner = 0u; corner < 4u; corner++)
            {
                // A face reaching past the near plane is left out whole: the port's subdivision and near clip
                // (0x407670, 0x407BD8) were not read.
                if (projected[corner].w <= 0.0 || projected[corner].z < 0.0) discard;
                float2 ndc = projected[corner].xy / projected[corner].w;
                screen[corner] = Viewport.xy + float2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5) * Viewport.zw;
            }
            // The engine's cull (0x408504-0x408574): a triangle is drawn when NCLIP > 0, a quad when either half is.
            bool drawn = Front(Area(screen[1], screen[2], screen[0])) ||
                (corners == 4u && Front(Area(screen[0], screen[2], screen[3])));
            if (!drawn) discard;
            // The opaque 4/8-bit fast path walks a textured quad's whole ring; the generic path draws an untextured
            // quad as (v1, v0, v2) and (v1, v2, v3) (0x490710).
            uint count = (flags & PolygonFace) != 0u ? 4u : 3u;
            uint4 order = (flags & PolygonFace) != 0u ? uint4(0u, 1u, 2u, 3u)
                : face.Info.z == 2u ? uint4(0u, 2u, 3u, 3u) : uint4(0u, 1u, 2u, 2u);
            bool textured = (flags & TexturedFace) != 0u;
            float2 ring[4];
            float3 values[4];
            for (uint slot = 0u; slot < 4u; slot++)
            {
                uint source = order[slot];
                uint uv = face.Uv[source];
                uint rgb = face.Rgb[source];
                ring[slot] = screen[source];
                values[slot] = textured
                    ? float3((float)(asint(uv << 16) >> 16), (float)(asint(uv) >> 16), (float)(rgb & 255u))
                    : float3((float)(rgb & 255u), (float)((rgb >> 8) & 255u), (float)((rgb >> 16) & 255u));
            }
            float3 at = Across(ring, values, count, pixel);
            // A flat face draws its first colour word, corner v0's, which is the record's second corner.
            uint first = face.Rgb.y;
            if (textured)
            {
                bool flatFace = (flags & GouraudFace) == 0u;
                // U and V start at c << 20 | 0x5F000 on the flat fast path and | 0x7F000 otherwise; a texel is acc >> 20.
                float2 texel = floor(at.xy + (flatFace ? FlatUvBias : GouraudUvBias));
                uint width;
                uint height;
                SourceTexture.GetDimensions(width, height);
                float4 sampled = SourceTexture.SampleLevel(SourceSampler, (texel + 0.5) / float2(width, height), 0.0);
                // The decoded colour key.
                if (sampled.a * 255.0 < 0.5) discard;
                // The level is I >> 3: the flat command word's R (0x497688), or the gouraud accumulator started with
                // 0xFF000 (0x4970F8). k is the gamma row's entry for it (0x472050).
                uint level = flatFace ? (first & 255u) >> 3 : (uint)clamp(floor((at.z + IntensityBias) / 8.0), 0.0, 31.0);
                uint k = GammaRow3[level];
                // The decoder wrote each 5-bit channel as c5 * 255 / 31.
                uint3 c5 = (uint3)floor(saturate(sampled.rgb) * 31.0 + 0.5);
                return float3(Shade(c5.r, k), Shade(c5.g, k), Shade(c5.b, k));
            }
            // An untextured face: c8 >> 4 when flat (0x494E14); otherwise the accumulator started at
            // c * 0x100000 + 0xF0000, read as acc >> 24 (0x495378).
            if ((flags & GouraudFace) == 0u)
            {
                return float3((first & 255u) >> 4, ((first >> 8) & 255u) >> 4, ((first >> 16) & 255u) >> 4);
            }
            return clamp(floor((at + UntexturedBias) / 16.0), 0.0, 15.0);
        }
        float4 PSColor(PixelInput input, uint primitiveId : SV_PrimitiveID NGAGE_ORDER_ARGS) : SV_Target
        {
            NGAGE_ORDER_WRITE
            // The display rule of the port's BMP writer (0x490010): c4 << 4.
            return float4(Evaluate(input.Position.xy, primitiveId) * 16.0 / 255.0, 1.0);
        }
        uint4 PSInspection(PixelInput input, uint primitiveId : SV_PrimitiveID, bool frontFace : SV_IsFrontFace NGAGE_ORDER_ARGS) : SV_Target
        {
            Evaluate(input.Position.xy, primitiveId);
            if ((InspectionFaces == 1 && !frontFace) || (InspectionFaces == 2 && frontFace)) discard;
            NGAGE_ORDER_WRITE
            uint depth = asuint(input.Position.z);
            return uint4(InstanceWord, primitiveId + 1u, depth, depth);
        }
        """;
}
#endif
