// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Identifies the eight undefined U values on the original Xbox 360 Bedroom draws.</summary>
internal static class ProvingGroundBedroomUvs
{
    internal static bool IsUndefinedCorner(uint material, int vertexCount, int indexCount, int vertex, Vector2 uv) =>
        uv.Y == 1f && float.IsNaN(uv.X) && BitConverter.HalfToUInt16Bits((Half)uv.X) == 0x7FFF &&
        (material, vertexCount, indexCount) switch
        {
            (0x2DCC2FE7, 58, 156) => vertex is 6 or 14 or 16 or 18,
            (0x04D04E8B, 122, 324) => vertex is 70 or 78 or 80 or 82,
            _ => false
        };
}
