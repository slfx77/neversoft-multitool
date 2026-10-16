// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Authors small independent MPEG timestamp fields, PSP private packets and complete ATRAC frames.</summary>
internal static class PsmfTimingTestData
{
    /// <summary>Encodes the five original MPEG field bytes without using the production timestamp reader.</summary>
    /// <param name="value">The unsigned 33-bit source clock value.</param>
    /// <param name="prefix">The independently selected four-bit PTS or DTS field prefix.</param>
    /// <returns>Five bytes with all three marker bits set.</returns>
    internal static byte[] Timestamp(long value, int prefix)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, (1L << 33) - 1);
        ArgumentOutOfRangeException.ThrowIfNegative(prefix);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(prefix, 15);
        return [
            (byte)(((uint)prefix << 4) | ((value >> 29) & 0x0E) | 1),
            (byte)((value >> 22) & 0xFF), (byte)(((value >> 14) & 0xFE) | 1),
            (byte)((value >> 7) & 0xFF), (byte)(((value << 1) & 0xFE) | 1)
        ];
    }

    /// <summary>Creates one supported stereo, 44.1 kHz framed ATRAC unit with a distinctive body.</summary>
    /// <param name="size">The complete eight-byte-header plus body extent.</param>
    /// <returns>The exact authored compressed frame bytes.</returns>
    internal static byte[] Frame(int size = 24)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 24);
        if ((size - 16) % 8 != 0)
        {
            throw new ArgumentException("Frame size must preserve the ATRAC block-size field.", nameof(size));
        }
        var frame = new byte[size];
        frame[0] = 0x0F;
        frame[1] = 0xD0;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), checked((ushort)(0x2800 | (size - 16) / 8)));
        frame.AsSpan(8).Fill(0xA7);
        return frame;
    }

    /// <summary>Creates one literal private PES packet while keeping its clock and private bytes uninterpreted.</summary>
    /// <param name="elementary">Complete or arbitrarily fragmented original ATRAC bytes.</param>
    /// <param name="channel">The original PSP private-stream channel.</param>
    /// <param name="flags">The two-bit PTS/DTS presence flags.</param>
    /// <param name="fields">The exact optional header bytes, including deliberately malformed fields.</param>
    /// <param name="privateHeader">The exact packed three- or four-byte private header.</param>
    /// <returns>One bounded packet beginning at its MPEG start code.</returns>
    internal static byte[] Packet(ReadOnlySpan<byte> elementary, byte channel = 0, byte flags = 0,
        byte[]? fields = null, uint privateHeader = 0x00FFFF)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(flags, (byte)3);
        fields ??= [];
        ArgumentOutOfRangeException.ThrowIfGreaterThan(fields.Length, byte.MaxValue);
        var privateLength = channel is >= 0xB0 and <= 0xBF ? 4 : 3;
        var length = checked(3 + fields.Length + 1 + privateLength + elementary.Length);
        var packet = new byte[6 + length];
        packet[2] = 1;
        packet[3] = 0xBD;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(4), checked((ushort)length));
        packet[6] = 0x80;
        packet[7] = (byte)(flags << 6);
        packet[8] = (byte)fields.Length;
        fields.CopyTo(packet, 9);
        var offset = 9 + fields.Length;
        packet[offset++] = channel;
        for (var index = privateLength - 1; index >= 0; index--)
        {
            packet[offset++] = (byte)((privateHeader >> (index * 8)) & 0xFF);
        }
        elementary.CopyTo(packet.AsSpan(offset));
        return packet;
    }
}
