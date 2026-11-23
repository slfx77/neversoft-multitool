// SPDX-License-Identifier: 0BSD
// Authored in November 2026. This file replaces the earlier implementation of the class, whose provenance was
// under review (see THIRD-PARTY-NOTICES.md). The layout rules are those of Sony's GS User's Manual v6.0,
// chapter 8 (pp. 162-171). Its author worked from that chapter, from this class's tests and from a prose
// description of the earlier class's observable behaviour written by a separate reader. The earlier source
// was not open while this was written.

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Texture.Ps2;

/// <summary>
///     The Graphics Synthesizer's 4 MB local memory, with the rectangle transfers and single-pixel accesses NMT
///     uses in each pixel storage format.
/// </summary>
/// <remarks>
///     <para>
///         The memory is 1,048,576 words of 32 bits. A buffer in it starts at a block pointer (one block is 64
///         words) and has a width in units of 64 pixels. <see cref="Ps2GsPixelAddress" /> finds the word of a 32-,
///         24- or 16-bit pixel and <see cref="Ps2GsIndexedTransfer" /> the byte or nibble of an indexed one. A
///         write to a word outside the memory is dropped and a read of one gives zero.
///     </para>
///     <para>
///         Rectangle data is what a capture holds for a host-to-local transfer: four bytes for each 32- or 24-bit
///         pixel and two for each 16-bit pixel, row by row. A capture may keep the four words of each 16-byte
///         group in another order (<see cref="Ps2GifQwordWordOrder" />); the word and halfword transfers read
///         their source through that order, and a last group shorter than 16 bytes is read as it lies.
///     </para>
///     <para>
///         Three things differ on purpose from the class this replaces, none of them for a buffer NMT reads from
///         a capture. A depth pixel is found through the depth order of the blocks inside its page; the earlier
///         class combined a constant with the finished address, which gives the same word whenever the buffer
///         starts on a page, as every frame and depth buffer does. A last source group shorter than 16 bytes is
///         never reordered. An address below zero is treated like one past the end.
///     </para>
///     <para>The class is not synchronized: one interpreter or decoder owns an instance.</para>
/// </remarks>
internal sealed class Ps2GsVram(Ps2GifQwordWordOrder gifQwordWordOrder)
{
    internal const uint PSMCT32 = 0x00;
    internal const uint PSMCT24 = 0x01;
    internal const uint PSMCT16 = 0x02;
    internal const uint PSMCT16S = 0x0A;
    internal const uint PSMT8 = 0x13;
    internal const uint PSMT4 = 0x14;
    internal const uint PSMZ32 = 0x30;
    internal const uint PSMZ24 = 0x31;
    internal const uint PSMZ16 = 0x32;
    internal const uint PSMZ16S = 0x3A;

    private const int WordCount = 1024 * 1024;
    private const int WordsPerBlock = 64;
    private const uint TopByte = 0xFF00_0000u;

    private readonly uint[] _words = new uint[WordCount];

    /// <summary>Creates an empty memory whose transfers read their source words in the order they lie.</summary>
    public Ps2GsVram() : this(Ps2GifQwordWordOrder.Identity)
    {
    }

    /// <summary>Writes a rectangle of 32-bit pixels, four source bytes each, at the buffer's origin.</summary>
    public void WriteRectPSMCT32(uint dbp, uint dbw, int rrw, int rrh, ReadOnlySpan<byte> data)
    {
        WriteRectPSMCT32(dbp, dbw, rrw, rrh, data, 0, 0);
    }

    /// <summary>Writes a rectangle of 32-bit pixels, four source bytes each.</summary>
    public void WriteRectPSMCT32(uint dbp, uint dbw, int rrw, int rrh, ReadOnlySpan<byte> data, int dsax, int dsay)
    {
        WriteWords(dbp, dbw, rrw, rrh, data, dsax, dsay, depth: false, keptBits: 0);
    }

    /// <summary>
    ///     Writes a rectangle of 24-bit pixels. The source holds four bytes for each pixel; the fourth is not
    ///     stored, and the word keeps the top byte it had.
    /// </summary>
    public void WriteRectPSMCT24(uint dbp, uint dbw, int rrw, int rrh, ReadOnlySpan<byte> data, int dsax, int dsay)
    {
        WriteWords(dbp, dbw, rrw, rrh, data, dsax, dsay, depth: false, keptBits: TopByte);
    }

    /// <summary>Writes a rectangle of 32-bit depth values, four source bytes each.</summary>
    public void WriteRectPSMZ32(uint dbp, uint dbw, int rrw, int rrh, ReadOnlySpan<byte> data, int dsax, int dsay)
    {
        WriteWords(dbp, dbw, rrw, rrh, data, dsax, dsay, depth: true, keptBits: 0);
    }

