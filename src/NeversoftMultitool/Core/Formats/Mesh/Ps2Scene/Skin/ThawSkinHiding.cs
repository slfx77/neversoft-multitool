// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;

/// <summary>Hides the faces of a compiled skin that the rest of an outfit covers.</summary>
/// <remarks>
///     American Wasteland keeps this table behind the drawing commands. It starts with the groups of faces that the part takes
///     away from the whole outfit. A count and that many records follow. Each record holds the groups a corner belongs to, and
///     the position in the file of the corner's output slot, whose top bit stops the triangle that ends there.
/// </remarks>
internal static class ThawSkinHiding
{
    private const int CommandEndField = 12;
    private const int HeaderSize = 8;
    private const int RecordSize = 8;
    private const ushort NoDraw = 0x8000;

    /// <summary>The groups of faces that a part takes away from every part of the outfit.</summary>
    internal static uint RemovedBy(ReadOnlySpan<byte> skin) => Table(skin) is var table and >= 0 ? Word(skin, table) : 0;

    /// <summary>Stops the triangles that belong to one of the removed groups, in the file's own bytes.</summary>
    /// <param name="skin">The file. Its slots change.</param>
    /// <param name="removed">The groups that the outfit's parts take away.</param>
    /// <returns>The number of triangles that were drawn before.</returns>
    /// <exception cref="InvalidDataException">The table does not fit the file.</exception>
    internal static int Hide(Span<byte> skin, uint removed)
    {
        var table = Table(skin);
        if (table < 0 || removed == 0)
        {
            return 0;
        }

        var records = skin[(table + HeaderSize)..];
        var count = Word(skin, table + 4);
        if (count > records.Length / RecordSize)
        {
            throw new InvalidDataException("The list of faces that clothes hide is longer than the file.");
        }

        var hidden = 0;
        for (var i = 0; i < (int)count; i++)
        {
            var place = Word(records, i * RecordSize + 4);
            if (place + sizeof(ushort) > table)
            {
                throw new InvalidDataException("A face that clothes hide is outside the drawing commands.");
            }

            var slot = skin[(int)place..];
            var value = BinaryPrimitives.ReadUInt16LittleEndian(slot);
            if ((Word(records, i * RecordSize) & removed) != 0 && (value & NoDraw) == 0)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(slot, (ushort)(value | NoDraw));
                hidden++;
            }
        }

        return hidden;
    }

    // The position of the table, or -1 when the file ends with its commands.
    private static int Table(ReadOnlySpan<byte> skin)
    {
        long end = skin.Length < CommandEndField + 4 ? skin.Length : Word(skin, CommandEndField);
        return end + HeaderSize <= skin.Length ? (int)end : -1;
    }

    private static uint Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}
