// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>Writes a PlayStation version-4 model in the layout <see cref="PsxV4RawModel" /> reads.</summary>
internal static class PsxV4ModelWriter
{
    /// <summary>Writes a model.</summary>
    /// <param name="objects">The 36-byte object records.</param>
    /// <param name="meshes">The mesh blocks, in mesh-table order.</param>
    /// <param name="chunks">The tagged chunks.</param>
    /// <param name="meshNames">One name hash per mesh.</param>
    /// <param name="textures">The texture section; its texture offsets are moved to where it now starts.</param>
    internal static byte[] Write(IReadOnlyList<byte[]> objects, IReadOnlyList<PsxV4MeshBlock> meshes,
        IReadOnlyList<PsxV4Chunk> chunks, IReadOnlyList<uint> meshNames, PsxV4TextureSection textures)
    {
        if (meshNames.Count != meshes.Count)
        {
            throw new ArgumentException($"{meshNames.Count} mesh names were given for {meshes.Count} meshes.", nameof(meshNames));
        }

        var meshStart = 12 + (objects.Count * PsxV4RawModel.ObjectSize) + 4 + (meshes.Count * 4);
        var chunkStart = meshStart + meshes.Sum(static mesh => mesh.Bytes.Length);
        var nameStart = chunkStart + chunks.Sum(static chunk => 8 + chunk.Data.Length) + 4;
        var textureStart = nameStart + (meshes.Count * 4);
        var data = new byte[textureStart + textures.Length];
        var span = data.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span, PsxV4RawModel.Version);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)chunkStart);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)objects.Count);
        var cursor = 12;
        foreach (var record in objects)
        {
            if (record.Length != PsxV4RawModel.ObjectSize)
            {
                throw new ArgumentException($"An object record is {record.Length} bytes.", nameof(objects));
            }

            record.CopyTo(span[cursor..]);
            cursor += PsxV4RawModel.ObjectSize;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(span[cursor..], (uint)meshes.Count);
        var mesh = meshStart;
        for (var i = 0; i < meshes.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span[(cursor + 4 + (i * 4))..], (uint)mesh);
            meshes[i].Bytes.CopyTo(span[mesh..]);
            mesh += meshes[i].Bytes.Length;
        }

        cursor = chunkStart;
        foreach (var chunk in chunks)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span[cursor..], chunk.Tag);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(cursor + 4)..], (uint)chunk.Data.Length);
            chunk.Data.CopyTo(span[(cursor + 8)..]);
            cursor += 8 + chunk.Data.Length;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(span[cursor..], PsxV4RawModel.ChunkEnd);
        for (var i = 0; i < meshNames.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span[(nameStart + (i * 4))..], meshNames[i]);
        }

        textures.WriteTo(span[textureStart..], textureStart);
        return data;
    }
}