    /// <summary>
    ///     Writes a rectangle of 24-bit depth values. NMT's captures hold such a rectangle as whole words, and the
    ///     whole word is stored.
    /// </summary>
    public void WriteRectPSMZ24(uint dbp, uint dbw, int rrw, int rrh, ReadOnlySpan<byte> data, int dsax, int dsay)
    {
        WriteWords(dbp, dbw, rrw, rrh, data, dsax, dsay, depth: true, keptBits: 0);
    }

    /// <summary>Writes a rectangle of 16-bit pixels, two source bytes each, at the buffer's origin.</summary>
    public void WriteRectPSMCT16(uint dbp, uint dbw, int rrw, int rrh, ReadOnlySpan<byte> data)
    {
        WriteRectPSMCT16(dbp, dbw, rrw, rrh, data, 0, 0);
    }

    /// <summary>Writes a rectangle of 16-bit pixels, two source bytes each.</summary>
    public void WriteRectPSMCT16(uint dbp, uint dbw, int rrw, int rrh, ReadOnlySpan<byte> data, int dsax, int dsay)
    {
        WriteHalfWords(dbp, dbw, rrw, rrh, data, dsax, dsay, signedOrder: false, depth: false);
    }

    /// <summary>Writes a rectangle of 16-bit pixels in the PSMCT16S block order.</summary>
    public void WriteRectPSMCT16S(uint dbp, uint dbw, int rrw, int rrh, ReadOnlySpan<byte> data, int dsax, int dsay)
    {
        WriteHalfWords(dbp, dbw, rrw, rrh, data, dsax, dsay, signedOrder: true, depth: false);
    }

    /// <summary>Writes a rectangle of 16-bit depth values, two source bytes each.</summary>
    public void WriteRectPSMZ16(uint dbp, uint dbw, int rrw, int rrh, ReadOnlySpan<byte> data, int dsax, int dsay)
    {
        WriteHalfWords(dbp, dbw, rrw, rrh, data, dsax, dsay, signedOrder: false, depth: true);
    }

    /// <summary>Writes a rectangle of 16-bit depth values in the PSMZ16S block order.</summary>
    public void WriteRectPSMZ16S(uint dbp, uint dbw, int rrw, int rrh, ReadOnlySpan<byte> data, int dsax, int dsay)
    {
        WriteHalfWords(dbp, dbw, rrw, rrh, data, dsax, dsay, signedOrder: true, depth: true);
    }

    /// <summary>Writes a rectangle in the given pixel storage format at the buffer's origin.</summary>
    public void WriteRect(uint dbp, uint dbw, uint dpsm, int rrw, int rrh, ReadOnlySpan<byte> data)
    {
        WriteRect(dbp, dbw, dpsm, rrw, rrh, data, 0, 0);
    }

    /// <summary>
    ///     Writes a rectangle in the given pixel storage format. A format this class does not hold is not written.
    /// </summary>
    public void WriteRect(uint dbp, uint dbw, uint dpsm, int rrw, int rrh, ReadOnlySpan<byte> data, int dsax, int dsay)
    {
        switch (dpsm)
        {
            case PSMCT32:
                WriteRectPSMCT32(dbp, dbw, rrw, rrh, data, dsax, dsay);
                break;
            case PSMCT24:
                WriteRectPSMCT24(dbp, dbw, rrw, rrh, data, dsax, dsay);
                break;
            case PSMCT16:
                WriteRectPSMCT16(dbp, dbw, rrw, rrh, data, dsax, dsay);
                break;
            case PSMCT16S:
                WriteRectPSMCT16S(dbp, dbw, rrw, rrh, data, dsax, dsay);
                break;
            case PSMT8:
                new Ps2GsIndexedTransfer(_words, dbp, dbw, fourBit: false).Write(rrw, rrh, data, dsax, dsay);
                break;
            case PSMT4:
                new Ps2GsIndexedTransfer(_words, dbp, dbw, fourBit: true).Write(rrw, rrh, data, dsax, dsay);
                break;
            case PSMZ32:
                WriteRectPSMZ32(dbp, dbw, rrw, rrh, data, dsax, dsay);
                break;
            case PSMZ24:
                WriteRectPSMZ24(dbp, dbw, rrw, rrh, data, dsax, dsay);
                break;
            case PSMZ16:
                WriteRectPSMZ16(dbp, dbw, rrw, rrh, data, dsax, dsay);
                break;
            case PSMZ16S:
                WriteRectPSMZ16S(dbp, dbw, rrw, rrh, data, dsax, dsay);
                break;
        }
    }

