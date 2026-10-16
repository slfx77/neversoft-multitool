// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Validates the literal timestamp fields shared by MPEG-2 PES audio and video packets.</summary>
internal static class MpegPesTimestamp
{
    /// <summary>Combines a valid five-byte field's 33 payload bits without interpreting its source clock or wrap.</summary>
    /// <param name="field">Exactly five borrowed encoded timestamp bytes.</param>
    /// <param name="prefix">One for DTS, two for PTS alone, or three for PTS preceding DTS.</param>
    /// <param name="timestamp">The original unsigned 33-bit value in 90 kHz units, or zero on failure.</param>
    /// <returns>Whether the field length, prefix and three marker bits are valid.</returns>
    internal static bool TryReadField(ReadOnlySpan<byte> field, int prefix, out long timestamp)
    {
        timestamp = 0;
        if (field.Length != 5 || prefix is < 1 or > 3)
        {
            return false;
        }
        if (field[0] >> 4 != prefix || (field[0] & 1) == 0 || (field[2] & 1) == 0 || (field[4] & 1) == 0)
        {
            return false;
        }
        timestamp = ((long)(field[0] >> 1) & 7) << 30 | (long)field[1] << 22 |
                    (long)(field[2] >> 1) << 15 | (long)field[3] << 7 | (uint)(field[4] >> 1);
        return true;
    }
}
