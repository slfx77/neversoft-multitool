// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

/// <summary>Preserves the four authored VIF lanes and decodes THAW's unposed volume input.</summary>
internal readonly record struct Ps2ShadowRecord(uint X, uint Y, uint Z, uint W, int LaneBytes)
{
    internal Vector3 Position => new(Coordinate(X), Coordinate(Y), Coordinate(Z));

    /// <summary>VU1 quadword base for the narrow input's four transform rows, read at base plus 5 through 8.</summary>
    internal int? MatrixBase => LaneBytes == 2 ? (int)(W & 0x3FF) : null;

    internal static Ps2ShadowRecord Read(ReadOnlySpan<byte> record, int laneBytes)
    {
        return new Ps2ShadowRecord(ReadLane(record, laneBytes), ReadLane(record[laneBytes..], laneBytes),
            ReadLane(record[(2 * laneBytes)..], laneBytes), ReadLane(record[(3 * laneBytes)..], laneBytes), laneBytes);
    }

    private static uint ReadLane(ReadOnlySpan<byte> data, int laneBytes) => laneBytes == 2
        ? BinaryPrimitives.ReadUInt16LittleEndian(data)
        : BinaryPrimitives.ReadUInt32LittleEndian(data);

    // The narrow VU1 loop sign-extends via V4_16, then runs ITOF4 on the coordinate lanes.
    private float Coordinate(uint bits) => LaneBytes == 2
        ? unchecked((short)bits) / 16f
        : BitConverter.UInt32BitsToSingle(bits);
}
