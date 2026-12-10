// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>Reads the English GameText arrays in the four retail US Tony Hawk PlayStation executables.</summary>
internal static class ThpsPsxGameText
{
    private const int PointerSize = 4;
    private const int MaximumTextLength = 192;

    private static readonly Layout[] Layouts =
    [
        new(0x9655C, 157, 1, "Tape Challenges", "A", 0x10005),   // SLUS_008.60
        new(0xB0984, 478, 158, "Memory Card in Memory Card slot 1 is unformatted.", "E", 0), // SLUS_010.66
        new(0xB0E7C, 511, 162, "Unsaved Park", "E", 0),         // SLUS_014.19
        new(0xB3338, 517, 155, "Unsaved Park", "New Special Slot Unlocked", 0) // SLUS_014.85
    ];

    /// <summary>Returns the text in original slot order, including shared and empty strings.</summary>
    internal static IReadOnlyList<string> Read(ReadOnlySpan<byte> executable)
    {
        var image = ThpsPsxLevelCatalog.Image(executable);
        foreach (var layout in Layouts)
        {
            var end = layout.Offset + layout.Count * PointerSize;
            var endGame = layout.Offset + layout.EndGameIndex * PointerSize;
            if (image.Length < end + PointerSize ||
                ThpsPsxLevelCatalog.Word(image, layout.Offset - PointerSize) != 0 ||
                ThpsPsxLevelCatalog.Word(image, end) != layout.FollowingWord ||
                ThpsPsxLevelCatalog.Text(image, layout.Offset) != layout.First ||
                ThpsPsxLevelCatalog.Text(image, end - PointerSize) != layout.Last ||
                ThpsPsxLevelCatalog.Text(image, endGame) != "End Game" ||
                ThpsPsxLevelCatalog.Text(image, endGame + PointerSize) != "End Run" ||
                ThpsPsxLevelCatalog.Text(image, endGame + 4 * PointerSize) != "Save Career?")
            {
                continue;
            }

            var rows = new string[layout.Count];
            for (var index = 0; index < rows.Length; index++)
            {
                var offset = layout.Offset + index * PointerSize;
                if (ThpsPsxLevelCatalog.Text(image, offset, allowEmpty: true, maximumLength: MaximumTextLength) is not { } text)
                {
                    return [];
                }
                rows[index] = text;
            }
            return rows;
        }
        return [];
    }

    private sealed record Layout(int Offset, int Count, int EndGameIndex, string First, string Last, uint FollowingWord);
}
