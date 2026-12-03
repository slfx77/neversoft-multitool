// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>Reads the node array and prefix lookup table in an original Neversoft PFX asset.</summary>
internal sealed record QbNodePrefixIndex(uint NodeArrayKey, bool IsBigEndian, QbNodePrefixIndex.Entry[] Entries)
{
    private const int HeaderSize = 8;
    private const int EntrySize = 12;
    internal const int MaxBytes = 4 * 1024 * 1024;

    internal readonly record struct Entry(uint Key, int ByteOffset, ReadOnlyMemory<ushort> NodeIndices);

    internal static QbNodePrefixIndex Read(ReadOnlySpan<byte> data, bool? platformIsBigEndian,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (data.Length is < HeaderSize or > MaxBytes || (data.Length & 1) != 0)
        {
            throw new InvalidDataException("Invalid PFX file length.");
        }

        if (platformIsBigEndian is { } typedByteOrder)
        {
            return ReadIndex(data, typedByteOrder, token);
        }

        var little = TryReadIndex(data, false, token);
        var big = TryReadIndex(data, true, token);
        if (little is not null && big is not null)
        {
            throw new InvalidDataException("PFX byte order is ambiguous. Keep its original platform suffix or specify --byte-order.");
        }
        return little ?? big ?? throw new InvalidDataException("The file has no valid PFX lookup table.");
    }

    private static QbNodePrefixIndex? TryReadIndex(ReadOnlySpan<byte> data, bool bigEndian, CancellationToken token)
    {
        try
        {
            return ReadIndex(data, bigEndian, token);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static QbNodePrefixIndex ReadIndex(ReadOnlySpan<byte> data, bool bigEndian, CancellationToken token)
    {
        var count = ReadUInt32(data[4..], bigEndian);
        if (count > (data.Length - HeaderSize) / EntrySize)
        {
            throw new InvalidDataException("The PFX descriptors extend past the file.");
        }

        var tail = data[(HeaderSize + (int)count * EntrySize)..];
        var indices = new ushort[tail.Length / sizeof(ushort)];
        for (var i = 0; i < indices.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            indices[i] = bigEndian
                ? BinaryPrimitives.ReadUInt16BigEndian(tail[(i * sizeof(ushort))..])
                : BinaryPrimitives.ReadUInt16LittleEndian(tail[(i * sizeof(ushort))..]);
        }

        var entries = new Entry[(int)count];
        for (var i = 0; i < entries.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var record = data.Slice(HeaderSize + i * EntrySize, EntrySize);
            var key = ReadUInt32(record, bigEndian);
            var offset = ReadUInt32(record[4..], bigEndian);
            var indexCount = ReadUInt32(record[8..], bigEndian);
            if (i > 0 && entries[i - 1].Key >= key)
            {
                throw new InvalidDataException("PFX lookup keys must be strictly increasing.");
            }
            if ((offset & 1) != 0 || offset > tail.Length || indexCount > ushort.MaxValue ||
                indexCount > (tail.Length - (int)offset) / sizeof(ushort))
            {
                throw new InvalidDataException("A PFX record extends past the node index table.");
            }
            entries[i] = new Entry(key, (int)offset, indices.AsMemory((int)offset / sizeof(ushort), (int)indexCount));
        }

        var consumed = 0;
        foreach (var entry in entries.Where(entry => !entry.NodeIndices.IsEmpty).OrderBy(entry => entry.ByteOffset))
        {
            token.ThrowIfCancellationRequested();
            if (entry.ByteOffset != consumed)
            {
                throw new InvalidDataException("PFX records overlap or leave unreferenced indices.");
            }
            consumed += entry.NodeIndices.Length * sizeof(ushort);
        }
        if (consumed != tail.Length)
        {
            throw new InvalidDataException("The PFX file has an unreferenced node index tail.");
        }

        return new QbNodePrefixIndex(ReadUInt32(data, bigEndian), bigEndian, entries);
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, bool bigEndian) => bigEndian
        ? BinaryPrimitives.ReadUInt32BigEndian(data)
        : BinaryPrimitives.ReadUInt32LittleEndian(data);
}
