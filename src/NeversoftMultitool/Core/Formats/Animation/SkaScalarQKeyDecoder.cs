using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     Scalar-table quaternion grammar, shared by THAW's reshaped container
///     and explicitly gated legacy compact containers. Container dispatch, not
///     the presence of bit 16 alone, selects this instead of classic THUG keys.
///     Remix BOOT.BIN's Q reader at ELF-relative 0x172DC independently proves
///     separate timestamps, compact widths and index*8+6 scalar lookups; the
///     expander at 0x16B00 reads signed components and scales them by 1/16384.
///     SkaRemixRuntimeGrammarTests pins those exact executable evidence ranges.
/// </summary>
internal static class SkaScalarQKeyDecoder
{
    internal static SkaRotationKey[] Decode(
        ReadOnlySpan<byte> data, ref int off, int end,
        bool compact, bool hiResTs, SkaCompressTable? table, string context,
        List<int>? sourceTicks = null, List<bool>? sourceWNegative = null,
        List<Vector3>? sourceComponents = null)
    {
        if (off < 0 || end < off || end > data.Length)
        {
            throw new InvalidDataException(
                $"{context}: Q track range 0x{off:X}..0x{end:X} is outside the file");
        }

        var keys = new List<SkaRotationKey>();

        while (off < end)
        {
            int timestamp;
            if (hiResTs)
            {
                EnsureQTrackBytes(off, end, 2, "high-resolution timestamp", context);
                timestamp = (data[off] | (data[off + 1] << 8)) & 0x7FFF;
                off += 2;
            }
            else
            {
                timestamp = 0; // assigned from the header below
            }

            EnsureQTrackBytes(off, end, 2, "key header", context);
            var header = (ushort)(data[off] | (data[off + 1] << 8));
            var signBit = (header & 0x8000) != 0;
            off += 2;

            int payloadSize;
            if ((header & 0x4000) == 0)
            {
                payloadSize = compact ? 3 : 6;
            }
            else if ((header & 0x3800) == 0)
            {
                payloadSize = 1;
            }
            else
            {
                payloadSize = ComponentSize((header & 0x2000) != 0, compact)
                              + ComponentSize((header & 0x1000) != 0, compact)
                              + ComponentSize((header & 0x0800) != 0, compact);
            }

            EnsureQTrackBytes(off, end, payloadSize, "key payload", context);

            float qx, qy, qz;
            if ((header & 0x4000) != 0)
            {
                if (!hiResTs)
                {
                    timestamp = header & 0x07FF;
                }

                if ((header & 0x3800) == 0)
                {
                    // Whole-key lookup into the Q table.
                    var index = data[off];
                    off += 1;
                    if (table == null)
                    {
                        throw new InvalidDataException(
                            $"{context} compressed Q lookup index {index} requires a Q48 compression table.");
                    }

                    qx = table.Q48[index].X / 16384f;
                    qy = table.Q48[index].Y / 16384f;
                    qz = table.Q48[index].Z / 16384f;
                }
                else
                {
                    qx = ReadComponent(data, ref off, (header & 0x2000) != 0, compact, table, context);
                    qy = ReadComponent(data, ref off, (header & 0x1000) != 0, compact, table, context);
                    qz = ReadComponent(data, ref off, (header & 0x0800) != 0, compact, table, context);
                }
            }
            else
            {
                // Direct key: 14 effective timestamp bits (bit14 is clear).
                if (!hiResTs)
                {
                    timestamp = header & 0x7FFF;
                }

                if (compact)
                {
                    qx = (short)(data[off] << 8) / 16384f;
                    qy = (short)(data[off + 1] << 8) / 16384f;
                    qz = (short)(data[off + 2] << 8) / 16384f;
                    off += 3;
                }
                else
                {
                    qx = (short)(data[off] | (data[off + 1] << 8)) / 16384f;
                    qy = (short)(data[off + 2] | (data[off + 3] << 8)) / 16384f;
                    qz = (short)(data[off + 4] | (data[off + 5] << 8)) / 16384f;
                    off += 6;
                }
            }

            keys.Add(new SkaRotationKey(timestamp / 60f, SkaFile.ReconstructQuat(qx, qy, qz, signBit)));
            sourceTicks?.Add(timestamp);
            sourceWNegative?.Add(signBit);
            sourceComponents?.Add(new Vector3(qx, qy, qz));
        }

        if (off != end)
        {
            throw new InvalidDataException($"{context}: Q track consumed past its size table entry ({off} != {end})");
        }

        return keys.ToArray();
    }

    private static int ComponentSize(bool narrow, bool compact)
    {
        return narrow || compact ? 1 : 2;
    }

    private static void EnsureQTrackBytes(int offset, int end, int count, string field, string context)
    {
        if (offset < 0 || count < 0 || (long)offset + count > end)
        {
            throw new InvalidDataException(
                $"{context}: Q track {field} overruns its size-table entry at 0x{offset:X} " +
                $"(need {count} bytes, end 0x{end:X})");
        }
    }

    /// <summary>
    ///     One variable-width scalar-table Q component. A
    ///     byte-width component is an index into the scalar column of the Q
    ///     compress table; a full-width component is a raw s16 — except in
    ///     compact mode (bit15), where it is a single byte shifted into the
    ///     s16's high bits.
    /// </summary>
    private static float ReadComponent(
        ReadOnlySpan<byte> data, ref int off, bool narrow, bool compact, SkaCompressTable? table, string context)
    {
        short value;
        if (narrow)
        {
            var index = data[off];
            if (table == null)
            {
                throw new InvalidDataException(
                    $"{context} compressed Q component index {index} requires a Q48 compression table.");
            }

            value = table.Q48[index].Scalar;
            off += 1;
        }
        else if (compact)
        {
            value = (short)(data[off] << 8);
            off += 1;
        }
        else
        {
            value = (short)(data[off] | (data[off + 1] << 8));
            off += 2;
        }

        return value / 16384f;
    }
}
