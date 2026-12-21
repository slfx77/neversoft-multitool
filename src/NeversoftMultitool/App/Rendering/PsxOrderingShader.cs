// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
namespace NeversoftMultitool.Rendering;

/// <summary>Ordering-table depth shared by the PS1 and opaque N-Gage native shader routes.</summary>
internal static class PsxOrderingShader
{
    internal const string Source = """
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
        """;
}
#endif
