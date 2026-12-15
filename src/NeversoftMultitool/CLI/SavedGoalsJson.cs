// SPDX-License-Identifier: 0BSD

using System.Text.Json;
using NeversoftMultitool.Core.Formats.Saves;

namespace NeversoftMultitool.CLI;

/// <summary>Writes the goals of a saved game as JSON.</summary>
internal static class SavedGoalsJson
{
    /// <summary>Writes the goals as an array property, in stored order.</summary>
    /// <param name="writer">The writer, inside an object.</param>
    /// <param name="goals">The goals.</param>
    /// <param name="titles">The game's texts, or null.</param>
    internal static void Write(Utf8JsonWriter writer, IReadOnlyList<SavedGoal> goals, SavedGoalTitles? titles)
    {
        writer.WriteStartArray("goals");
        foreach (var goal in goals)
        {
            writer.WriteStartObject();
            QbStructJson.WriteKey(writer, "key", "name", goal.Key, titles?.Name(goal.Key));
            WriteText(writer, "title", titles?.Title(goal.Key));
            WriteText(writer, "level", titles?.Level(goal.Key));
            WriteNumber(writer, "levelNumber", goal.Level);
            if (goal.Mode is { } mode)
            {
                QbStructJson.WriteKey(writer, "modeKey", "mode", mode);
            }

            writer.WriteBoolean("locked", goal.IsLocked);
            writer.WriteBoolean("seen", goal.IsSeen);
            writer.WriteBoolean("beaten", goal.IsBeaten);
            WriteNumber(writer, "timesWon", goal.TimesWon);
            WriteNumber(writer, "record", goal.Record);
            if (goal.Record is not null)
            {
                WriteText(writer, "recordType", titles?.Record(goal.Key)?.ToString().ToLowerInvariant());
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteText(Utf8JsonWriter writer, string property, string? text)
    {
        if (text is not null)
        {
            writer.WriteString(property, text);
        }
    }

    private static void WriteNumber(Utf8JsonWriter writer, string property, int? number)
    {
        if (number is { } value)
        {
            writer.WriteNumber(property, value);
        }
    }
}
