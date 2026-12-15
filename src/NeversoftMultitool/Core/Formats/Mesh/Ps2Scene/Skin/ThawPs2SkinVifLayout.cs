using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;

internal static class ThawPs2SkinVifLayout
{
    internal static List<int> FindSetupBoundaries(byte[] data, int searchStart, int searchEnd)
    {
        var setupStarts = new List<int>();
        var position = searchStart;
        var previousWasFlush = false;

        while (position + 4 <= searchEnd && position + 4 <= data.Length)
        {
            var command = data[position + 3] & 0x7F;
            if (command is 0x10 or 0x11)
            {
                previousWasFlush = true;
            }
            else if (command is 0x50 or 0x51)
            {
                if (previousWasFlush)
                {
                    setupStarts.Add(position);
                }

                previousWasFlush = false;
            }
            else
            {
                previousWasFlush = false;
            }

            position = VifNextCode(data, position, searchEnd);
        }

        return setupStarts;
    }

    internal static int VifNextCode(byte[] data, int offset, int end)
    {
        if (offset >= end || offset + 4 > data.Length)
        {
            return end;
        }

        var cmd = data[offset + 3];
        if ((cmd & 0x60) != 0x60)
        {
            return (cmd & 0x7F) switch
            {
                0x00 or 0x01 or 0x02 or 0x03 or 0x04 or 0x05 or 0x06 or 0x07
                    or 0x10 or 0x11 or 0x13 or 0x14 or 0x15 or 0x17 => offset + 4,
                0x20 => offset + 8,
                0x30 or 0x31 => offset + 20,
                0x4A => offset + (data[offset + 2] << 3) + 4,
                0x50 or 0x51 =>
                    offset + (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset)) << 4) + 4,
                _ => end
            };
        }

        var vn = (cmd >> 2) & 3;
        var vl = cmd & 3;
        var num = data[offset + 2];
        var dimension = vn + 1;
        var bitLength = 32 >> vl;
        var dataSize = ((bitLength * dimension * num + 31) >> 5) << 2;
        return offset + 4 + dataSize;
    }
}
