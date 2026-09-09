namespace NeversoftMultitool.Core.BinaryIO;

/// <summary>
///     Decodes LZSS (Lempel-Ziv-Storer-Szymanski) compressed data.
///     Ported from Neversoft's THUG source: Core/compress.cpp and Sys/File/PRE.cpp.
///     Used in PRE v3 archives (THPS3 through THAW, 2001–2005).
/// </summary>
public static class LzssDecoder
{
    private const int RingBufferSize = 4096;
    private const int MatchLimit = 18;
    private const int Threshold = 2;

    /// <summary>
    ///     Decompresses LZSS-encoded data.
    /// </summary>
    /// <param name="compressed">The compressed input bytes.</param>
    /// <param name="decompressedSize">Expected output size in bytes.</param>
    /// <returns>Decompressed byte array of exactly <paramref name="decompressedSize" /> bytes.</returns>
    public static byte[] Decode(ReadOnlySpan<byte> compressed, int decompressedSize)
    {
        return Decode(compressed, decompressedSize, out _);
    }

    /// <summary>
    ///     Decompresses LZSS-encoded data and reports how many input bytes the
    ///     decoder consumed, so a caller can check that a stream closes on its
    ///     payload rather than trusting a length.
    /// </summary>
    public static byte[] Decode(ReadOnlySpan<byte> compressed, int decompressedSize, out int consumed)
    {
        var output = new byte[decompressedSize];
        var textBuf = new byte[RingBufferSize + MatchLimit - 1];

        // Initialize ring buffer with spaces (matches Neversoft's implementation)
        textBuf.AsSpan(0, RingBufferSize - MatchLimit).Fill(0x20);

        var r = RingBufferSize - MatchLimit;
        var inPos = 0;
        var outPos = 0;
        var len = compressed.Length;
        uint flags = 0;

        while (outPos < decompressedSize)
        {
            flags >>= 1;
            if ((flags & 256) == 0)
            {
                if (len <= 0)
                {
                    break;
                }

                len--;
                flags = compressed[inPos++] | 0xFF00u;
            }

            if ((flags & 1) != 0)
            {
                // Literal byte
                if (len <= 0)
                {
                    break;
                }

                len--;
                var c = compressed[inPos++];
                output[outPos++] = c;
                textBuf[r++] = c;
                r &= RingBufferSize - 1;
            }
            else
            {
                // Back-reference: 12-bit offset + 4-bit length
                if (len <= 0)
                {
                    break;
                }

                len--;
                int i = compressed[inPos++];
                if (len <= 0)
                {
                    break;
                }

                len--;
                int j = compressed[inPos++];

                i |= (j & 0xF0) << 4; // 12-bit offset
                j = (j & 0x0F) + Threshold; // 4-bit length + threshold

                for (var k = 0; k <= j; k++)
                {
                    var c = textBuf[(i + k) & (RingBufferSize - 1)];
                    if (outPos >= decompressedSize)
                    {
                        break;
                    }

                    output[outPos++] = c;
                    textBuf[r++] = c;
                    r &= RingBufferSize - 1;
                }
            }
        }

        if (outPos != decompressedSize)
        {
            throw new InvalidDataException(
                $"LZSS stream ended after {outPos} of {decompressedSize} decompressed bytes.");
        }

        consumed = inPos;
        return output;
    }

    /// <summary>
    ///     Decompresses a headerless LZSS stream until the input is exhausted.
    ///     Xbox 360 THAW ships whole-file LZSS-wrapped .pak.xen/.pab.xen with no
    ///     declared output size, so the decoder runs to end-of-input instead of
    ///     to a target length. Same ring-buffer semantics as
    ///     <see cref="Decode(ReadOnlySpan{byte}, int)" />.
    /// </summary>
    public static byte[] DecodeToEnd(ReadOnlySpan<byte> compressed)
    {
        var output = new MemoryStream(compressed.Length * 2);
        var textBuf = new byte[RingBufferSize + MatchLimit - 1];
        textBuf.AsSpan(0, RingBufferSize - MatchLimit).Fill(0x20);

        var r = RingBufferSize - MatchLimit;
        var inPos = 0;
        uint flags = 0;

        while (inPos < compressed.Length)
        {
            flags >>= 1;
            if ((flags & 256) == 0)
            {
                flags = compressed[inPos++] | 0xFF00u;
                if (inPos >= compressed.Length)
                {
                    break;
                }
            }

            if ((flags & 1) != 0)
            {
                var c = compressed[inPos++];
                output.WriteByte(c);
                textBuf[r++] = c;
                r &= RingBufferSize - 1;
            }
            else
            {
                if (inPos + 1 >= compressed.Length)
                {
                    break;
                }

                int i = compressed[inPos++];
                int j = compressed[inPos++];

                i |= (j & 0xF0) << 4;
                j = (j & 0x0F) + Threshold;

                for (var k = 0; k <= j; k++)
                {
                    var c = textBuf[(i + k) & (RingBufferSize - 1)];
                    output.WriteByte(c);
                    textBuf[r++] = c;
                    r &= RingBufferSize - 1;
                }
            }
        }

        return output.ToArray();
    }
}
