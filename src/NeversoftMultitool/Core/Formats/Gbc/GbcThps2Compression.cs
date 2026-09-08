using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     THPS2 GBC's graphics LZSS path at fixed-bank 32C8..3324 and 3408..3501.
///     An initially zero 2048-byte ring starts writing at 07EE. Low-bit-first
///     flags select a literal when set, or an absolute ring copy when clear.
/// </summary>
/// <remarks>
///     Callers supply the remainder of one explicitly selected source ROM bank
///     and the descriptor's requested output size. The two-byte source header
///     is retained; native output termination uses the descriptor's size, not
///     that header. The last copy finishes before the output end is checked,
///     so Data may contain up to 17 extra bytes. No original code is executed.
/// </remarks>
public static class GbcThps2Compression
{
    public const int MaximumSourceBytes = 16384;
    public const int MaximumRequestedBytes = 0xFF0;

    public static Result Decompress(ReadOnlySpan<byte> source, int requestedBytes,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (requestedBytes is <= 0 or > MaximumRequestedBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedBytes));
        }

        if (source.Length is < 2 or > MaximumSourceBytes)
        {
            throw new InvalidDataException("THPS2 GBC source requires its two-byte header and one bounded ROM bank");
        }

        var header = BinaryPrimitives.ReadUInt16LittleEndian(source);
        var history = new byte[2048];
        var historyCursor = 0x7EE;
        var output = new byte[requestedBytes + 17];
        var at = 2;
        var written = 0;
        var literals = 0;
        var copies = 0;
        var flags = 0;
        var bitsLeft = 0;
        while (written < requestedBytes)
        {
            token.ThrowIfCancellationRequested();
            if (bitsLeft == 0)
            {
                flags = ReadByte(source, ref at);
                bitsLeft = 8;
            }

            if ((flags & 1) != 0)
            {
                var value = ReadByte(source, ref at);
                output[written++] = value;
                history[historyCursor] = value;
                historyCursor = (historyCursor + 1) & 0x7FF;
                literals++;
            }
            else
            {
                var low = ReadByte(source, ref at);
                var high = ReadByte(source, ref at);
                var historySource = (((high & 0xF0) << 4) | low) & 0x7FF;
                var length = (high & 15) + 3;
                // Native copies proceed byte by byte, allowing ring overlap.
                for (var i = 0; i < length; i++)
                {
                    var value = history[(historySource + i) & 0x7FF];
                    output[written++] = value;
                    history[historyCursor] = value;
                    historyCursor = (historyCursor + 1) & 0x7FF;
                }

                copies++;
            }

            flags >>= 1;
            bitsLeft--;
        }

        Array.Resize(ref output, written);
        return new Result(output, at, header, requestedBytes, literals, copies);
    }

    private static byte ReadByte(ReadOnlySpan<byte> source, ref int at)
    {
        if ((uint)at >= (uint)source.Length)
        {
            throw new InvalidDataException("Truncated THPS2 GBC compressed token stream");
        }

        return source[at++];
    }

    public sealed record Result(
        byte[] Data,
        int ConsumedBytes,
        ushort HeaderValue,
        int RequestedBytes,
        int LiteralCount,
        int CopyCount)
    {
        public int FinalTokenExtraBytes => Data.Length - RequestedBytes;
    }
}
