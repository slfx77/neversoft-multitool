// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>Reads the observed little-endian RNB layouts and retains unresolved fields.</summary>
internal sealed record QbRailNodeTable(uint? HeaderWord04, QbRailNodeTable.Entry[] Entries, ReadOnlyMemory<byte> Trailer)
{
    private const int ShortHeaderSize = 4;
    private const int LongHeaderSize = 8;
    private const int EntrySize = 88;
    private const int TrailerBytesPerEntry = 8;
    private const uint HasLink50 = 0x0200;
    private const uint HasLink54 = 0x0400;
    internal const int MaxBytes = 4 * 1024 * 1024;

    internal readonly record struct Entry(Vector4 Vector00, Vector4 Vector10, Vector4 Vector20, Vector4 Vector30,
        uint Flags, uint NameKey, uint TerrainKey, uint Word4C, uint Word50, uint Word54)
    {
        internal uint? Link50 => (Flags & HasLink50) != 0 ? Word50 : null;
        internal uint? Link54 => (Flags & HasLink54) != 0 ? Word54 : null;
    }

    internal static QbRailNodeTable Read(ReadOnlyMemory<byte> data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (data.Length is < ShortHeaderSize or > MaxBytes)
        {
            throw new InvalidDataException("Invalid RNB file length.");
        }

        var bytes = data.Span;
        var count = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        var headerSize = data.Length - (long)count * (EntrySize + TrailerBytesPerEntry);
        if (headerSize is not (ShortHeaderSize or LongHeaderSize))
        {
            throw new InvalidDataException("The RNB count and length do not match a supported table layout.");
        }

        uint? word04 = headerSize == LongHeaderSize ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]) : null;
        if (word04 is > 1)
        {
            throw new InvalidDataException("The RNB header at 0x04 has an unsupported value.");
        }

        var entries = new Entry[(int)count];
        var position = (int)headerSize;
        for (var index = 0; index < entries.Length; index++, position += EntrySize)
        {
            token.ThrowIfCancellationRequested();
            entries[index] = ReadEntry(bytes.Slice(position, EntrySize));
        }

        ValidateLinks(entries, token);
        return new QbRailNodeTable(word04, entries, data[position..]);
    }

    private static Entry ReadEntry(ReadOnlySpan<byte> bytes)
    {
        var a = ReadVector(bytes);
        var b = ReadVector(bytes[0x10..]);
        var c = ReadVector(bytes[0x20..]);
        var d = ReadVector(bytes[0x30..]);
        if (a.W != 1 || b.W != 1 || c.W != 1)
        {
            throw new InvalidDataException("An RNB record has an unsupported coordinate layout.");
        }
        return new Entry(a, b, c, d, BinaryPrimitives.ReadUInt32LittleEndian(bytes[0x40..]),
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[0x44..]), BinaryPrimitives.ReadUInt32LittleEndian(bytes[0x48..]),
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[0x4C..]), BinaryPrimitives.ReadUInt32LittleEndian(bytes[0x50..]),
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[0x54..]));
    }

    private static Vector4 ReadVector(ReadOnlySpan<byte> bytes)
    {
        var value = new Vector4(BinaryPrimitives.ReadSingleLittleEndian(bytes), BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]),
            BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]), BinaryPrimitives.ReadSingleLittleEndian(bytes[12..]));
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z) || !float.IsFinite(value.W))
        {
            throw new InvalidDataException("An RNB record contains a non-finite vector lane.");
        }
        return value;
    }

    private static void ValidateLinks(Entry[] entries, CancellationToken token)
    {
        for (var index = 0; index < entries.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var entry = entries[index];
            // Some retail mission tables store directed links without a matching reverse link.
            var valid50 = entry.Link50 is { } link50 ? link50 < entries.Length : entry.Word50 == 0;
            var valid54 = entry.Link54 is { } link54 ? link54 < entries.Length : entry.Word54 == 0;
            if (!valid50 || !valid54)
            {
                throw new InvalidDataException("An RNB record has an unsupported or out-of-range rail link.");
            }
        }
    }
}
