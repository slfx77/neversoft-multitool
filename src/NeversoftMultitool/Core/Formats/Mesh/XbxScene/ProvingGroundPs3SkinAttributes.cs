// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Five physically ordered pairs of half-float bits from a verified PS3 skin attribute row.</summary>
/// <remarks>The row offsets identify storage locations. Only the base UV's shader input is established.</remarks>
internal sealed class ProvingGroundPs3SkinAttributes
{
    private const int RowStride = 24;
    private const int ComponentsPerVertex = 10;
    private const int PairDataOffset = 4;

    private readonly ushort[] _bits;

    private ProvingGroundPs3SkinAttributes(ushort[] bits) => _bits = bits;

    internal static ReadOnlySpan<int> LaneOffsets => [0x04, 0x08, 0x0C, 0x10, 0x14];
    internal int VertexCount => _bits.Length / ComponentsPerVertex;

    internal ReadOnlySpan<ushort> GetVertexBits(int vertexIndex) =>
        _bits.AsSpan(checked(vertexIndex * ComponentsPerVertex), ComponentsPerVertex);

    internal static bool Matches(int stride, ReadOnlySpan<byte> declaration)
    {
        // Scope raw preservation to the exact declaration bytes observed on the retail layered skin.
        ReadOnlySpan<byte> retailDeclaration = [0x01, 0x55, 0x05, 0xFE, 0x14, 0x18, 0x24, 0x20];
        return stride == RowStride && declaration.SequenceEqual(retailDeclaration);
    }

    internal static ProvingGroundPs3SkinAttributes? TryRead(ReadOnlySpan<byte> rows, int vertexCount)
    {
        if (vertexCount <= 0 || (long)vertexCount * RowStride != rows.Length)
        {
            return null;
        }

        var bits = new ushort[checked(vertexCount * ComponentsPerVertex)];
        for (var vertexIndex = 0; vertexIndex < vertexCount; vertexIndex++)
        {
            var firstPair = vertexIndex * RowStride + PairDataOffset;
            var firstComponent = vertexIndex * ComponentsPerVertex;
            for (var component = 0; component < ComponentsPerVertex; component++)
            {
                var value = BinaryPrimitives.ReadUInt16BigEndian(rows[(firstPair + component * sizeof(ushort))..]);
                if (!Half.IsFinite(BitConverter.UInt16BitsToHalf(value)))
                {
                    return null;
                }

                bits[firstComponent + component] = value;
            }
        }

        return new ProvingGroundPs3SkinAttributes(bits);
    }
}
