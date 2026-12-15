// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Saves;

/// <summary>What the record of a goal counts.</summary>
internal enum SavedGoalRecord
{
    /// <summary>The best time in milliseconds.</summary>
    Time,

    /// <summary>The best score.</summary>
    Score,

    /// <summary>The best place in a competition.</summary>
    Place
}

/// <summary>How far a player came with one goal of the game.</summary>
/// <param name="Key">The goal's name as a checksum.</param>
/// <param name="Level">The number of the level it belongs to, or null.</param>
/// <param name="Mode">The name of the game mode it belongs to, or null in a game that has one mode.</param>
/// <param name="IsLocked">Whether the player cannot start it yet.</param>
/// <param name="IsSeen">Whether the player has met it.</param>
/// <param name="IsBeaten">Whether the player has beaten it.</param>
/// <param name="TimesWon">How often the player won it, or null.</param>
/// <param name="Record">The best result, which is a time, a score or a place by the kind of goal, or null when there is none yet.</param>
internal sealed record SavedGoal(uint Key, int? Level, uint? Mode, bool IsLocked, bool IsSeen, bool IsBeaten, int? TimesWon,
    int? Record)
{
    private const string ListField = "goalmanagerparams";

    /// <summary>Reads the goals a save of the whole game holds.</summary>
    /// <param name="data">The save's data.</param>
    /// <returns>The goals in stored order. Empty for another kind of save.</returns>
    internal static IReadOnlyList<SavedGoal> Read(IReadOnlyList<QbStructBuffer.Component> data)
    {
        // Pro Skater 4 keeps the list beside the story, the later games in it.
        var list = data.Value<List<QbStructBuffer.Component>>(ListField)
                   ?? data.Value<List<QbStructBuffer.Component>>("story")?.Value<List<QbStructBuffer.Component>>(ListField);
        var goals = new List<SavedGoal>();
        foreach (var entry in list ?? [])
        {
            // The list also holds the player's own profile, which has none of a goal's fields.
            if (entry.Value is List<QbStructBuffer.Component> goal && goal.Integer("hasbeaten") is { } beaten)
            {
                // A goal nobody has won holds zero or, when it is timed, the largest number.
                var record = goal.Integer("win_record");
                goals.Add(new SavedGoal(entry.NameChecksum, goal.Integer("levelnum") ?? goal.Integer("level"),
                    goal.FirstOrDefault(field => field is { NameChecksum: 0, Value: uint })?.Value as uint?,
                    goal.Integer("islocked") == 1, goal.Integer("hasseen") == 1, beaten == 1, goal.Integer("timeswon"),
                    record is 0 or int.MaxValue ? null : record));
            }
        }

        return goals;
    }
}
