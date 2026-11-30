// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

internal readonly record struct Ps2WorldzoneLeafBounds(Ps2WorldzoneNodeBounds Sector, Ps2WorldzoneNodeBounds Leaf);

/// <summary>Original sphere and world-axis half extents at CGeomNode +0x00 and +0x10.</summary>
internal readonly record struct Ps2WorldzoneNodeBounds(Vector3 Center, float Radius, Vector3 HalfExtents)
{
    internal static Ps2WorldzoneNodeBounds? Read(ReadOnlySpan<byte> node)
    {
        var center = Vector(node);
        var radius = BinaryPrimitives.ReadSingleLittleEndian(node[12..]);
        var half = Vector(node[16..]);
        return float.IsFinite(center.X) && float.IsFinite(center.Y) && float.IsFinite(center.Z) &&
            float.IsFinite(radius) && radius >= 0 && float.IsFinite(half.X) && float.IsFinite(half.Y) &&
            float.IsFinite(half.Z) && half.X >= 0 && half.Y >= 0 && half.Z >= 0
            ? new Ps2WorldzoneNodeBounds(center, radius, half) : null;
    }

    private static Vector3 Vector(ReadOnlySpan<byte> bytes) => new(BinaryPrimitives.ReadSingleLittleEndian(bytes),
        BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]), BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]));
}
