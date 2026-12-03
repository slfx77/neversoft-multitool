// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Copies packed PS3 skin attributes into the model's emitted corner order.</summary>
internal static class ProvingGroundPs3SkinAttributeStreams
{
    internal static string Name(int offset) => $"pg-ps3-skin-attribute-{offset:X2}";
    internal static string Semantic(int offset) => $"neversoft.pg.ps3.skin.attribute-{offset:X2}";

    internal static SceneAttributeStream[] Copy(ProvingGroundPs3SkinAttributes source, IReadOnlyList<int> corners)
    {
        const int components = 2;
        const int stride = components * sizeof(ushort);
        var offsets = ProvingGroundPs3SkinAttributes.LaneOffsets;
        var streams = new SceneAttributeStream[offsets.Length];
        for (var lane = 0; lane < offsets.Length; lane++)
        {
            var bytes = new byte[checked(corners.Count * stride)];
            for (var corner = 0; corner < corners.Count; corner++)
            {
                var pair = source.GetVertexBits(corners[corner]).Slice(lane * components, components);
                var tuple = bytes.AsSpan(corner * stride, stride);
                BinaryPrimitives.WriteUInt16LittleEndian(tuple, pair[0]);
                BinaryPrimitives.WriteUInt16LittleEndian(tuple[sizeof(ushort)..], pair[1]);
            }

            var offset = offsets[lane];
            streams[lane] = new SceneAttributeStream(Name(offset), Semantic(offset), SceneAttributeDomain.Vertex,
                SceneAttributeComponentType.UInt16, components, corners.Count, bytes);
        }
        return streams;
    }
}
