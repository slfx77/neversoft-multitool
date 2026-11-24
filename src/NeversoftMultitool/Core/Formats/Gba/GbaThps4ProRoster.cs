using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>THPS4's named profiles and the starting equipment used by the animated rider.</summary>
public static class GbaThps4ProRoster
{
    public const int RecordSize = 0x44;
    private const int ProCount = 18;
    private const int RomBase = 0x08000000;
    private const int ProTablePointer = 0x5448;
    private const int RiderDirectoryPointer = 0x38948;

    public sealed record Pro(int Index, string Name, int RecordOffset, int ModelDirectoryOffset,
        int OutfitIndex, int DeckIndex, byte FaceGroupMask, int AlternatePart)
    {
        // The draw-list builder (0803116C) shifts the outfit mask by face byte +11.
        public bool DrawsFace(GbaThps4RiderModel.Face face) =>
            face.Flag < 8 && (FaceGroupMask & (1 << face.Flag)) != 0;
    }

    public static IReadOnlyList<Pro> Read(ReadOnlySpan<byte> rom)
    {
        if (rom.Length < 0xC0 || !rom.Slice(0xAC, 4).SequenceEqual("AT6E"u8))
        {
            return [];
        }

        // 080052B8 reads 68-byte profiles. 0800625E branches to the custom-skater
        // outfit for character 18. All fixed profiles load directory row 0 at 08038566.
        var table = ReadPointer(rom, ProTablePointer, (ProCount + 1) * RecordSize);
        var directory = ReadPointer(rom, RiderDirectoryPointer, GbaThps4RiderModel.DirectoryRecordSize);
        var model = ReadPointer(rom, directory, GbaThps4RiderModel.HeaderSize);
        var optionSlot = GbaThps4RiderTexturePage.OutfitSlot;
        var slotPointer = GbaThps4RiderTexturePage.SlotTable - RomBase + optionSlot * sizeof(uint);
        var options = ReadPointer(rom, slotPointer, 2 * ProCount * GbaThps4RiderTexturePage.OptionRecordBytes);
        if (table < 0 || model < 0 || options < 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(rom[(directory + 4)..]) != 0 ||
            !rom.Slice(model, 4).SequenceEqual("S3D\x06"u8) ||
            GbaThps4RiderTexturePage.OptionCount(rom, optionSlot) != 2 * ProCount)
        {
            return [];
        }

        List<Pro> profiles = [];
        for (var index = 0; index < ProCount; index++)
        {
            var offset = table + index * RecordSize;
            var name = ReadName(rom, offset);
            // The initial outfit is the first of the pro's two options. Deck selection
            // starts at variant zero; 0803D828 addresses ten 12-byte entries per pro.
            var outfit = 2 * index;
            var deck = 10 * index;
            if (name == null || !HasUniqueRecord(rom, table, offset) ||
                GbaThps4RiderTexturePage.ReadOption(rom, optionSlot, outfit) is not { Parts.Count: > 0 } ||
                GbaThps4RiderTexturePage.ReadDeckEntry(rom, deck) == null)
            {
                continue;
            }

            var option = options + outfit * GbaThps4RiderTexturePage.OptionRecordBytes;
            // 08039722 reads +16. A named part substitutes the model's alternate
            // vertex/face bank (0803177C); -1 keeps all ordinary part banks.
            var alternatePart = BinaryPrimitives.ReadInt32LittleEndian(rom[(option + 16)..]);
            if (alternatePart is >= -1 and < 4)
            {
                profiles.Add(new Pro(index, name, offset, directory, outfit, deck, rom[option + 12], alternatePart));
            }
        }

        return profiles;
    }

    public static Pro? TryResolve(ReadOnlySpan<byte> rom, ReadOnlySpan<byte> record)
    {
        if (record.Length != RecordSize)
        {
            return null;
        }

        foreach (var profile in Read(rom))
        {
            if (rom.Slice(profile.RecordOffset, RecordSize).SequenceEqual(record))
            {
                return profile;
            }
        }

        return null;
    }

    private static bool HasUniqueRecord(ReadOnlySpan<byte> rom, int table, int offset)
    {
        var record = rom.Slice(offset, RecordSize);
        for (var other = table; other <= table + ProCount * RecordSize; other += RecordSize)
        {
            if (other != offset && rom.Slice(other, RecordSize).SequenceEqual(record))
            {
                return false;
            }
        }
        return true;
    }

    private static string? ReadName(ReadOnlySpan<byte> rom, int field)
    {
        var start = ReadPointer(rom, field, 1);
        if (start < 0) return null;
        var bytes = rom.Slice(start, Math.Min(64, rom.Length - start));
        var end = bytes.IndexOf((byte)0);
        return end > 0 && !bytes[..end].ContainsAnyExceptInRange((byte)' ', (byte)'~')
            ? Encoding.ASCII.GetString(bytes[..end])
            : null;
    }

    private static int ReadPointer(ReadOnlySpan<byte> rom, int field, int size)
    {
        if (field < 0 || field > rom.Length - sizeof(uint)) return -1;
        var address = BinaryPrimitives.ReadUInt32LittleEndian(rom[field..]);
        return address >= RomBase && (long)address - RomBase + size <= rom.Length
            ? (int)(address - RomBase)
            : -1;
    }
}
