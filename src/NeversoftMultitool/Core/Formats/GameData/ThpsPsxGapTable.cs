// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>A retail gap's original table slot, trigger ID, point award and display labels.</summary>
internal sealed record ThpsPsxGap(int Slot, int Id, int Points, string Name, string? Category);

/// <summary>Reads the authored gap lists in the retail US PlayStation releases of THPS1 through THPS3.</summary>
internal static class ThpsPsxGapTable
{
    private const short CategoryId = -2;
    private const uint TerminalWord = 0xFFFF;
    private const uint CategoryFlag = 0x80;
    private const int GapBytes = 8;
    private const int WordBytes = 4;

    private static readonly Layout[] Layouts =
    [
        new(0x98A58, 165, false, 0, 250, "[WIMPY GAP]", "[ARE YOU KIDDING?]"),
        new(0xACD2C, 415, true, 1100, 100, "[70FT]", "OTHER GAPS"),
        new(0xAD908, 266, true, 1000, 250, "[Flyin High!]", "OTHER GAPS")
    ];

    /// <summary>Reads named gaps in original table order, retaining their source categories where authored.</summary>
    internal static IReadOnlyList<ThpsPsxGap> Read(ReadOnlySpan<byte> executable)
    {
        var image = ThpsPsxLevelCatalog.Image(executable);
        foreach (var layout in Layouts)
        {
            var stride = GapBytes + (layout.HasCategories ? WordBytes : 0);
            var first = layout.Offset + (layout.HasCategories ? stride + WordBytes : 0);
            var end = layout.Offset + layout.Count * stride;
            if (image.Length < end + stride ||
                (layout.HasCategories && ThpsPsxLevelCatalog.Word(image, end) != 0) ||
                ThpsPsxLevelCatalog.Word(image, end + stride - GapBytes) != TerminalWord ||
                ThpsPsxLevelCatalog.Word(image, end + stride - WordBytes) != 0 ||
                ThpsPsxLevelCatalog.Word(image, first) != ((uint)layout.FirstPoints << 16 | (uint)layout.FirstId) ||
                ThpsPsxLevelCatalog.Text(image, first + WordBytes) != layout.FirstName ||
                ThpsPsxLevelCatalog.Text(image, end - WordBytes) != layout.LastName)
            {
                continue;
            }
            return ReadRows(image, layout, stride);
        }
        return [];
    }

    private static IReadOnlyList<ThpsPsxGap> ReadRows(ReadOnlySpan<byte> image, Layout layout, int stride)
    {
        var gaps = new List<ThpsPsxGap>(layout.Count);
        var ids = new HashSet<short>();
        string? category = null;
        for (var slot = 0; slot < layout.Count; slot++)
        {
            var row = layout.Offset + slot * stride;
            var fields = row + stride - GapBytes;
            var value = ThpsPsxLevelCatalog.Word(image, fields);
            var id = unchecked((short)value);
            var points = (short)(value >> 16);
            var name = ThpsPsxLevelCatalog.Text(image, fields + WordBytes);
            if (name is null || points < 0)
            {
                return [];
            }
            if (id == CategoryId && layout.HasCategories &&
                ThpsPsxLevelCatalog.Word(image, row) == CategoryFlag && points == 0)
            {
                category = name;
                continue;
            }
            if (id < 0 || !ids.Add(id) || (layout.HasCategories && category is null))
            {
                return [];
            }
            gaps.Add(new ThpsPsxGap(slot, id, points, name, category));
        }
        return gaps;
    }

    private sealed record Layout(int Offset, int Count, bool HasCategories, int FirstId, int FirstPoints,
        string FirstName, string LastName);
}