    /// <summary>Reads a 4-bit texture as packed pixels, two to a byte with the first in the low half.</summary>
    public byte[] ReadTexturePSMT4(uint tbp, uint tbw, int tw, int th)
    {
        return new Ps2GsIndexedTransfer(_words, tbp, tbw, fourBit: true).Read(tw, th);
    }

    /// <summary>Reads an 8-bit texture, one byte for each pixel.</summary>
    public byte[] ReadTexturePSMT8(uint tbp, uint tbw, int tw, int th)
    {
        return new Ps2GsIndexedTransfer(_words, tbp, tbw, fourBit: false).Read(tw, th);
    }

    /// <summary>Reads a rectangle of 32-bit pixels as four bytes each, row by row.</summary>
    public byte[] ReadRectPSMCT32(uint cbp, uint cbw, int width, int height)
    {
        return ReadWords(cbp, cbw, width, height, depth: false, readBits: uint.MaxValue);
    }

    /// <summary>Reads a rectangle of 32-bit depth values as four bytes each, row by row.</summary>
    public byte[] ReadRectPSMZ32(uint cbp, uint cbw, int width, int height)
    {
        return ReadWords(cbp, cbw, width, height, depth: true, readBits: uint.MaxValue);
    }

    /// <summary>Reads a rectangle of 24-bit depth values as four bytes each with the fourth zero.</summary>
    public byte[] ReadRectPSMZ24(uint cbp, uint cbw, int width, int height)
    {
        return ReadWords(cbp, cbw, width, height, depth: true, readBits: ~TopByte);
    }

    /// <summary>Reads a rectangle of 16-bit pixels as two bytes each, row by row.</summary>
    public byte[] ReadRectPSMCT16(uint cbp, uint cbw, int width, int height)
    {
        return ReadHalfWords(cbp, cbw, width, height, signedOrder: false, depth: false);
    }

    /// <summary>Reads a rectangle of 16-bit pixels stored in the PSMCT16S block order.</summary>
    public byte[] ReadRectPSMCT16S(uint cbp, uint cbw, int width, int height)
    {
        return ReadHalfWords(cbp, cbw, width, height, signedOrder: true, depth: false);
    }

    /// <summary>Reads a rectangle of 16-bit depth values as two bytes each, row by row.</summary>
    public byte[] ReadRectPSMZ16(uint cbp, uint cbw, int width, int height)
    {
        return ReadHalfWords(cbp, cbw, width, height, signedOrder: false, depth: true);
    }

    /// <summary>Reads a rectangle of 16-bit depth values stored in the PSMZ16S block order.</summary>
    public byte[] ReadRectPSMZ16S(uint cbp, uint cbw, int width, int height)
    {
        return ReadHalfWords(cbp, cbw, width, height, signedOrder: true, depth: true);
    }

    /// <summary>Copies words out of the memory as they are stored, starting at a block.</summary>
    /// <param name="bp">The first block.</param>
    /// <param name="wordCount">The number of words; a word past the end of the memory reads as zero.</param>
    /// <returns>The words.</returns>
    public uint[] ReadRawBlockWords(uint bp, int wordCount)
    {
        var words = new uint[wordCount];
        var first = (long)bp * WordsPerBlock;
        for (var i = 0; i < words.Length; i++)
        {
            var address = first + i;
            if (address < WordCount)
            {
                words[i] = _words[address];
            }
        }

        return words;
    }

    /// <summary>
    ///     Copies bytes into the memory as they are stored, starting at a block: a captured memory image, or a
    ///     block a test prepares. Bytes past the end of the memory are dropped, and a last group of fewer than
    ///     four bytes replaces its whole word, the missing bytes being zero.
    /// </summary>
    /// <param name="bp">The first block.</param>
    /// <param name="data">The bytes, low byte of each word first.</param>
    public void WriteRawBytes(uint bp, ReadOnlySpan<byte> data)
    {
        var first = (long)bp * WordsPerBlock;
        if (first >= WordCount)
        {
            return;
        }

        var target = _words.AsSpan((int)first);
        var whole = Math.Min(data.Length / 4, target.Length);
        for (var i = 0; i < whole; i++)
        {
            target[i] = BinaryPrimitives.ReadUInt32LittleEndian(data[(i * 4)..]);
        }

        var rest = data[(whole * 4)..];
        if (rest.Length is > 0 and < 4 && whole < target.Length)
        {
            // A last, incomplete word is stored whole: the bytes given, then zero.
            var last = 0u;
            for (var i = 0; i < rest.Length; i++)
            {
                last |= (uint)rest[i] << (i * 8);
            }

            target[whole] = last;
        }
    }

