// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture.Ps2;

namespace NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex;

/// <summary>Identifies how this level's original host-to-local packet uploads its PSMT8 texels.</summary>
internal static class ThawZoneTexPsmt8Transfer
{
    internal static bool? ReadDirect(ReadOnlySpan<byte> data, int header, int baseA,
        ThawZoneTexFile.ZoneTexHeaderEntry entry, int mipLevel, int width, int height)
    {
        // The owner points at the base IMAGE tag. Each successive level has its own
        // 0x80-byte transfer packet; require its four register writes, shape and REF source.
        var image = (long)header + baseA + entry.UploadOffset + 0x80L * mipLevel;
        if ((uint)mipLevel > 6 || image < 0x40 || image + 0x18 > data.Length)
        {
            return null;
        }
        var packet = data.Slice((int)image - 0x40, 0x58);
        var gif = Word(packet, 0x40);
        var reference = Word(packet, 0x50);
        if (Word(packet, 0x08) != 0x50 || Word(packet, 0x18) != 0x51 || Word(packet, 0x28) != 0x52 ||
            Word(packet, 0x38) != 0x53 || Word(packet, 0x10) != 0 || Word(packet, 0x30) != 0 ||
            ((gif >> 58) & 3) != 2 || ((reference >> 28) & 7) != 3 ||
            (gif & 0x7FFF) != ((ulong)width * (uint)height + 15) / 16 ||
            (reference & 0xFFFF) != (gif & 0x7FFF) ||
            ((reference >> 32) & 0x00FFFFF0) != entry.CumulativeOffset)
        {
            return null;
        }
        var format = (uint)((Word(packet, 0) >> 56) & 0x3F);
        var extent = Word(packet, 0x20);
        if (format == Ps2GsVram.PSMT8 && extent == ((ulong)height << 32 | (uint)width))
        {
            return true;
        }
        return format == Ps2GsVram.PSMCT32 && width >= 2 && height >= 2 &&
               extent == ((ulong)(height / 2) << 32 | (uint)(width / 2)) ? false : null;
    }

    private static ulong Word(ReadOnlySpan<byte> packet, int offset) =>
        BinaryPrimitives.ReadUInt64LittleEndian(packet[offset..]);
}
