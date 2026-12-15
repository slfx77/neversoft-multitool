// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;

/// <summary>One section of a compiled skin: the drawing commands of one layer of one material.</summary>
/// <param name="Flags">The flags scripts test, such as whether the player's colours reach the layer.</param>
/// <param name="MaterialChecksum">The material's record in the file's material table.</param>
/// <param name="Offset">Where the section's commands start, with the tag that states their length.</param>
/// <param name="Pass">The layer of the material, from 0.</param>
/// <param name="MaterialName">The checksum of the name scripts call the material by.</param>
/// <param name="Center">The middle of the box around the section's corners.</param>
/// <param name="HalfExtent">Half the size of that box.</param>
internal readonly record struct ThawSkinSection(
    Ps2MeshFlags Flags,
    uint MaterialChecksum,
    int Offset,
    int Pass,
    uint MaterialName,
    Vector3 Center,
    Vector3 HalfExtent)
{
    /// <summary>The first command after the eight bytes of the tag.</summary>
    internal int CommandStart => Offset + 8;

    /// <summary>The command that sets the material up, after the one that waits for the last section.</summary>
    internal int SetupStart => Offset + 12;
}

/// <summary>
///     Reads the section table of the compiled skins of American Wasteland, Project 8 and Proving Ground: one
///     record of 80 bytes per section, on a 16-byte boundary after the material table. The sections' commands
///     follow the table without a gap and end where the header says, which is what proves the reading.
/// </summary>
internal static class ThawSkinSectionTable
{
    private const int HeaderSize = 32;
    private const int RecordSize = 80;
    private const int TagSize = 16;

    /// <summary>Whether a compiled skin, or as much of its start as is at hand, can have this table.</summary>
    internal static bool Fits(ReadOnlySpan<byte> data)
    {
        var count = Word(data, 4);
        if (count == 0)
        {
            return true;
        }

        if (data.Length >= Word(data, 12))
        {
            return Read(data).Length > 0;
        }

        // The first section follows the table.
        var table = Start(data);
        return table + 16 > data.Length || Word(data, (int)table + 12) == table + count * RecordSize;
    }

    /// <summary>The sections in drawing order, or none when they do not fill the file's command area exactly.</summary>
    internal static ThawSkinSection[] Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize)
        {
            return [];
        }

        var count = Word(data, 4);
        long end = Word(data, 12);
        var table = Start(data);
        if (count == 0 || count > Word(data, 8) || table + count * RecordSize > data.Length || end > data.Length)
        {
            return [];
        }

        var sections = new ThawSkinSection[count];
        var next = table + count * RecordSize;
        for (var i = 0; i < sections.Length; i++)
        {
            var record = data.Slice((int)table + i * RecordSize, RecordSize);
            var offset = Word(record, 12);
            if (offset != next || next + TagSize > end)
            {
                return [];
            }

            // A "ret" tag: the low half is the number of 16-byte units after the tag.
            var tag = Word(data, (int)offset);
            if (tag >> 16 != 0x6000)
            {
                return [];
            }

            next += TagSize + (tag & 0xFFFF) * 16;
            sections[i] = new ThawSkinSection((Ps2MeshFlags)Word(record, 4), Word(record, 8), (int)offset,
                (int)Word(record, 68), Word(record, 72), Vector(record, 48), Vector(record, 32));
        }

        return next == end ? sections : [];
    }

    private static long Start(ReadOnlySpan<byte> data)
    {
        return (HeaderSize + (long)Word(data, 0) * 8 + (long)Word(data, 8) * 64 + 15) & ~15L;
    }

    private static uint Word(ReadOnlySpan<byte> data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    }

    private static Vector3 Vector(ReadOnlySpan<byte> data, int offset)
    {
        return MemoryMarshal.Read<Vector3>(data[offset..]);
    }
}
