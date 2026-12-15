// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Tests.Helpers;

/// <summary>Made-up compiled skins of American Wasteland.</summary>
internal static class CompiledSkins
{
    /// <summary>Gives a skin with a header and materials the one section that fills its command area.</summary>
    internal static byte[] WithSection(byte[] data)
    {
        var table = (32 + Word(data, 0) * 8 + Word(data, 8) * 64 + 15) & ~15;
        var start = table + 80;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(table + 12), start);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(start), 0x60000000 | (Word(data, 12) - start - 16) / 16);
        return data;
    }

    private static int Word(byte[] data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset));
}
