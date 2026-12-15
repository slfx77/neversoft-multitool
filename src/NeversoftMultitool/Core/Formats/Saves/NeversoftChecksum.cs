// SPDX-License-Identifier: 0BSD

using System.IO.Hashing;

namespace NeversoftMultitool.Core.Formats.Saves;

/// <summary>The checksum Neversoft's games store in save files and park maps: reflected CRC-32 without the final inversion.</summary>
internal static class NeversoftChecksum
{
    private static readonly byte[] Blank = new byte[sizeof(uint)];

    internal static uint Of(ReadOnlySpan<byte> data) => ~Crc32.HashToUInt32(data);

    /// <summary>The checksum of data whose first four bytes are the checksum field itself, counted as zero.</summary>
    internal static uint WithBlankField(ReadOnlySpan<byte> data)
    {
        var crc = new Crc32();
        crc.Append(Blank);
        crc.Append(data[sizeof(uint)..]);
        return ~crc.GetCurrentHashAsUInt32();
    }
}
