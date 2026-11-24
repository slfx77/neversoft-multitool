// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>Physical ranges for a v4 character with an embedded monolithic v2 animation bank and HIER table.</summary>
internal sealed record PsxCharacterBankLayout(int AnimationOffset, int AnimationSize, int HierarchyOffset,
    int HierarchySize, int SlotCount)
{
    private const uint HierarchyTag = 0x52454948;

    internal static PsxCharacterBankLayout Read(ReadOnlySpan<byte> bytes, ref int at, int end,
        int meshes, int objects, CancellationToken token)
    {
        if (objects != meshes)
            throw new NotSupportedException("A v4 character requires one object per mesh in part order.");
        var bank = Chunk(bytes, ref at, end, PsxMeshFile.HierChunkV2Tag);
        if (bank.Size < 12) throw new InvalidDataException("The PSX animation table is truncated.");
        var slots = BinaryPrimitives.ReadUInt32LittleEndian(bytes[bank.Offset..]);
        if (slots is 0 or > 4096 || 4 + 8 * slots > bank.Size)
            throw new InvalidDataException("The PSX animation slots exceed their chunk.");
        for (var i = 0; i < slots; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = bytes[(bank.Offset + 4 + 8 * i)..];
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            var frames = BinaryPrimitives.ReadUInt16LittleEndian(entry[4..]);
            if (offset < 4 + 8 * slots || offset >= bank.Size || frames is 0 or > 4096)
                throw new InvalidDataException("A PSX animation slot refers outside its bank or has no valid frame count.");
        }
        var hierarchy = Chunk(bytes, ref at, end, HierarchyTag);
        if (hierarchy.Size != ((objects * 2 + 3) & ~3))
            throw new InvalidDataException("The PSX HIER table must supply one parent per part.");
        ValidateParents(bytes.Slice(hierarchy.Offset, hierarchy.Size), objects, token);
        return new PsxCharacterBankLayout(bank.Offset, bank.Size, hierarchy.Offset, hierarchy.Size, (int)slots);
    }

    internal PsxAnimFile ReadSlots(byte[] bytes, int parts)
    {
        // Every entry and offset was bounded by the original chunk before calling the model's regular parser.
        var bank = PsxAnimFile.Parse(bytes, parts, AnimationOffset, PsxMeshFile.HierChunkV2Tag);
        if (bank == null || bank.Entries.Count != SlotCount)
            throw new InvalidDataException("The PSX animation parser could not read the complete slot table.");
        return bank;
    }

    private static (int Offset, int Size) Chunk(ReadOnlySpan<byte> bytes, ref int at, int end, uint tag)
    {
        if (end - at < 8 || BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]) != tag)
            throw new NotSupportedException("The v4 character profile requires a 0x2C animation bank followed by HIER.");
        var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 4)..]);
        var data = at + 8;
        if (size > end - data)
            throw new InvalidDataException("A PSX character chunk exceeds its containing section.");
        at = data + (int)size;
        return (data, (int)size);
    }

    private static void ValidateParents(ReadOnlySpan<byte> bytes, int count, CancellationToken token)
    {
        var roots = 0;
        var visited = new byte[count];
        var path = new List<int>();
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (visited[i] != 0) continue;
            var part = i;
            while (visited[part] == 0)
            {
                visited[part] = 1;
                path.Add(part);
                var parent = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(2 * part)..]);
                if (parent >= count) throw new InvalidDataException("PSX HIER parent index outside the part table.");
                if (parent == part)
                {
                    roots++;
                    break;
                }
                if (visited[parent] == 1) throw new InvalidDataException("PSX HIER contains a parent cycle.");
                part = parent;
            }
            foreach (var p in path) visited[p] = 2;
            path.Clear();
        }
        if (roots != 1) throw new NotSupportedException("The v4 character profile requires a single hierarchy root.");
    }
}
