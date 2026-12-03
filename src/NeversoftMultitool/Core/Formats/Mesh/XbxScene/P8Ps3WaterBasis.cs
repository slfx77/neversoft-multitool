// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>The uniform NORMAL and Binormal0 inputs of the retail Cartoon Water draw.</summary>
internal readonly record struct P8Ps3WaterBasis(Vector3 Normal, Vector3 Binormal)
{
    internal const uint Material = 0x9056FB00;

    internal static P8Ps3WaterBasis? Read(ReadOnlySpan<byte> vertices)
    {
        const int stride = 28;
        if (vertices.Length != 10 * stride)
        {
            return null;
        }
        // The Water vertex program reads ATTR2 and ATTR1 respectively, and
        // constructs the tangent from cross(normal, binormal). The scoped
        // export uses a uniform basis, so a different lane disqualifies it.
        for (var i = 0; i < vertices.Length; i += stride)
        {
            if (BinaryPrimitives.ReadUInt32BigEndian(vertices[(i + 12)..]) != 0x001FF800 ||
                BinaryPrimitives.ReadUInt32BigEndian(vertices[(i + 16)..]) != 0x7FC00000)
            {
                return null;
            }
        }
        return new(Vector3.UnitY, Vector3.UnitZ);
    }
}
