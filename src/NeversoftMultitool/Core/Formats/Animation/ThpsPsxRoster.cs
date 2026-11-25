// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>Stock player-select outfits and animation slots in the original US PlayStation releases.</summary>
internal static class ThpsPsxRoster
{
    internal const string Thps1ExecutableName = "SLUS_008.60";
    internal const string Thps2ExecutableName = "SLUS_010.66";
    internal const string Thps3ExecutableName = "SLUS_014.19";
    internal const string Thps4ExecutableName = "SLUS_014.85";
    internal const string FrontEndBank = "anims_fe.psx";
    // The original animation start resets the frame counters (THPS2 SLUS 0x8004A7F4;
    // THPS3 SLUS 0x8004B470..478). The selected character opens on tick zero.
    internal const int SelectTick = 0;

    private const int ImageOffset = 0x800;
    private const uint LoadAddress = 0x80010000;
    private const int RecordSize = 0x154;
    internal enum Release { Thps2, Thps3, Thps1, Thps4 }

    // playsel.bin indexes these tables at 0x800B6834 (THPS2 +0x2CC8)
    // and 0x800B7A9C (THPS3 +0x52F4). THPS4 +0x52F8 uses 0x800B9B00,
    // and its selection loops at +0x47B0 and +0x4CAC visit eighteen records.
    private sealed record Layout(Release Game, string Executable, int Table, int Slots, string FirstBody, string LastBody)
    {
        // In THPS1 the game copies Private Carrera's separate record into the bonus slot.
        internal int RecordOffset(int index) => Game == Release.Thps1 && index == Slots - 1
            ? 0x98740 : Table + index * RecordSize;
    }
    private static readonly Layout[] Layouts =
    [
        new(Release.Thps1, Thps1ExecutableName, 0x94CFC, 12, "hawk", "skater"),
        new(Release.Thps2, Thps2ExecutableName, 0xA7034, 20, "hawk2", "secret3"),
        new(Release.Thps3, Thps3ExecutableName, 0xA829C, 18, "hawk2", "secret2"),
        new(Release.Thps4, Thps4ExecutableName, 0xAA300, 18, "hawk2", "bam")
    ];

    internal sealed record Entry(int Index, int RecordOffset, string Name, string GameplayFile,
        string? LowDetailFile, string? AlternateFile, string DeckMenuImage, int SelectSlot, int SelectFrames)
    {
        internal required Release Game { get; init; }
        internal string SelectBankFile { get; init; } = FrontEndBank;
        internal string? TwoPlayerFile { get; init; }
        internal uint? DeckTextureChecksum { get; init; }
        // SLUS_008.60 at 0x800256AC replaces byte 1 with '_' for the in-game deck.
        // playsel.bin replaces byte 2 of the inventory bitmap name for the 3D draw
        // (THPS2 +0x5E04..5E34, THPS3 and THPS4 +0x5454..5474).
        internal string DefaultDeckTexture => Game == Release.Thps1
            ? string.Concat(DeckMenuImage.AsSpan(0, 1), "_", DeckMenuImage.AsSpan(2))
            : string.Concat(DeckMenuImage.AsSpan(0, 2), "g", DeckMenuImage.AsSpan(3));
    }

    internal static bool IsExecutable(string name) =>
        Layouts.Any(layout => layout.Executable.Equals(name, StringComparison.OrdinalIgnoreCase));

    internal static int FrontEndFrames(Release game, int slot) => (game, slot) switch
    {
        (Release.Thps1, 0) => 29, (Release.Thps1, _) => 0,
        (_, 0) => 49, (_, 1) => 46, (_, 2) => game == Release.Thps2 ? 50 : 64, (_, 3) => 90, _ => 0
    };

    internal static IReadOnlyList<Entry> Read(ReadOnlySpan<byte> executable, string? executableName = null)
    {
        if (executable.Length < ImageOffset || !executable.StartsWith("PS-X EXE"u8) || Word(executable, 0x18) != LoadAddress)
            return [];
        var imageSize = Word(executable, 0x1C);
        if (imageSize > executable.Length - ImageOffset) return [];
        executable = executable[..(ImageOffset + (int)imageSize)];
        Layout? layout = null;
        foreach (var candidate in Layouts)
        {
            if (executableName != null && !candidate.Executable.Equals(executableName, StringComparison.OrdinalIgnoreCase))
                continue;
            var lastRecord = candidate.RecordOffset(candidate.Slots - 1);
            if (executable.Length < lastRecord + RecordSize ||
                ReadString(executable, candidate.Table) != candidate.FirstBody ||
                ReadString(executable, lastRecord) != candidate.LastBody)
                continue;
            if (layout != null) return [];
            layout = candidate;
        }
        if (layout is null) return [];
        var entries = new List<Entry>(layout.Slots);
        var models = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var slotIndex = 0; slotIndex < layout.Slots; slotIndex++)
        {
            var record = layout.RecordOffset(slotIndex);
            if (layout.Game == Release.Thps1)
            {
                var entry = ReadThps1(executable, record, slotIndex);
                if (entry is null || !models.Add(entry.GameplayFile)) return [];
                entries.Add(entry);
                continue;
            }
            // These releases mark player-authored outfit slots with bit 1; their default
            // executable strings are placeholders even when a stored model stem is substituted.
            if ((Word(executable, record + 0x140) & 2) != 0) continue;
            var gameplay = ReadString(executable, record);
            var low = ReadString(executable, record + 4);
            var alternate = ReadString(executable, record + 8);
            var name = ReadString(executable, record + 0x20);
            var deck = ReadString(executable, record + 0x28);
            // playsel.bin +0x279C (THPS2) and +0x1F24 (THPS3/4) start this player's slot at unit speed.
            var slot = unchecked((int)Word(executable, record + 0x148));
            var frames = FrontEndFrames(layout.Game, slot);
            if (gameplay is null or "error" || low is null || alternate is null || name is null || deck is null || frames == 0 ||
                !IsStem(gameplay) || !IsStem(low) || !IsStem(alternate) ||
                !deck.StartsWith("s2d", StringComparison.OrdinalIgnoreCase) ||
                !deck.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase) || !IsStem(deck[..^4]) ||
                !models.Add(gameplay)) return [];
            entries.Add(new Entry(slotIndex, record, name, gameplay + ".psx", low + ".psx", alternate + ".psx",
                deck, slot, frames) { Game = layout.Game });
        }
        return entries;
    }

    private static Entry? ReadThps1(ReadOnlySpan<byte> executable, int record, int index)
    {
        var body = ReadString(executable, record);
        var twoPlayer = ReadString(executable, record + 4);
        var selectBank = ReadString(executable, record + 8);
        var name = ReadString(executable, record + 0x2C);
        var texture = Word(executable, record + 0x48);
        var deck = ReadString(executable, record + 0x54);
        if (body is null || !IsStem(body) || twoPlayer is null || !IsStem(twoPlayer) ||
            selectBank is null || !IsStem(selectBank) || name is null || texture == 0 ||
            deck is null || !deck.StartsWith("b1", StringComparison.OrdinalIgnoreCase) ||
            !deck.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase) || !IsStem(deck[..^4])) return null;
        return new Entry(index, record, name, body + ".psx", null, null, deck, 0, FrontEndFrames(Release.Thps1, 0))
        {
            Game = Release.Thps1, SelectBankFile = selectBank + ".psx", TwoPlayerFile = twoPlayer + ".psx",
            DeckTextureChecksum = texture
        };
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
