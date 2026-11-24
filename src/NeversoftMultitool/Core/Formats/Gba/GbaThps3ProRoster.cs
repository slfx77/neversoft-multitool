// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>The fixed skaters and fresh-career outfits selected by the retail AT3E cartridge.</summary>
public static class GbaThps3ProRoster
{
    public const int RecordSize = 0x44;
    private const int RomBase = 0x08000000;
    private const int RosterPointer = 0x2BF0;
    private const int SlotCount = 17;
    private const int CustomSlot = 13;
    private const int OptionSize = 0x20;

    public sealed record Pro(int Index, string Name, int RecordOffset, int PartListAddress, int DeckRow,
        int DeckChoice, byte MaterialGroupMask)
    {
        public string EntryName => $"models/{Index:D2}_{GbaLevelCarver.Slug(Name)}.chr.gba";

        // 08020148 selects bit (face byte +11 minus one), for both the body and board.
        public bool DrawsFace(GbaThps3RiderModel.Face face) =>
            face.Flag is >= 1 and <= 8 && (MaterialGroupMask & (1 << (face.Flag - 1))) != 0;
    }

    internal static bool IsCartridge(ReadOnlySpan<byte> rom) =>
        rom.Length >= 0xB0 && rom.Slice(0xAC, 4).SequenceEqual("AT3E"u8);

    public static IReadOnlyList<Pro> Read(ReadOnlySpan<byte> rom)
    {
        if (!IsCartridge(rom)) return [];

        // Pointers loaded by the game's career initializer, named-outfit selector and deck selector.
        var roster = ReadPointer(rom, RosterPointer, SlotCount * RecordSize);
        var slots = ReadPointer(rom, 0x2CD6C, 9 * sizeof(uint));
        var decks = ReadPointer(rom, 0x2CDB0, SlotCount * GbaRiderTexturePage.DeckChoicesPerRow
            * GbaRiderTexturePage.ListRecordBytes);
        if (roster < 0 || slots < 0 || decks != GbaRiderTexturePage.DeckPartTable - RomBase) return [];
        var options = ReadPointer(rom, slots + 8 * sizeof(uint), (SlotCount * 2 + 1) * OptionSize);
        if (options < 0 || ReadWord(rom, options + SlotCount * 2 * OptionSize) != uint.MaxValue) return [];

        List<Pro> pros = [];
        for (var index = 0; index < SlotCount; index++)
        {
            // 080417C0 sends slot 13 through Create-a-Skater's eight separate clothing selectors.
            if (index == CustomSlot) continue;
            var record = roster + index * RecordSize;
            var name = ReadName(rom, record);
            if (name == null || !IsUnique(rom, roster, record)) continue;

            // 0804157A..15C8 fills the fresh appearance array with 0,2,...,32.
            // 08034010 selects that 32-byte option in slot 8. All named defaults use only
            // the primary body list (+4); do not silently drop a secondary decal list (+8).
            var option = options + 2 * index * OptionSize;
            var body = ReadPointer(rom, option + 4, GbaRiderTexturePage.ListRecordBytes);
            if (ReadWord(rom, option) == uint.MaxValue || body < 0 || ReadWord(rom, option + 8) != 0 ||
                rom[option + 12] == 0) continue;
            var parts = GbaRiderTexturePage.TryReadList(rom, RomBase + body, out _);
            if (parts == null || parts.Any(part => part.PartId >= GbaRiderTexturePage.DeckPart)) continue;

            // 08002AF0 seeds each career's deck choice to zero; 080417F6 supplies the row ID.
            var deck = decks + index * GbaRiderTexturePage.DeckChoicesPerRow * GbaRiderTexturePage.ListRecordBytes;
            var art = ReadPointer(rom, deck + 4, sizeof(uint));
            var palette = ReadPointer(rom, deck + 8, sizeof(ushort));
            if (ReadWord(rom, deck) != GbaRiderTexturePage.DeckPart || palette < 0 || art <= palette) continue;
            pros.Add(new Pro(index, name, record, RomBase + body, index, 0, rom[option + 12]));
        }
        return pros;
    }

    public static Pro? TryResolve(ReadOnlySpan<byte> rom, ReadOnlySpan<byte> record)
    {
        if (record.Length != RecordSize) return null;
        foreach (var pro in Read(rom))
        {
            if (record.SequenceEqual(rom.Slice(pro.RecordOffset, RecordSize))) return pro;
        }
        return null;
    }

    /// <summary>Reads the name of a unique original profile without loading the cartridge for each Models row.</summary>
    internal static string? ReadDisplayName(Stream cartridge, ReadOnlySpan<byte> record)
    {
        if (record.Length != RecordSize || !cartridge.CanSeek || !cartridge.CanRead ||
            cartridge.Length < RosterPointer + sizeof(uint)) return null;
        Span<byte> header = stackalloc byte[0xB0];
        cartridge.Position = 0;
        cartridge.ReadExactly(header);
        if (!IsCartridge(header)) return null;

        Span<byte> word = stackalloc byte[sizeof(uint)];
        cartridge.Position = RosterPointer;
        cartridge.ReadExactly(word);
        Span<byte> records = stackalloc byte[RecordSize * SlotCount];
        var table = PointerOffset(ReadWord(word, 0), cartridge.Length, records.Length);
        if (table < 0) return null;
        cartridge.Position = table;
        cartridge.ReadExactly(records);
        var slot = -1;
        for (var index = 0; index < SlotCount; index++)
        {
            if (!records.Slice(index * RecordSize, RecordSize).SequenceEqual(record)) continue;
            if (slot >= 0 || index == CustomSlot) return null;
            slot = index;
        }
        if (slot < 0) return null;
        var name = PointerOffset(ReadWord(record, 0), cartridge.Length, 1);
        if (name < 0) return null;
        Span<byte> bytes = stackalloc byte[(int)Math.Min(64, cartridge.Length - name)];
        cartridge.Position = name;
        cartridge.ReadExactly(bytes);
        return DecodeName(bytes);
    }

    private static bool IsUnique(ReadOnlySpan<byte> rom, int start, int record)
    {
        var selected = rom.Slice(record, RecordSize);
        for (var other = start; other < start + SlotCount * RecordSize; other += RecordSize)
        {
            if (other != record && selected.SequenceEqual(rom.Slice(other, RecordSize))) return false;
        }
        return true;
    }

    private static string? ReadName(ReadOnlySpan<byte> rom, int field)
    {
        var offset = ReadPointer(rom, field, 1);
        if (offset < 0) return null;
        return DecodeName(rom.Slice(offset, Math.Min(64, rom.Length - offset)));
    }

    private static string? DecodeName(ReadOnlySpan<byte> text)
    {
        var end = text.IndexOf((byte)0);
        return end > 0 && !text[..end].ContainsAnyExceptInRange((byte)' ', (byte)'~')
            ? Encoding.ASCII.GetString(text[..end]) : null;
    }

    private static int ReadPointer(ReadOnlySpan<byte> rom, int field, int size)
    {
        if (field < 0 || field > rom.Length - sizeof(uint)) return -1;
        return PointerOffset(ReadWord(rom, field), rom.Length, size);
    }

    private static int PointerOffset(uint address, long length, int size) =>
        address >= RomBase && (long)address - RomBase <= int.MaxValue - size &&
        (long)address - RomBase + size <= length ? (int)(address - RomBase) : -1;

    private static uint ReadWord(ReadOnlySpan<byte> rom, int field) =>
        BinaryPrimitives.ReadUInt32LittleEndian(rom[field..]);
}
