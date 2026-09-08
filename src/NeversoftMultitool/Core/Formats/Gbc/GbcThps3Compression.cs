namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     THPS3 GBC's native stream codec at fixed-bank CPU address 0E2A..0EA3.
///     Flags are low-bit first: zero is one literal, one introduces a copy or
///     end marker. A copy tag of 60..FF hex copies two bytes at distance
///     256-tag. Lower tags contain a 12-bit distance and length 3..8; length
///     eight consumes an extension byte. A zero long distance ends the stream.
/// </summary>
/// <remarks>
///     Callers supply the remaining bytes of one explicitly selected ROM bank.
///     The native routine does not switch source banks. This decoder preserves
///     overlapping copies but rejects references before its own output: such a
///     stream requires an external initial memory state that this API cannot
///     represent. Graphics destinations and their smaller RAM/VRAM bounds are
///     the caller's responsibility. No hardware waits or writes are executed.
/// </remarks>
public static class GbcThps3Compression
{
    public const int MaximumSourceBytes = 16384;
    public const int MaximumDecodedBytes = 65536;

    /// <summary>Decode one terminated stream; trailing carrier bytes remain unconsumed.</summary>
    public static Result Decompress(ReadOnlySpan<byte> source,
        int maximumOutputBytes = MaximumDecodedBytes, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (maximumOutputBytes is < 0 or > MaximumDecodedBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumOutputBytes));
        }

        if (source.Length is 0 or > MaximumSourceBytes)
        {
            throw new InvalidDataException("THPS3 GBC source must be bounded to one nonempty 16 KiB ROM bank");
        }

        var data = new byte[maximumOutputBytes];
        var at = 0;
        var written = 0;
        var literals = 0;
        var shortCopies = 0;
        var longCopies = 0;
        var extendedCopies = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var flags = ReadByte(source, ref at);
            for (var bit = 0; bit < 8; bit++)
            {
                if ((flags & (1 << bit)) == 0)
                {
                    var value = ReadByte(source, ref at);
                    RequireOutput(written, 1, maximumOutputBytes);
                    data[written++] = value;
                    literals++;
                    continue;
                }

                var tag = ReadByte(source, ref at);
                int distance;
                int length;
                if (tag >= 0x60)
                {
                    distance = 256 - tag;
                    length = 2;
                    shortCopies++;
                }
                else
                {
                    distance = ((tag & 15) << 8) | ReadByte(source, ref at);
                    if (distance == 0)
                    {
                        Array.Resize(ref data, written);
                        return new Result(data, at, literals, shortCopies, longCopies, extendedCopies);
                    }

                    length = (tag >> 4) + 3;
                    if (length == 8)
                    {
                        length += ReadByte(source, ref at);
                        extendedCopies++;
                    }

                    longCopies++;
                }

                if (distance > written)
                {
                    throw new InvalidDataException("THPS3 GBC copy requires bytes before the decoded output");
                }

                RequireOutput(written, length, maximumOutputBytes);
                // The native forward byte loop permits distance < length.
                for (var count = 0; count < length; count++)
                {
                    data[written] = data[written - distance];
                    written++;
                }
            }
        }
    }

    private static byte ReadByte(ReadOnlySpan<byte> source, ref int at)
    {
        if ((uint)at >= (uint)source.Length)
        {
            throw new InvalidDataException("Truncated THPS3 GBC compressed stream or missing end marker");
        }

        return source[at++];
    }

    private static void RequireOutput(int written, int count, int maximum)
    {
        if (count > maximum - written)
        {
            throw new InvalidDataException("THPS3 GBC decoded stream exceeds its destination bound");
        }
    }

    public sealed record Result(
        byte[] Data,
        int ConsumedBytes,
        int LiteralCount,
        int ShortCopyCount,
        int LongCopyCount,
        int ExtendedCopyCount);
}
