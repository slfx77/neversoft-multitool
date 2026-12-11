// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>Downhill Jam's first KDT collision tree and the barrel constructor's vertical ray.</summary>
internal sealed class NdsCollisionGroundTree(uint[] nodes, ushort[] leafFaces)
{
    private const int HeaderSize = 0x20;
    private const uint LeafBit = 0x80000000;
    private const ushort EndOfLeaf = ushort.MaxValue;

    internal static NdsCollisionGroundTree? TryRead(ReadOnlySpan<byte> data, int faceCount)
    {
        if (data.Length < HeaderSize || data.Length % sizeof(ushort) != 0 || !data.StartsWith("KDT\x01"u8))
            return null;

        int nodeCount = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        if (nodeCount is <= 0 or > 0x8001 || nodeCount > (data.Length - HeaderSize) / sizeof(uint))
            return null;

        int leafStart = HeaderSize + nodeCount * sizeof(uint);
        var faces = new ushort[(data.Length - leafStart) / sizeof(ushort)];
        var endsInLeaf = new bool[faces.Length];
        for (int i = faces.Length - 1; i >= 0; i--)
        {
            var face = BinaryPrimitives.ReadUInt16LittleEndian(data[(leafStart + i * sizeof(ushort))..]);
            faces[i] = face;
            endsInLeaf[i] = face == EndOfLeaf ||
                face < faceCount && i + 1 < faces.Length && face < faces[i + 1] && endsInLeaf[i + 1];
        }

        var decoded = new uint[nodeCount];
        var hasParent = new bool[nodeCount];
        for (int i = 0; i < decoded.Length; i++)
        {
            var word = BinaryPrimitives.ReadUInt32LittleEndian(data[(HeaderSize + i * sizeof(uint))..]);
            decoded[i] = word;
            if ((word & LeafBit) != 0)
            {
                var offset = word & ~LeafBit;
                if (offset >= (uint)faces.Length || !endsInLeaf[offset])
                    return null;
            }
            else
            {
                int left = (int)(word >> 16);
                if (left <= i || left + 1 >= nodeCount || hasParent[left] || hasParent[left + 1])
                    return null;
                hasParent[left] = hasParent[left + 1] = true;
            }
        }

        return new NdsCollisionGroundTree(decoded, faces);
    }

    internal bool TryGetHeight(int x, int y, int z, IReadOnlyList<Vector3> vertices,
        IReadOnlyList<NdsCollisionFace> faces, out int ground)
    {
        const int above = 18 << 12;
        const int below = 300 << 12;
        ground = z;
        if (z > int.MaxValue - above || z < int.MinValue + below)
            return false;

        int top = z + above;
        int bottom = z - below;
        var stack = new Stack<(int Index, int Axis)>();
        var testedFaces = new HashSet<ushort>();
        int? highest = null;
        stack.Push((0, 0));
        while (stack.TryPop(out var node))
        {
            var word = nodes[node.Index];
            if ((word & LeafBit) == 0)
            {
                int split = unchecked((short)word) << 10;
                int left = (int)(word >> 16);
                int next = (node.Axis + 1) % 3;
                int minimum = node.Axis == 0 ? x : node.Axis == 1 ? y : bottom;
                int maximum = node.Axis == 2 ? top : minimum;
                if (maximum >= split) stack.Push((left + 1, next));
                if (minimum <= split) stack.Push((left, next));
                continue;
            }

            for (int i = (int)(word & ~LeafBit); leafFaces[i] != EndOfLeaf; i++)
            {
                ushort faceIndex = leafFaces[i];
                var face = faces[faceIndex];
                // Initial world group mask is zero. The constructor requests no face identity.
                if ((face.Surface >> 8) != 0 || !testedFaces.Add(faceIndex))
                    continue;

                var height = NdsCollisionFile.IntersectGroundRay(x, y, top, bottom,
                    vertices[face.V0], vertices[face.V1], vertices[face.V2]);
                if (height is int hit && (!highest.HasValue || hit > highest.Value))
                    highest = hit;
            }
        }

        ground = highest ?? z;
        return true;
    }
}
