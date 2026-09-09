using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Validated CGB cartridge header; this does not identify proprietary asset layouts.</summary>
public sealed record GbcCartridgeHeader(
    string Title,
    string ManufacturerCode,
    byte CgbFlag,
    byte CartridgeType,
    byte RomSizeCode,
    int RomBytes,
    byte RamSizeCode,
    int RamBytes,
    string NewLicenseeCode,
    byte OldLicenseeCode,
    byte SgbFlag,
    byte DestinationCode,
    byte Revision,
    byte HeaderChecksum,
    ushort GlobalChecksum,
    string HeaderHex)
{
    public const int MaximumRomBytes = 8 * 1024 * 1024;

    private static readonly byte[] Logo = Convert.FromHexString(
        "CEED6666CC0D000B03730083000C000D0008111F8889000EDCCC6EE6DDDDD999BBBB67636E0EECCCDDDC999FBBB9333E");

    public int RomBanks => RomBytes / 16384;

    /// <summary>Requires exact declared ROM extent, logo, header checksum and global checksum.</summary>
    public static GbcCartridgeHeader Read(ReadOnlySpan<byte> rom)
    {
        if (rom.Length is < 32768 or > MaximumRomBytes || !rom.Slice(0x104, 48).SequenceEqual(Logo))
        {
            throw new InvalidDataException("Missing or invalid Game Boy cartridge logo/extent");
        }

        if (rom[0x143] is not (0x80 or 0xC0))
        {
            throw new InvalidDataException("Cartridge does not declare CGB support");
        }

        var sizeCode = rom[0x148];
        if (sizeCode > 8 || rom.Length != 32768 << sizeCode)
        {
            throw new InvalidDataException("Cartridge length differs from its declared ROM size");
        }

        var ramBytes = rom[0x149] switch
        {
            0 => 0,
            2 => 8192,
            3 => 32768,
            4 => 131072,
            5 => 65536,
            _ => throw new InvalidDataException("Unsupported cartridge RAM-size code")
        };
        byte headerChecksum = 0;
        for (var at = 0x134; at <= 0x14C; at++)
        {
            headerChecksum = unchecked((byte)(headerChecksum - rom[at] - 1));
        }

        if (headerChecksum != rom[0x14D])
        {
            throw new InvalidDataException("Cartridge header checksum mismatch");
        }

        uint total = 0;
        for (var at = 0; at < rom.Length; at++)
        {
            if (at is not (0x14E or 0x14F))
            {
                total += rom[at];
            }
        }

        var globalChecksum = BinaryPrimitives.ReadUInt16BigEndian(rom.Slice(0x14E, 2));
        if ((ushort)total != globalChecksum)
        {
            throw new InvalidDataException("Cartridge global checksum mismatch");
        }

        return new GbcCartridgeHeader(Encoding.ASCII.GetString(rom.Slice(0x134, 11)).TrimEnd('\0', ' '),
            Encoding.ASCII.GetString(rom.Slice(0x13F, 4)), rom[0x143], rom[0x147], sizeCode, rom.Length,
            rom[0x149], ramBytes, Encoding.ASCII.GetString(rom.Slice(0x144, 2)), rom[0x14B], rom[0x146], rom[0x14A],
            rom[0x14C], headerChecksum, globalChecksum, Convert.ToHexStringLower(rom.Slice(0x100, 80)));
    }
}
