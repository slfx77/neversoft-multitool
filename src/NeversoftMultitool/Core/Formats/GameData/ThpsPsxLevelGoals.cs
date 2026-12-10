// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>Reads the career goals of the fixed THPS2 and THPS3 parks from the US PlayStation executables.</summary>
/// <remarks>
///     <para>
///         Both games keep ten 0x18-byte goal records from +0x80 of each 0x174-byte park row
///         (<see cref="ThpsPsxLevelCatalog" />): a kind word, a parameter, a pointer to the parameter's name, an
///         amount, a pointer to the goal's text, and a word that is 0 in every shipped record.
///     </para>
///     <para>
///         The THPS2 goal screen (SLUS_010.66 0x80031E1C-0x800320F8) walks the current park's ten records, prints
///         each text at x 30 and, for a goal not yet done, sprintf's the amount through "$%d" (0x800D56C4) at x 482:
///         that word is the goal's cash. THPS3's goal screen (SLUS_014.19 from 0x80032D38) prints only the text, so
///         the amount is not offered there.
///     </para>
/// </remarks>
internal static class ThpsPsxLevelGoals
{
    internal const int GoalCount = 10;
    private const int RowStride = 0x174;
    private const int GoalOffset = 0x80;
    private const int GoalStride = 0x18;
    private const int ParameterOffset = 0x4;
    private const int NameOffset = 0x8;
    private const int CashOffset = 0xC;
    private const int TextOffset = 0x10;
    private const int SpareOffset = 0x14;

    /// <summary>Reads every fixed park's ten goal records, in menu order.</summary>
    /// <param name="executable">The whole PS-X EXE file.</param>
    /// <returns>
    ///     One list of ten goals per park, in the order of <see cref="ThpsPsxLevelCatalog.Read" />; none when the
    ///     executable is not THPS2 or THPS3 or any record breaks the shape.
    /// </returns>
    internal static IReadOnlyList<IReadOnlyList<ThpsPsxLevelGoal>> Read(ReadOnlySpan<byte> executable)
    {
        if (ThpsPsxLevelCatalog.Rows(executable) is not { Stride: RowStride } rows)
        {
            return [];
        }

        var image = ThpsPsxLevelCatalog.Image(executable);
        var cash = rows.ExecutableName == ThpsPsxLevelCatalog.Thps2ExecutableName;
        var parks = new IReadOnlyList<ThpsPsxLevelGoal>[rows.Count];
        for (var park = 0; park < parks.Length; park++)
        {
            var goals = new ThpsPsxLevelGoal[GoalCount];
            for (var index = 0; index < goals.Length; index++)
            {
                var record = rows.Table + park * RowStride + GoalOffset + index * GoalStride;
                if (ReadGoal(image, record, index, cash) is not { } goal)
                {
                    return [];
                }

                goals[index] = goal;
            }

            parks[park] = goals;
        }

        return parks;
    }

    /// <summary>Reads one goal record; rejects it when a pointer leaves the image or the spare word is used.</summary>
    /// <param name="image">The trimmed executable.</param>
    /// <param name="record">The record's file offset.</param>
    /// <param name="index">The record's position in its row.</param>
    /// <param name="cash">Whether this game's goal screen prints the amount.</param>
    /// <returns>The goal, or null.</returns>
    private static ThpsPsxLevelGoal? ReadGoal(ReadOnlySpan<byte> image, int record, int index, bool cash)
    {
        var text = ThpsPsxLevelCatalog.Text(image, record + TextOffset, allowEmpty: true);
        var name = ThpsPsxLevelCatalog.Word(image, record + NameOffset) == 0
            ? null
            : ThpsPsxLevelCatalog.Text(image, record + NameOffset);
        var amount = ThpsPsxLevelCatalog.Word(image, record + CashOffset);
        if (text is null || ThpsPsxLevelCatalog.Word(image, record + SpareOffset) != 0 ||
            (name is null && ThpsPsxLevelCatalog.Word(image, record + NameOffset) != 0) || amount > int.MaxValue)
        {
            return null;
        }

        return new ThpsPsxLevelGoal(index, text, ThpsPsxLevelCatalog.Word(image, record),
            ThpsPsxLevelCatalog.Word(image, record + ParameterOffset), name, cash ? (int)amount : null);
    }
}
