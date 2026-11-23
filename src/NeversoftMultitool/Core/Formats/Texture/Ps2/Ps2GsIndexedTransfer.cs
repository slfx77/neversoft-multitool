namespace NeversoftMultitool.Core.Formats.Texture.Ps2;

/// <summary>Transfers linear 4-bit or 8-bit texels to and from the same GS local-memory layout.</summary>
/// <remarks>
/// Sony GS User's Manual v6.0, §§8.2–8.4 (pp. 162–171): an indexed page is 128 texels wide,
/// contains 32 blocks of 256 bytes, and may start at a non-page-aligned block. The per-block
/// permutations come from <see cref="Ps2GsVramTables"/>. The captured TBW is in 64-pixel units.
/// </remarks>
internal readonly struct Ps2GsIndexedTransfer(uint[] words, uint baseBlock, uint bufferWidth, bool fourBit)
{
    public byte[] Read(int width, int height)
    {
        var count = fourBit ? checked(width * height) : width * height;
        var data = new byte[fourBit ? count / 2 + (count & 1) : count];
        var pixel = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++, pixel++)
            {
                var (word, shift) = Locate(x, y);
                if ((uint)word >= (uint)words.Length)
                {
                    continue;
                }

                var sample = words[word] >> shift;
                if (fourBit)
                {
                    data[pixel / 2] |= (byte)((sample & 15) << ((pixel & 1) * 4));
                }
                else
                {
                    data[pixel] = (byte)sample;
                }
            }
        }

        return data;
    }

    public void Write(int width, int height, ReadOnlySpan<byte> data, int startX, int startY)
    {
        var mask = fourBit ? 0xFu : 0xFFu;
        var pixel = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++, pixel++)
            {
                var index = fourBit ? pixel / 2 : pixel;
                if (index >= data.Length)
                {
                    return;
                }

                var (word, shift) = Locate(startX + x, startY + y);
                if ((uint)word < (uint)words.Length)
                {
                    uint sample = data[index];
                    if (fourBit)
                    {
                        sample = (sample >> ((pixel & 1) * 4)) & mask;
                    }
                    words[word] = (words[word] & ~(mask << shift)) | (sample << shift);
                }
            }
        }
    }

    private (int Word, int Shift) Locate(int x, int y)
    {
        const int pageWidth = 128;
        const int blockHeight = 16;
        var pageHeight = fourBit ? 128 : 64;
        var blockRow = y % pageHeight / blockHeight;
        var localX = x % pageWidth;
        var block = fourBit
            ? Ps2GsVramTables.Block4[blockRow * 4 + localX / 32]
            : Ps2GsVramTables.Block8[blockRow * 8 + localX / 16];
        int texel = fourBit
            ? Ps2GsVramTables.ColumnOffset4[y % blockHeight, x % 32]
            : Ps2GsVramTables.ColumnOffset8[y % blockHeight, x % 16];

        var page = (uint)(x / pageWidth) + (uint)(y / pageHeight) * (bufferWidth / 2);
        var firstWord = unchecked((int)((baseBlock + page * 32 + (uint)block) * 64));
        return fourBit
            ? (firstWord + texel / 8, texel % 8 * 4)
            : (firstWord + texel / 4, texel % 4 * 8);
    }
}
