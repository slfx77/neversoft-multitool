// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Tile uploads selected by the retail game's level presentation routine at bank 3, address 4000.</summary>
internal static class GbcThps3TileStates
{
    private const int SourceBank = 6;
    private const int RomBankBytes = 0x4000;
    internal const int Destination = 0x1000; // VRAM bank 0, hardware address 9000.

    private static readonly ushort[][] Addresses =
    [
        [0x4FC0, 0x4FE0],
        [0x5080, 0x5100, 0x5180, 0x5200, 0x5280, 0x5300, 0x5380, 0x5400, 0x5480],
        [0x5540, 0x5580, 0x55C0],
        [0x5630, 0x5660],
        [0x56D0, 0x5710]
    ];

    private static readonly int[] Sizes = [32, 128, 64, 48, 64];

    internal static int CountFor(int levelIndex) =>
        (uint)levelIndex < Addresses.Length ? Addresses[levelIndex].Length : 0;

    internal static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> rom, int levelIndex, int stateIndex)
    {
        if ((uint)stateIndex >= CountFor(levelIndex))
        {
            throw new ArgumentOutOfRangeException(nameof(stateIndex), "This level does not have that tile state.");
        }

        var offset = SourceBank * RomBankBytes + Addresses[levelIndex][stateIndex] - RomBankBytes;
        return rom.Slice(offset, Sizes[levelIndex]);
    }
}
