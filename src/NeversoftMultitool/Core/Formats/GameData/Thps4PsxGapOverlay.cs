// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>Reads the gap lists selected by the retail US THPS4 PlayStation level-select overlay.</summary>
internal static class Thps4PsxGapOverlay
{
    internal const string FileName = "levelsel.bin";
    private const int FirstSelector = 0x760;
    private const int LastSelector = 0x13E4;
    private const int FirstTable = 0xC6DC;
    private const int LastTable = 0x11334;
    private const int TableCount = 38;
    private const int GapCount = 285;
    private const int RowBytes = 12;
    private const uint CategoryFlag = 0x80;
    private const uint CategoryId = 0xFFFE;

    /// <summary>Returns the original assigned scores and names in the order they occur in the overlay.</summary>
    internal static IReadOnlyList<ThpsPsxGap> Read(ReadOnlySpan<byte> overlay)
    {
        if (overlay.Length < LastTable + RowBytes)
        {
            return [];
        }

        var tables = ReadTableOffsets(overlay);
        if (tables.Count != TableCount || tables.Min != FirstTable || tables.Max != LastTable)
        {
            return [];
        }

        var gaps = new List<ThpsPsxGap>(GapCount);
        var ids = new HashSet<short>();
        var slot = 0;
        foreach (var start in tables)
        {
            var category = ReadName(overlay, start + 8);
            var offset = start + RowBytes;
            slot++;
            while (offset <= overlay.Length - RowBytes && !IsTerminator(overlay, offset))
            {
                var packed = ThpsPsxLevelCatalog.Word(overlay, offset + 4);
                var id = unchecked((short)packed);
                var points = (short)(packed >> 16);
                var name = ReadName(overlay, offset + 8);
                if (id <= 0 || points < 0 || name is null || !ids.Add(id) || gaps.Count >= GapCount)
                {
                    return [];
                }
                gaps.Add(new ThpsPsxGap(slot++, id, points, name, category));
                offset += RowBytes;
            }
            if (offset > overlay.Length - RowBytes)
            {
                return [];
            }
        }
        return gaps.Count == GapCount ? gaps : [];
    }

    private static SortedSet<int> ReadTableOffsets(ReadOnlySpan<byte> overlay)
    {
        var tables = new SortedSet<int>();
        for (var selector = FirstSelector; selector <= LastSelector; selector += 4)
        {
            var low = ThpsPsxLevelCatalog.Word(overlay, selector + 4);
            // The selector uses lui v0, 1 / addiu v0, v0, signed-low before the overlay is relocated.
            if (ThpsPsxLevelCatalog.Word(overlay, selector) != 0x3C020001 || low >> 16 != 0x2442)
            {
                continue;
            }
            var address = 0x10000 + unchecked((short)low);
            if (address >= FirstTable && address <= LastTable &&
                ThpsPsxLevelCatalog.Word(overlay, address) == CategoryFlag &&
                ThpsPsxLevelCatalog.Word(overlay, address + 4) == CategoryId &&
                ReadName(overlay, address + 8) is "AIR GAPS" or "MANUAL GAPS" or "GRIND GAPS" or "LIP GAPS" or "OTHER GAPS")
            {
                tables.Add(address);
            }
        }
        return tables;
    }

    private static bool IsTerminator(ReadOnlySpan<byte> overlay, int offset) =>
        !overlay.Slice(offset, RowBytes).ContainsAnyExcept((byte)0);

    private static string? ReadName(ReadOnlySpan<byte> overlay, int field)
    {
        var address = ThpsPsxLevelCatalog.Word(overlay, field);
        return address > 0 && address < overlay.Length
            ? ThpsPsxLevelCatalog.PrintableText(overlay[(int)address..], false, 64)
            : null;
    }
}
