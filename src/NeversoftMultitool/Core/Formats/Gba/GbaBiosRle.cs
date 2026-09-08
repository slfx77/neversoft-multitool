namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>
///     The GBA BIOS run-length codec (SVC <c>0x14</c>/<c>0x15</c>, <i>RLUnComp</i>):
///     a <c>{u8 0x30, u24 decompressedSize}</c> header, then flag bytes — bit 7 set
///     means <c>(flag &amp; 0x7F) + 3</c> copies of the next byte, clear means
///     <c>(flag &amp; 0x7F) + 1</c> literal bytes follow. The sibling of
///     <see cref="GbaBiosLz77" />, kept as strict: a stream is accepted only when
///     it lands exactly on its declared size.
///     <para>
///         THPS4's rider texture parts are stored this way — every one of the
///         cartridge's 202 part streams is a <c>0x30</c> header expanding to exactly
///         the 4,096 bytes of a 64x64 page (see <see cref="GbaThps4RiderTexturePage" />).
///     </para>
/// </summary>
public static class GbaBiosRle
{
    private const int MaxDecompressedSize = 1 << 20;

    /// <summary>
    ///     Attempts a strict decode of a BIOS RLE stream at <paramref name="offset" />.
    ///     Returns false (leaving <paramref name="payload" /> empty) unless the byte
    ///     is a 0x30 header and the stream decodes cleanly to its declared size.
    /// </summary>
    public static bool TryDecompress(
        ReadOnlySpan<byte> data, int offset, out byte[] payload, out int compressedLength,
        int minDecompressedSize = 1)
    {
        payload = [];
        compressedLength = 0;

        if (offset < 0 || offset + 4 > data.Length || data[offset] != 0x30)
        {
            return false;
        }

        var size = data[offset + 1] | (data[offset + 2] << 8) | (data[offset + 3] << 16);
        if (size < minDecompressedSize || size > MaxDecompressedSize)
        {
            return false;
        }

        var outBuf = new byte[size];
        var outPos = 0;
        var pos = offset + 4;
        var n = data.Length;

        while (outPos < size)
        {
            if (pos >= n)
            {
                return false;
            }

            var flag = data[pos++];
            if ((flag & 0x80) != 0)
            {
                var run = (flag & 0x7F) + 3;
                if (pos >= n || outPos + run > size)
                {
                    return false;
                }

                outBuf.AsSpan(outPos, run).Fill(data[pos++]);
                outPos += run;
            }
            else
            {
                var count = (flag & 0x7F) + 1;
                if (pos + count > n || outPos + count > size)
                {
                    return false;
                }

                data.Slice(pos, count).CopyTo(outBuf.AsSpan(outPos));
                pos += count;
                outPos += count;
            }
        }

        payload = outBuf;
        compressedLength = pos - offset;
        return true;
    }
}
