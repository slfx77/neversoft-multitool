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
}
