using static NeversoftMultitool.Core.Formats.Texture.Ps2.Ps2GsVramTables;

namespace NeversoftMultitool.Core.Formats.Texture.Ps2;

internal sealed partial class Ps2GsVram
{
    // PCSX2 GSLocalMemory.h:75 / :479-483 — Z swizzles reuse the PSMCT block/column tables
    // with blockXor=0x18. The resulting pixel-address XOR is blockXor << (blockShiftX +
    // blockShiftY). PSMCT32's 8×8-pixel block gives shift=6 → 0x18 << 6 = 0x600. PSMCT16's
    // 16×8 block gives shift=7 → 0x18 << 7 = 0xC00 in halfword units, whose low bit is 0
    // so the word-index XOR is also 0x600 and the half selector is unchanged.
    private const int PsmZWordXor = 0x18 << 6;

    private static int GetWordAddressPSMCT32(uint dbp, uint dbw, int x, int y)
    {
        var pageX = x / 64;
        var pageY = y / 32;
        var page = (int)(pageX + pageY * dbw);

        var blockX = x % 64 / 8;
        var blockY = y % 32 / 8;
        var block = Block32[blockY * 8 + blockX];

        var word = ColumnOffset32[y % 8, x % 8];

        return (int)(dbp * 64) + page * 2048 + block * 64 + word;
    }

    private static int GetWordAddressPSMZ32(uint dbp, uint dbw, int x, int y)
    {
        return GetWordAddressPSMCT32(dbp, dbw, x, y) ^ PsmZWordXor;
    }

    // ---- PSMCT16 addressing ----

    /// <summary>Uses Shared's original 16-bit address kernel with this application's color-layout table.</summary>
    /// <param name="dbp">The captured base pointer in 256-byte blocks.</param>
    /// <param name="dbw">The captured buffer width in 64-pixel units.</param>
    /// <param name="x">The original horizontal pixel coordinate.</param>
    /// <param name="y">The original vertical pixel coordinate.</param>
    /// <param name="signedMode">Selects the existing PSMCT16S table instead of PSMCT16.</param>
    /// <returns>The unchanged word address and halfword selector before existing depth/bounds processing.</returns>
    private static (int wordAddr, int half) GetWordAddressPSMCT16(uint dbp, uint dbw, int x, int y, bool signedMode)
    {
        return Slfx77.Multitool.Media.Images.Ps2Gs16Addressing.GetWordAddress(dbp, dbw, x, y,
            signedMode ? Block16S : Block16);
    }

    private static (int wordAddr, int half) GetWordAddressPSMZ16(uint dbp, uint dbw, int x, int y, bool signedMode)
    {
        var (addr, half) = GetWordAddressPSMCT16(dbp, dbw, x, y, signedMode);
        return (addr ^ PsmZWordXor, half);
    }

    // ---- PSMT4 addressing ----

    private int ReadNibblePSMT4(uint tbp, uint tbw, int x, int y)
    {
        var pageX = x / 128;
        var pageY = y / 128;
        var page = (int)(pageX + pageY * (tbw >> 1));

        var blockX = x % 128 / 32;
        var blockY = y % 128 / 16;
        var block = Block4[blockY * 4 + blockX];

        var offset = ColumnOffset4[y % 16, x % 32];
        var addr = (int)(tbp * 64) + page * 2048 + block * 64 + (offset >> 3);
        if (addr < 0 || addr >= VramWords)
        {
            return 0;
        }

        var vramWord = _vram[addr];
        var shift = (offset & 0x7) * 4;
        return (int)((vramWord >> shift) & 0xF);
    }

    // ---- PSMT8 addressing ----

    private byte ReadBytePSMT8(uint tbp, uint tbw, int x, int y)
    {
        var pageX = x / 128;
        var pageY = y / 64;
        var page = (int)(pageX + pageY * (tbw >> 1));

        var blockX = x % 128 / 16;
        var blockY = y % 64 / 16;
        var block = Block8[blockY * 8 + blockX];

        var offset = ColumnOffset8[y % 16, x % 16];
        var addr = (int)(tbp * 64) + page * 2048 + block * 64 + (offset >> 2);
        if (addr < 0 || addr >= VramWords)
        {
            return 0;
        }

        var vramWord = _vram[addr];
        return (byte)((vramWord >> ((offset & 0x3) * 8)) & 0xFF);
    }

    // ---- PSMT4 write (for rare PSMT4-format uploads) ----

    private void WriteRectPSMT4(uint dbp, uint dbw, int rrw, int rrh, ReadOnlySpan<byte> data, int dsax, int dsay)
    {
        for (var y = 0; y < rrh; y++)
        {
            for (var x = 0; x < rrw; x++)
            {
                var pixelIdx = y * rrw + x;
                var byteIdx = pixelIdx / 2;
                if (byteIdx >= data.Length)
                {
                    return;
                }

                var nibble = (data[byteIdx] >> ((pixelIdx & 1) * 4)) & 0xF;
                WriteNibblePSMT4(dbp, dbw, dsax + x, dsay + y, nibble);
            }
        }
    }

    private void WriteNibblePSMT4(uint dbp, uint dbw, int x, int y, int nibble)
    {
        var pageX = x / 128;
        var pageY = y / 128;
        var page = (int)(pageX + pageY * (dbw >> 1));

        var blockX = x % 128 / 32;
        var blockY = y % 128 / 16;
        var block = Block4[blockY * 4 + blockX];

        var offset = ColumnOffset4[y % 16, x % 32];
        var addr = (int)(dbp * 64) + page * 2048 + block * 64 + (offset >> 3);
        if (addr < 0 || addr >= VramWords)
        {
            return;
        }

        var shift = (offset & 0x7) * 4;
        _vram[addr] = (_vram[addr] & ~(0xFu << shift)) | ((uint)(nibble & 0xF) << shift);
    }

    // ---- PSMT8 write (for rare PSMT8-format uploads) ----

    private void WriteRectPSMT8(uint dbp, uint dbw, int rrw, int rrh, ReadOnlySpan<byte> data, int dsax, int dsay)
    {
        var srcOff = 0;
        for (var y = 0; y < rrh; y++)
        {
            for (var x = 0; x < rrw; x++)
            {
                if (srcOff >= data.Length)
                {
                    return;
                }

                WriteBytePSMT8(dbp, dbw, dsax + x, dsay + y, data[srcOff++]);
            }
        }
    }

    private void WriteBytePSMT8(uint dbp, uint dbw, int x, int y, byte value)
    {
        var pageX = x / 128;
        var pageY = y / 64;
        var page = (int)(pageX + pageY * (dbw >> 1));

        var blockX = x % 128 / 16;
        var blockY = y % 64 / 16;
        var block = Block8[blockY * 8 + blockX];

        var offset = ColumnOffset8[y % 16, x % 16];
        var addr = (int)(dbp * 64) + page * 2048 + block * 64 + (offset >> 2);
        if (addr < 0 || addr >= VramWords)
        {
            return;
        }

        var shift = (offset & 0x3) * 8;
        _vram[addr] = (_vram[addr] & ~(0xFFu << shift)) | ((uint)value << shift);
    }
}
