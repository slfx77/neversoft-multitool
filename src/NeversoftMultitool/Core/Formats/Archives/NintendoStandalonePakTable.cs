// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Recognizes the self-contained Nintendo PAK table that has no residency bits.</summary>
internal static class NintendoStandalonePakTable
{
    private const int HeaderSize = 32;
    private const int NameSize = 160;
    private const uint FilenameFlag = 0x20;
    private const uint KnownFlags = 0x37;
    private const uint Last = 0xB524565F;
    private const uint TailMarker = 0xABABABAB;
    private const uint MissionKey = 0x6F980DC3;

    internal static bool TryFindEnd(PakArchiveData data, string? sourceName, out long tableEnd)
    {
        tableEnd = 0;
        if (sourceName?.EndsWith(".pak.ngc", StringComparison.OrdinalIgnoreCase) != true || data.Length < 128)
        {
            return false;
        }

        var tail = data.Length - HeaderSize;
        var payloadStart = tail;
        long payloadEnd = 0;
        long position = 0;
        while (position <= payloadStart - HeaderSize)
        {
            var header = data.ReadSpan(position, HeaderSize);
            var type = BinaryPrimitives.ReadUInt32BigEndian(header);
            var relative = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            var size = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
            if (type == Last)
            {
                // In this layout the table has its own 64-byte terminator region, and
                // the terminator points to a four-byte marker in the last aligned block.
                if (payloadEnd == 0 || payloadStart - position != 2 * HeaderSize || size != sizeof(uint) ||
                    relative != tail - position || !HasTerminatorKeys(header) ||
                    BinaryPrimitives.ReadUInt32BigEndian(data.ReadSpan(tail, sizeof(uint))) != TailMarker)
                {
                    return false;
                }
                tableEnd = position;
                return true;
            }

            var flags = BinaryPrimitives.ReadUInt32BigEndian(header[28..]);
            var hasName = (flags & FilenameFlag) != 0;
            var recordSize = HeaderSize + (hasName ? NameSize : 0);
            if (type == 0 || (flags & ~KnownFlags) != 0 || recordSize > payloadStart - position ||
                relative <= recordSize || relative > tail - position)
            {
                return false;
            }

            var payload = position + relative;
            if ((payload & (HeaderSize - 1)) != 0 || size > tail - payload ||
                (size != 0 && payload < payloadEnd) ||
                (hasName && !IsEmbeddedName(data.ReadSpan(position + HeaderSize, NameSize))))
            {
                return false;
            }

            if (size != 0)
            {
                payloadStart = Math.Min(payloadStart, payload);
                payloadEnd = payload + size;
            }
            position += recordSize;
        }
        return false;
    }

    private static bool IsEmbeddedName(ReadOnlySpan<byte> field)
    {
        var end = field.IndexOf((byte)0);
        return end > 0 && !field[..end].ContainsAnyExceptInRange((byte)0x20, (byte)0x7E);
    }

    private static bool HasTerminatorKeys(ReadOnlySpan<byte> header)
    {
        // Proving Ground's standalone mission PAKs stamp the same mission key in both fields.
        var first = BinaryPrimitives.ReadUInt32BigEndian(header[12..]);
        return (first is 0 or MissionKey) && BinaryPrimitives.ReadUInt32BigEndian(header[16..]) == first &&
               !header[20..].ContainsAnyExcept((byte)0);
    }
}
