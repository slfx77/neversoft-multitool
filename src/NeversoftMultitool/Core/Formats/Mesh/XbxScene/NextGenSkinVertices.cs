using System.Numerics;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.NextGenSceneBinary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Reads native skinning batches and their destination vertices for the later console releases.</summary>
internal static class NextGenSkinVertices
{
    internal static XbxVertex[] Read(
        byte[] data,
        int descriptor,
        int vertexCount,
        bool scatterToRsxSlots,
        out int batchCount)
    {
        batchCount = 0;
        if (vertexCount <= 0 || descriptor < 0 || descriptor > data.Length - BufferDescriptorSize)
        {
            throw new InvalidDataException("Later native skin has an invalid vertex descriptor");
        }

        var (countOffset, dataOffset) = DescriptorShape(data, descriptor);
        if ((dataOffset == LongBufferDescriptorSize) != scatterToRsxSlots)
        {
            throw new InvalidDataException("Later native skin has an incompatible batch descriptor");
        }

        var groupCounts = new int[3];
        long declaredBatches = 0;
        for (var group = 0; group < groupCounts.Length; group++)
        {
            var raw = ReadUInt32(data, descriptor + countOffset - 12 + group * 4);
            if (raw > int.MaxValue)
            {
                throw new InvalidDataException("Later native skin batch-group count overflows");
            }

            groupCounts[group] = (int)raw;
            declaredBatches += raw;
        }

        // Every batch contributes at least one vertex, so this is both a bound and
        // a proof that the descriptor cannot make us walk an arbitrary header run.
        if (declaredBatches <= 0 || declaredBatches > vertexCount)
        {
            throw new InvalidDataException(
                $"Later native skin declares {declaredBatches} batches for {vertexCount} vertices");
        }

        var vertices = new XbxVertex[vertexCount];
        var produced = 0;
        var cursor = descriptor + countOffset;
        var written = scatterToRsxSlots ? new bool[vertexCount] : null;
        for (var group = 0; group < groupCounts.Length; group++)
        {
            var influenceClass = group + 1;
            for (var inGroup = 0; inGroup < groupCounts[group]; inGroup++)
            {
                NextGenSceneBinary.RequireRange(data, cursor, BatchHeaderSize, "later native skin batch header");
                var rawBatchVertices = ReadUInt32(data, cursor);
                if (rawBatchVertices == 0 || rawBatchVertices > (uint)(vertexCount - produced))
                {
                    throw new InvalidDataException(
                        $"Later native skin batch count {rawBatchVertices} exceeds " +
                        $"the {vertexCount - produced} remaining vertices");
                }

                var count = (int)rawBatchVertices;
                var palette0 = data[cursor + 4];
                var palette1 = data[cursor + 5];
                var palette2 = data[cursor + 6];
                if (data[cursor + 7] != 0)
                {
                    throw new InvalidDataException("Later native skin palette slot 3 is non-zero");
                }

                if (influenceClass == 1 && (palette1 != 0 || palette2 != 0))
                {
                    throw new InvalidDataException(
                        "Later native one-influence skin batch has populated spare palette slots");
                }

                if (influenceClass == 2 && palette2 != 0)
                {
                    throw new InvalidDataException(
                        "Later native two-influence skin batch has a populated spare palette slot");
                }

                cursor += BatchHeaderSize;
                NextGenSceneBinary.RequireRange(
                    data,
                    cursor,
                    checked(count * VertexStride),
                    "later native skin vertex batch");

                for (var i = 0; i < count; i++)
                {
                    var offset = cursor + i * VertexStride;
                    var position = ReadVec3(data, offset);
                    if (!float.IsFinite(position.X) ||
                        !float.IsFinite(position.Y) ||
                        !float.IsFinite(position.Z))
                    {
                        throw new InvalidDataException("Later native skin contains a non-finite position");
                    }

                    var firstLane = ReadUInt16(data, offset + 0x0C);
                    var secondLane = ReadUInt16(data, offset + 0x0E);
                    var laneSum = (uint)firstLane + secondLane;
                    if (laneSum > ushort.MaxValue)
                    {
                        throw new InvalidDataException("Later native skin weight lanes exceed 65535");
                    }

                    var residual = ushort.MaxValue - laneSum;

                    // The descriptor group states the number of palette slots
                    // available to the batch, not the number every vertex must
                    // use. Two-slot vertices may therefore have a zero first lane,
                    // and three-slot vertices may have a zero first lane or residual.
                    // The second lane is always populated. The one-slot compiler
                    // emits only its two canonical encodings, while a full two-lane
                    // sum is quantized to either 65534 or 65535.
                    var lanesMatchClass = influenceClass switch
                    {
                        1 => (firstLane == 0 && secondLane == ushort.MaxValue) ||
                             (firstLane == 4 && secondLane == ushort.MaxValue - 5),
                        2 => secondLane > 0 &&
                             laneSum >= ushort.MaxValue - 1 &&
                             secondLane >= firstLane,
                        3 => secondLane > 0 &&
                             secondLane >= firstLane &&
                             secondLane >= residual &&
                             (uint)firstLane + 3 >= residual &&
                             firstLane + residual > 0,
                        _ => false
                    };
                    if (!lanesMatchClass)
                    {
                        throw new InvalidDataException(
                            $"Later native skin class {influenceClass} has incompatible " +
                            $"weight lanes {firstLane}/{secondLane}");
                    }

                    var weight0 = influenceClass == 1 ? 1f : secondLane / 65535f;
                    var weight1 = influenceClass >= 2 ? firstLane / 65535f : 0f;
                    var weight2 = influenceClass == 3
                        ? residual / 65535f
                        : 0f;

                    // PG PS3 skins are processed in joint-batch order, but both the attribute
                    // stream and the hardware strip index the destination vertex slots.
                    var destination = produced++;
                    if (written is not null)
                    {
                        destination = ReadUInt16(data, offset + 0x1C);
                        if (destination >= vertexCount || written[destination] || ReadUInt16(data, offset + 0x1E) != 0)
                            throw new InvalidDataException("Proving Ground PS3 skin has an invalid RSX vertex slot.");
                        written[destination] = true;
                    }
                    vertices[destination] = new XbxVertex
                    {
                        Position = position,
                        Normal = UnpackUnitVector(ReadUInt32(data, offset + 0x10)),
                        HasNormal = true,
                        Color = Vector4.One,
                        HasSkinData = true,
                        BoneIndex0 = palette0,
                        BoneIndex1 = influenceClass >= 2 ? palette1 : 0,
                        BoneIndex2 = influenceClass == 3 ? palette2 : 0,
                        BoneIndex3 = 0,
                        BoneWeight0 = weight0,
                        BoneWeight1 = weight1,
                        BoneWeight2 = weight2,
                        BoneWeight3 = 0f
                    };
                }

                cursor += count * VertexStride;
                batchCount++;
            }
        }

        if (scatterToRsxSlots && cursor - descriptor - 0x20 != ReadUInt32(data, descriptor + 0x20))
            throw new InvalidDataException("Proving Ground PS3 skin batch extent does not match its descriptor.");
        if (batchCount != declaredBatches || produced != vertexCount)
        {
            throw new InvalidDataException(
                $"Later native skin consumed {batchCount}/{declaredBatches} batches " +
                $"and {produced}/{vertexCount} vertices");
        }

        return vertices;
    }
}