    // A 24-bit depth value has no fourth byte. Its read reports 128, the GS's alpha for "one".
    private const byte DepthAlpha = 128;

    /// <summary>Stores one pixel given as four bytes.</summary>
    /// <param name="dbp">The buffer's first block.</param>
    /// <param name="dbw">The buffer's width in units of 64 pixels.</param>
    /// <param name="dpsm">The pixel storage format; a format this class does not draw in is not written.</param>
    /// <param name="x">The pixel's column; a negative column is not written.</param>
    /// <param name="y">The pixel's row; a negative row is not written.</param>
    /// <param name="r">Red, or the lowest byte of a depth value.</param>
    /// <param name="g">Green, or the second byte of a depth value.</param>
    /// <param name="b">Blue, or the third byte of a depth value.</param>
    /// <param name="a">Alpha, or the highest byte of a 32-bit depth value.</param>
    /// <param name="fbmsk">
    ///     The stored bits to keep. For a 32- or 24-bit format bit n protects stored bit n, and a 24-bit format
    ///     keeps its top byte whatever the mask says. For a 16-bit format the low 16 bits protect the 16 stored
    ///     bits as they are stored; the caller converts a mask given in the 32-bit layout.
    /// </param>
    /// <remarks>
    ///     A 16-bit colour keeps the five high bits of red, green and blue and one alpha bit, set from 128 up. A
    ///     16-bit depth value is the red byte below the green byte, stored as given.
    /// </remarks>
    public void WritePixel(uint dbp, uint dbw, uint dpsm, int x, int y, byte r, byte g, byte b, byte a, uint fbmsk = 0)
    {
        if (x < 0 || y < 0)
        {
            return;
        }

        switch (dpsm)
        {
            case PSMCT32:
            case PSMZ32:
                Store(Ps2GsPixelAddress.Word(dbp, dbw, x, y, dpsm == PSMZ32),
                    Ps2GsPixelPacking.Pack(r, g, b, a), fbmsk);
                break;
            case PSMCT24:
            case PSMZ24:
                Store(Ps2GsPixelAddress.Word(dbp, dbw, x, y, dpsm == PSMZ24),
                    Ps2GsPixelPacking.Pack(r, g, b, a), fbmsk | TopByte);
                break;
            case PSMCT16:
            case PSMCT16S:
            {
                var (address, half) = Ps2GsPixelAddress.HalfWord(dbp, dbw, x, y, dpsm == PSMCT16S, depth: false);
                var colour = (r >> 3) | (g >> 3 << 5) | (b >> 3 << 10) | (a >> 7 << 15);
                StoreHalf(address, half, (ushort)colour, (ushort)fbmsk);
                break;
            }
            case PSMZ16:
            case PSMZ16S:
            {
                var (address, half) = Ps2GsPixelAddress.HalfWord(dbp, dbw, x, y, dpsm == PSMZ16S, depth: true);
                StoreHalf(address, half, (ushort)(r | g << 8), (ushort)fbmsk);
                break;
            }
        }
    }

    /// <summary>Reads one pixel as four bytes.</summary>
    /// <param name="dbp">The buffer's first block.</param>
    /// <param name="dbw">The buffer's width in units of 64 pixels.</param>
    /// <param name="dpsm">The pixel storage format; a format this class does not draw in reads as zero.</param>
    /// <param name="x">The pixel's column; a negative column reads as zero.</param>
    /// <param name="y">The pixel's row; a negative row reads as zero.</param>
    /// <param name="texa">
    ///     The TEXA register for a 16-bit pixel's alpha, or zero to report the stored alpha bit as 0 or 255.
    /// </param>
    /// <returns>
    ///     The four stored bytes of a 32-bit pixel or depth value and of a 24-bit colour (whose fourth byte is
    ///     whatever the word holds); the three bytes of a 24-bit depth value with 128; and for every 16-bit format
    ///     the three five-bit fields widened to bytes with the alpha TEXA gives the stored bit.
    /// </returns>
    public (byte R, byte G, byte B, byte A) ReadPixelRgba(uint dbp, uint dbw, uint dpsm, int x, int y, ulong texa = 0)
    {
        if (x < 0 || y < 0)
        {
            return default;
        }

        switch (dpsm)
        {
            case PSMCT32:
            case PSMCT24:
            case PSMZ32:
            {
                var word = Load(Ps2GsPixelAddress.Word(dbp, dbw, x, y, dpsm == PSMZ32));
                return ((byte)word, (byte)(word >> 8), (byte)(word >> 16), (byte)(word >> 24));
            }
            case PSMZ24:
            {
                var word = Load(Ps2GsPixelAddress.Word(dbp, dbw, x, y, depth: true));
                return ((byte)word, (byte)(word >> 8), (byte)(word >> 16), DepthAlpha);
            }
            case PSMCT16:
            case PSMCT16S:
            case PSMZ16:
            case PSMZ16S:
            {
                var (address, half) = Ps2GsPixelAddress.HalfWord(dbp, dbw, x, y,
                    signedOrder: dpsm is PSMCT16S or PSMZ16S, depth: dpsm is PSMZ16 or PSMZ16S);
                var pixel = LoadHalf(address, half);
                var alpha = texa != 0
                    ? Ps2TexPixelDecoder.ExpandTexaAlpha(pixel, texa)
                    : (pixel & 0x8000) != 0 ? byte.MaxValue : byte.MinValue;
                return (Ps2GsPixelPacking.Widen(pixel), Ps2GsPixelPacking.Widen(pixel >> 5),
                    Ps2GsPixelPacking.Widen(pixel >> 10), alpha);
            }
            default:
                return default;
        }
    }

