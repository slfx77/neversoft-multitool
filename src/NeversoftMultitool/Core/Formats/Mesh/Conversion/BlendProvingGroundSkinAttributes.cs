// SPDX-License-Identifier: 0BSD

using System.IO.Compression;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record BlendPs3SkinAttributeBuffer(string Name, string Path);

/// <summary>Transfers the physical PS3 skin lanes as the original two little-endian half words per vertex.</summary>
internal static class BlendProvingGroundSkinAttributes
{
    internal static void Validate(ModelPrimitive primitive)
    {
        var streams = primitive.NativeVertexAttributes;
        if (streams.Count == 0)
        {
            return;
        }

        var offsets = ProvingGroundPs3SkinAttributes.LaneOffsets;
        if (streams.Count != offsets.Length)
        {
            throw new InvalidDataException($"Primitive '{primitive.Name}' has an incomplete PS3 skin attribute set.");
        }

        for (var lane = 0; lane < offsets.Length; lane++)
        {
            var stream = streams[lane];
            if (stream.Name != ProvingGroundPs3SkinAttributeStreams.Name(offsets[lane]) ||
                stream.Semantic != ProvingGroundPs3SkinAttributeStreams.Semantic(offsets[lane]) ||
                stream is not { Domain: SceneAttributeDomain.Vertex, ComponentType: SceneAttributeComponentType.UInt16,
                    Components: 2, ByteStride: 2 * sizeof(ushort), Normalized: false } ||
                stream.Count != primitive.Vertices.Length)
            {
                throw new InvalidDataException($"Primitive '{primitive.Name}' has an invalid PS3 skin attribute lane.");
            }
        }
    }

    internal static List<BlendPs3SkinAttributeBuffer>? Write(ZipArchive archive, ModelPrimitive primitive,
        int meshIndex, int primitiveIndex, CancellationToken cancellationToken)
    {
        var streams = primitive.NativeVertexAttributes;
        if (streams.Count == 0)
        {
            return null;
        }

        var result = new List<BlendPs3SkinAttributeBuffer>(streams.Count);
        Span<byte> buffer = stackalloc byte[4096];
        foreach (var attribute in streams)
        {
            var path = $"buffers/mesh_{meshIndex:D4}_prim_{primitiveIndex:D4}.{attribute.Name}.bin";
            using var stream = archive.CreateEntry(path, CompressionLevel.Fastest).Open();
            for (var offset = 0; offset < attribute.ByteLength;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var chunk = buffer[..Math.Min(buffer.Length, attribute.ByteLength - offset)];
                attribute.CopyContentTo(offset, chunk);
                stream.Write(chunk);
                offset += chunk.Length;
            }
            result.Add(new(attribute.Name, path));
        }
        return result;
    }
}
