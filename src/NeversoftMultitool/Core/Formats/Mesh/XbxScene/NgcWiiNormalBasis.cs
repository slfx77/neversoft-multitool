// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Original GX normal and both additional basis vectors in one compact vertex slot.</summary>
internal readonly record struct NgcWiiNormalBasis(Vector3 Normal, Vector3 Tangent, Vector3 Binormal)
{
    internal static Vector3 ReadPackedVector(ReadOnlySpan<byte> pool, int index)
    {
        var item = pool.Slice(index * 6, 6);
        return new Vector3(BinaryPrimitives.ReadInt16BigEndian(item), BinaryPrimitives.ReadInt16BigEndian(item[2..]),
            BinaryPrimitives.ReadInt16BigEndian(item[4..])) / 16384f;
    }
}

/// <summary>GX NBT3 stores separate base indices and addresses successive members after each base.</summary>
internal readonly record struct NgcWiiNormalBasisIndices(int Tangent, int Binormal)
{
    internal bool IsPresent => Tangent > 0;

    internal static NgcWiiNormalBasisIndices Read(ReadOnlySpan<byte> data, ref int offset, int count, string context)
    {
        var tangentBase = BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
        var binormalBase = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 2)..]);
        offset += 4;
        if ((tangentBase, binormalBase) is (ushort.MaxValue, ushort.MaxValue - 1) or (0, ushort.MaxValue))
        {
            return default;
        }

        var tangent = tangentBase + 1;
        var binormal = binormalBase + 2;
        if (tangent >= count || binormal >= count)
        {
            throw new InvalidDataException($"{context} GX basis addresses {tangent}/{binormal} outside the {count}-entry normal pool.");
        }

        return new NgcWiiNormalBasisIndices(tangent, binormal);
    }
}