    private void WriteWords(uint basePointer, uint bufferWidth, int width, int height, ReadOnlySpan<byte> data,
        int startX, int startY, bool depth, uint keptBits)
    {
        var word = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++, word++)
            {
                if (word * 4 + 4 > data.Length)
                {
                    return;
                }

                var source = SourceWordOffset(word, data.Length);
                Store(Ps2GsPixelAddress.Word(basePointer, bufferWidth, startX + x, startY + y, depth),
                    BinaryPrimitives.ReadUInt32LittleEndian(data[source..]), keptBits);
            }
        }
    }

    private byte[] ReadWords(uint basePointer, uint bufferWidth, int width, int height, bool depth, uint readBits)
    {
        var bytes = new byte[checked(width * height * 4)];
        var target = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++, target += 4)
            {
                var value = Load(Ps2GsPixelAddress.Word(basePointer, bufferWidth, x, y, depth)) & readBits;
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(target), value);
            }
        }

        return bytes;
    }

    private void WriteHalfWords(uint basePointer, uint bufferWidth, int width, int height, ReadOnlySpan<byte> data,
        int startX, int startY, bool signedOrder, bool depth)
    {
        var halfWord = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++, halfWord++)
            {
                if (halfWord * 2 + 2 > data.Length)
                {
                    return;
                }

                var source = SourceWordOffset(halfWord / 2, data.Length) + halfWord % 2 * 2;
                var (address, half) = Ps2GsPixelAddress.HalfWord(basePointer, bufferWidth, startX + x, startY + y,
                    signedOrder, depth);
                StoreHalf(address, half, BinaryPrimitives.ReadUInt16LittleEndian(data[source..]), keptBits: 0);
            }
        }
    }

    private byte[] ReadHalfWords(uint basePointer, uint bufferWidth, int width, int height, bool signedOrder,
        bool depth)
    {
        var bytes = new byte[checked(width * height * 2)];
        var target = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++, target += 2)
            {
                var (address, half) = Ps2GsPixelAddress.HalfWord(basePointer, bufferWidth, x, y, signedOrder, depth);
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(target), LoadHalf(address, half));
            }
        }

        return bytes;
    }

    /// <summary>
    ///     The byte offset of the source word that supplies a transfer's n-th word. Within each complete group of
    ///     four source words the capture's word order decides; a last, shorter group is read as it lies.
    /// </summary>
    private int SourceWordOffset(int word, int dataLength)
    {
        if (gifQwordWordOrder.IsIdentity)
        {
            return word * 4;
        }

        var group = word / 4 * 16;
        return group + 16 <= dataLength ? group + gifQwordWordOrder.MapWord(word % 4) * 4 : word * 4;
    }

    private uint Load(int address)
    {
        return (uint)address < WordCount ? _words[address] : 0u;
    }

    /// <summary>Replaces the bits of a word that are not kept.</summary>
    private void Store(int address, uint value, uint keptBits)
    {
        if ((uint)address < WordCount)
        {
            _words[address] = (_words[address] & keptBits) | (value & ~keptBits);
        }
    }

    private ushort LoadHalf(int address, int half)
    {
        return (ushort)(Load(address) >> (half * 16));
    }

    /// <summary>Replaces the bits of one half of a word that are not kept.</summary>
    private void StoreHalf(int address, int half, ushort value, ushort keptBits)
    {
        var shift = half * 16;
        Store(address, (uint)value << shift, ~(0xFFFFu << shift) | ((uint)keptBits << shift));
    }
}
