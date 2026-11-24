// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>Stock PlayStation skaters and their original player-select bank in THPS2's US executable.</summary>
internal static class Thps2PsxRoster
{
    internal const string ExecutableName = "SLUS_010.66";
    internal const string FrontEndBank = "anims_fe.psx";
    // playsel.bin +0x2E10 loads anims_fe. At +0x2F38..2F70 it starts slot zero
    // at unit speed. SLUS 0x8004A7F4 resets its integer and fractional frame counters.
    internal const int SelectTick = 0;

    private const int ImageOffset = 0x800;
    private const uint LoadAddress = 0x80010000;
    private const int TableOffset = 0xA7034;
    private const int RecordSize = 0x154;
    private const int SlotCount = 20;

    internal sealed record Entry(int Index, int RecordOffset, string Name, string GameplayFile,
        string LowDetailFile, string AlternateFile, string DeckMenuImage, int SelectSlot, int SelectFrames)
    {
        // playsel.bin +0x5E04..5E34 replaces byte 2 in the inventory bitmap name for the 3D draw.
        internal string DefaultDeckTexture => string.Concat(DeckMenuImage.AsSpan(0, 2), "g", DeckMenuImage.AsSpan(3));
    }

    internal static IReadOnlyList<Entry> Read(ReadOnlySpan<byte> executable)
    {
        if (executable.Length < TableOffset + SlotCount * RecordSize ||
            !executable.StartsWith("PS-X EXE"u8) || Word(executable, 0x18) != LoadAddress)
            return [];
        var imageSize = Word(executable, 0x1C);
        if (imageSize > executable.Length - ImageOffset || imageSize < TableOffset + SlotCount * RecordSize - ImageOffset)
            return [];
        executable = executable[..(ImageOffset + (int)imageSize)];

        // playsel.bin +0x2CC8 indexes 0x800B6834 + skater * 0x154. Match this retail
        // layout before interpreting pointers from a different PS-X executable.
        if (ReadString(executable, TableOffset) != "hawk2" ||
            ReadString(executable, TableOffset + (SlotCount - 1) * RecordSize) != "secret3")
            return [];
        var entries = new List<Entry>(SlotCount - 4);
        var models = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var slotIndex = 0; slotIndex < SlotCount; slotIndex++)
        {
            var record = TableOffset + slotIndex * RecordSize;
            var gameplay = ReadString(executable, record);
            if (gameplay == "error") continue; // Four custom slots have no stored player-authored outfit.
            var low = ReadString(executable, record + 4);
            var alternate = ReadString(executable, record + 8);
            var name = ReadString(executable, record + 0x20);
            var deck = ReadString(executable, record + 0x28);
            // On changing the selected skater, playsel.bin +0x279C..27AC starts this record's
            // own slot. The four counts are the original anims_fe 0x2C directory entries.
            var slot = Word(executable, record + 0x148);
            var frames = slot switch { 0 => 49, 1 => 46, 2 => 50, 3 => 90, _ => 0 };
            if (gameplay is null || low is null || alternate is null || name is null || deck is null || frames == 0 ||
                !IsStem(gameplay) || !IsStem(low) || !IsStem(alternate) ||
                !deck.StartsWith("s2d", StringComparison.OrdinalIgnoreCase) ||
                !deck.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase) || !IsStem(deck[..^4]) ||
                !models.Add(gameplay)) return [];
            entries.Add(new Entry(slotIndex, record, name, gameplay + ".psx", low + ".psx", alternate + ".psx",
                deck, (int)slot, frames));
        }
        return entries;
    }

    private static bool IsStem(string value) => value.Length is > 0 and <= 8 &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static uint Word(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

    private static string? ReadString(ReadOnlySpan<byte> executable, int field)
    {
        var pointer = Word(executable, field);
        if (pointer < LoadAddress || pointer - LoadAddress >= executable.Length - ImageOffset) return null;
        var bytes = executable[(ImageOffset + (int)(pointer - LoadAddress))..];
        var length = bytes[..Math.Min(bytes.Length, 65)].IndexOf((byte)0);
        if (length < 1 || bytes[..length].ContainsAnyExceptInRange((byte)0x20, (byte)0x7E)) return null;
        return Encoding.ASCII.GetString(bytes[..length]);
    }
}
