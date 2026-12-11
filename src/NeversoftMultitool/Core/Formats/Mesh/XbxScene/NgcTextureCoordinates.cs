// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

internal sealed class NgcTextureCoordinates
{
    private static readonly Vector2 Missing = new(float.NaN);
    private readonly List<Vector2>?[] _lanes = new List<Vector2>?[3];

    internal static Vector2 Read(ReadOnlySpan<byte> data, int poolOffset, int index, float divisor)
    {
        var pair = data[(poolOffset + index * 4)..];
        return new Vector2(BinaryPrimitives.ReadInt16BigEndian(pair) / divisor,
            1f - BinaryPrimitives.ReadInt16BigEndian(pair[2..]) / divisor);
    }

    internal void Append(ReadOnlySpan<byte> data, int poolOffset, ReadOnlySpan<int> indices, int vertexIndex, Layout layout)
    {
        for (var i = 0; i < _lanes.Length; i++)
        {
            var index = indices[i];
            var lane = _lanes[i];
            if (lane is null)
            {
                if (index < 0)
                {
                    continue;
                }

                lane = new List<Vector2>(vertexIndex + 1);
                lane.AddRange(Enumerable.Repeat(Missing, vertexIndex));
                _lanes[i] = lane;
            }

            lane.Add(index >= 0 ? Read(data, poolOffset, index, layout.Divisor(i + 1)) : Missing);
        }
    }

    internal Vector2[][] ToArray()
    {
        var last = Array.FindLastIndex(_lanes, static lane => lane is not null);
        if (last < 0)
        {
            return [];
        }

        var result = new Vector2[last + 1][];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = _lanes[i]?.ToArray() ?? [];
        }

        return result;
    }

    // The stock Wii scene setup binds TEX0–TEX3 to this four-byte S/T pool.
    internal readonly record struct Layout(uint Fractions)
    {
        internal static Layout GameCube => new(10);

        internal static Layout ReadWii(int vertexFormat, int activeLanes, uint? vatA, uint? vatB, string context)
        {
            uint fractions = 0;
            for (var lane = 0; lane < 4; lane++)
            {
                if ((activeLanes & (1 << lane)) == 0)
                {
                    continue;
                }

                var format = lane == 0 ? vatA >> 21 : vatB >> (9 * (lane - 1));
                var fraction = format switch
                {
                    uint field when (field & 0xF) == 7 => (field >> 4) & 0x1F, // Two signed 16-bit components.
                    null when vertexFormat >= 2 => (uint)(2 * (vertexFormat - 2)),
                    _ => throw new InvalidDataException($"{context} has unsupported Wii TEX{lane} pool encoding")
                };
                fractions |= fraction << (lane * 8);
            }

            return new Layout(fractions);
        }

        internal float Divisor(int lane) => 1L << (int)((Fractions >> (lane * 8)) & 0x1F);
    }
}
