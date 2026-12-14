// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>One tagged chunk of a version-4 model, such as an animation (0x2A, 0x2C) or the hierarchy ("HIER").</summary>
/// <param name="Tag">The chunk tag.</param>
/// <param name="Data">The chunk's bytes, without its tag and length.</param>
internal sealed record PsxV4Chunk(uint Tag, byte[] Data);

/// <summary>
///     A PlayStation version-4 model kept as stored bytes, so a new model can be assembled from its parts.
/// </summary>
/// <remarks>
///     Layout: u32 0x00020004, u32 offset of the chunk table, u32 object count and 36-byte objects, u32 mesh count
///     and absolute mesh offsets; the mesh blocks (<see cref="PsxV4MeshBlock" />); at the chunk-table offset, tagged
///     chunks {u32 tag, u32 length, data} ending with 0xFFFFFFFF; one u32 name hash per mesh; then the texture
///     section (<see cref="PsxV4TextureSection" />) to the end of the file.
/// </remarks>
internal sealed class PsxV4RawModel
{
    internal const uint Version = 0x00020004;
    internal const int ObjectSize = 36;
    internal const uint ChunkEnd = 0xFFFFFFFF;
    internal const uint HierarchyTag = 0x52454948;

    private PsxV4RawModel(IReadOnlyList<byte[]> objects, IReadOnlyList<PsxV4MeshBlock> meshes, IReadOnlyList<PsxV4Chunk> chunks,
        IReadOnlyList<uint> meshNameHashes, PsxV4TextureSection textures)
    {
        Objects = objects;
        Meshes = meshes;
        Chunks = chunks;
        MeshNameHashes = meshNameHashes;
        Textures = textures;
    }

    /// <summary>The 36-byte object records: u32 flags, three 20.12 positions, three s16 angles, u16 mesh index, …</summary>
    internal IReadOnlyList<byte[]> Objects { get; }

    internal IReadOnlyList<PsxV4MeshBlock> Meshes { get; }

    internal IReadOnlyList<PsxV4Chunk> Chunks { get; }

    internal IReadOnlyList<uint> MeshNameHashes { get; }

    internal PsxV4TextureSection Textures { get; }

    /// <summary>The data of the first chunk with <paramref name="tag" />, or null.</summary>
    internal byte[]? Chunk(uint tag) => Chunks.FirstOrDefault(chunk => chunk.Tag == tag)?.Data;

    /// <summary>Reads a version-4 model.</summary>
    /// <exception cref="InvalidDataException">The data is not a version-4 model or a table runs past it.</exception>
    internal static PsxV4RawModel Read(byte[] data)
    {
        if (data.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(data) != Version)
        {
            throw new InvalidDataException("The file is not a PlayStation version-4 model.");
        }

        var chunkTable = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4)), int.MaxValue);
        var objectCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8));
        if (objectCount > (uint)((data.Length - 16) / ObjectSize))
        {
            throw new InvalidDataException("The object table runs past the file.");
        }

        var objects = new byte[objectCount][];
        for (var i = 0; i < objects.Length; i++)
        {
            objects[i] = data.AsSpan(12 + (i * ObjectSize), ObjectSize).ToArray();
        }

        var cursor = 12 + (objects.Length * ObjectSize);
        var meshCount = Word(data, cursor);
        if (meshCount > (uint)((data.Length - cursor - 4) / 4))
        {
            throw new InvalidDataException("The mesh table runs past the file.");
        }

        var meshes = new PsxV4MeshBlock[meshCount];
        for (var i = 0; i < meshes.Length; i++)
        {
            meshes[i] = PsxV4MeshBlock.Read(data, (int)Math.Min(Word(data, cursor + 4 + (i * 4)), int.MaxValue));
        }

        var chunks = new List<PsxV4Chunk>();
        cursor = chunkTable;
        for (var tag = Word(data, cursor); tag != ChunkEnd; tag = Word(data, cursor))
        {
            var length = Word(data, cursor + 4);
            if (length > (uint)(data.Length - cursor - 8))
            {
                throw new InvalidDataException($"Chunk 0x{tag:X} runs past the file.");
            }

            chunks.Add(new PsxV4Chunk(tag, data.AsSpan(cursor + 8, (int)length).ToArray()));
            cursor += 8 + (int)length;
        }

        cursor += 4;
        var names = new uint[meshes.Length];
        for (var i = 0; i < names.Length; i++, cursor += 4)
        {
            names[i] = Word(data, cursor);
        }

        return new PsxV4RawModel(objects, meshes, chunks, names, PsxV4TextureSection.Read(data, cursor));
    }

    private static uint Word(byte[] data, int offset) =>
        offset >= 0 && offset <= data.Length - 4
            ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset))
            : throw new InvalidDataException($"Offset 0x{offset:X} is outside the file.");
}
