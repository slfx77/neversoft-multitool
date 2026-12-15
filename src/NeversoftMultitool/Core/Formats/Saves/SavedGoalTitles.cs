// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Saves;

/// <summary>The texts a game shows for its goals and levels, read from its scripts.</summary>
/// <remarks>
///     A level's goals are added in its <c>_scripts</c> file by calls such as <c>AddGoal_Gaps { version = 2 ... }</c>. The
///     function called holds the type, and the game joins the level, the mode, the type and the number to the name a save
///     uses. THUG source, Sk/Modules/Skate/GoalManager.cpp, <c>GoalManager_CreateGoalName</c>.
/// </remarks>
internal sealed class SavedGoalTitles
{
    private const string LevelScript = "_scripts";
    private const string GoalMark = "_goal_";
    private const string ClassicMark = "_classic";

    private static readonly uint TypeField = QbChecksum.HashLower("goal_type");
    private static readonly uint RecordField = QbChecksum.HashLower("record_type");
    private static readonly uint Time = QbChecksum.HashLower("time");
    private static readonly uint Score = QbChecksum.HashLower("score");

    private readonly Dictionary<uint, Goal> _goals = [];
    private readonly Dictionary<string, string> _levels = new(StringComparer.OrdinalIgnoreCase);

    private SavedGoalTitles()
    {
    }

    /// <summary>A goal the scripts add.</summary>
    /// <param name="Name">The name a save uses.</param>
    /// <param name="Title">The text in the goal list, or null when the scripts give none or two different ones.</param>
    /// <param name="Record">What the goal's record counts.</param>
    private sealed record Goal(string Name, string? Title, SavedGoalRecord? Record);

    /// <summary>A function that adds goals.</summary>
    /// <param name="Type">The part of the goals' names it gives.</param>
    /// <param name="Names">The names in it. In most games one of them is the struct its goals share.</param>
    /// <param name="RecordType">The type of record the function gives itself, as American Wasteland's do, or null.</param>
    private sealed record Adder(string Type, IReadOnlyList<uint> Names, uint? RecordType);

    /// <summary>What the scripts define outside functions.</summary>
    private sealed class Globals
    {
        internal Dictionary<uint, string> Texts { get; } = [];

        internal Dictionary<uint, QbLiteralFields> Structs { get; } = [];
    }

    /// <summary>How many goals the scripts add.</summary>
    internal int Count => _goals.Count;

    /// <summary>Reads the scripts under a game's folder.</summary>
    /// <param name="folder">The folder of one build of the game.</param>
    /// <param name="token">Cancels the reading.</param>
    internal static SavedGoalTitles Read(string folder, CancellationToken token)
    {
        var scripts = new List<QbFile>();
        foreach (var path in QbScriptFiles.Find(folder, IsAsked))
        {
            token.ThrowIfCancellationRequested();
            scripts.Add(QbFile.Parse(path));
        }

        return Read(scripts);
    }

    /// <summary>Reads scripts that are already loaded. A level's script is told by its file name.</summary>
    internal static SavedGoalTitles Read(IReadOnlyList<QbFile> scripts)
    {
        var titles = new SavedGoalTitles();
        var adders = new Dictionary<uint, Adder>();
        var globals = new Globals();
        foreach (var script in scripts)
        {
            foreach (var item in script.Items)
            {
                if (item.Kind == QbItemKind.Script)
                {
                    if (ReadAdder(script.Tokens, item) is { } adder)
                    {
                        adders.TryAdd(item.NameChecksum, adder);
                    }
                }
                else
                {
                    titles.AddGlobal(script.Tokens, item, globals);
                }
            }
        }

        foreach (var script in scripts)
        {
            if (QbScriptFiles.Name(script.FileName) is { } name && name.EndsWith(LevelScript, StringComparison.Ordinal))
            {
                titles.AddGoals(script.Tokens, name[..^LevelScript.Length], adders, globals);
            }
        }

        return titles;
    }

    /// <summary>The text the game's goal list shows, or null.</summary>
    internal string? Title(uint goal) => _goals.GetValueOrDefault(goal)?.Title;

    /// <summary>What the goal's record counts, or null when it is not known or the goal has none.</summary>
    internal SavedGoalRecord? Record(uint goal) => _goals.GetValueOrDefault(goal)?.Record;

    /// <summary>The goal's name, from the scripts or from the known names, or null.</summary>
    internal string? Name(uint goal) => _goals.GetValueOrDefault(goal)?.Name ?? QbChecksum.TryResolve(goal);

    /// <summary>The name the game shows for the level a goal belongs to, or null.</summary>
    internal string? Level(uint goal)
    {
        var name = Name(goal);
        var end = name?.IndexOf(GoalMark, StringComparison.OrdinalIgnoreCase) ?? -1;
        if (end < 0)
        {
            return null;
        }

        var level = name![..end];
        return _levels.GetValueOrDefault(level.EndsWith(ClassicMark, StringComparison.OrdinalIgnoreCase)
            ? level[..^ClassicMark.Length] : level);
    }

    private static bool IsAsked(string name) => name.Contains("goal", StringComparison.Ordinal)
        || name.EndsWith(LevelScript, StringComparison.Ordinal) || name is "levels" or "level_strings";

    private static Adder? ReadAdder(List<QbToken> tokens, QbItem item)
    {
        string? type = null;
        uint? record = null;
        var names = new List<uint>();
        for (var i = item.StartTokenIndex + 1; i + 2 < item.EndTokenIndex; i++)
        {
            if (tokens[i].Type != QbTokenType.Name)
            {
                continue;
            }

            names.Add(tokens[i].NameChecksum);
            if (tokens[i + 1].Type != QbTokenType.Equals)
            {
                continue;
            }

            if (type is null && tokens[i].NameChecksum == TypeField)
            {
                // The type is written with a place for the number, which the game fills in.
                type = Text(tokens[i + 2])?.Replace("%v", "", StringComparison.Ordinal);
            }
            else if (record is null && tokens[i].NameChecksum == RecordField && tokens[i + 2].Type == QbTokenType.Name)
            {
                record = tokens[i + 2].NameChecksum;
            }
        }

        return type is null ? null : new Adder(type, names, record);
    }

    private void AddGlobal(List<QbToken> tokens, QbItem item, Globals globals)
    {
        var value = QbLiteralFields.Next(tokens, QbLiteralFields.Next(tokens, item.StartTokenIndex));
        if (value >= tokens.Count)
        {
            return;
        }

        if (Text(tokens[value]) is { } text)
        {
            globals.Texts.TryAdd(item.NameChecksum, text);
        }
        else if (QbLiteralFields.TryRead(tokens, value) is { } fields)
        {
            globals.Structs.TryAdd(item.NameChecksum, fields);
            if (fields.Name("structure_name") == item.NameChecksum && fields.Text("level") is { } level
                && fields.Text("name") is { } name)
            {
                _levels.TryAdd(level, name);
            }
        }
    }

    private void AddGoals(List<QbToken> tokens, string level, Dictionary<uint, Adder> adders, Globals globals)
    {
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Type != QbTokenType.Name || !adders.TryGetValue(tokens[i].NameChecksum, out var adder)
                || QbLiteralFields.TryRead(tokens, i + 1) is not { } goal)
            {
                continue;
            }

            var mode = goal.Flag("classic_mode_goal") ? ClassicMark : "";
            var number = goal.Integer("version")?.ToString(CultureInfo.InvariantCulture);
            var name = (level + mode + GoalMark + adder.Type + number).ToLowerInvariant();
            var title = Shown("view_goals_text") ?? Shown("goal_text");
            var record = RecordOf(goal, adder, globals);
            var key = QbChecksum.HashLower(name);
            if (_goals.TryGetValue(key, out var other))
            {
                // Two builds' scripts can add the same goal. Only what they agree on is told.
                title = other.Title == title ? title : null;
                record = other.Record == record ? record : null;
            }

            _goals[key] = new Goal(name, title, record);

            string? Shown(string field) =>
                goal.Text(field) ?? (goal.Name(field) is { } text ? globals.Texts.GetValueOrDefault(text) : null);
        }
    }

    // The goal's own fields stand before the ones all goals of the type share. A place is shown before any type of record.
    private static SavedGoalRecord? RecordOf(QbLiteralFields goal, Adder adder, Globals globals)
    {
        QbLiteralFields[] sources = [goal, .. adder.Names.Select(globals.Structs.GetValueOrDefault).OfType<QbLiteralFields>()];
        if (Array.Exists(sources, source => source.Flag("competition")))
        {
            return SavedGoalRecord.Place;
        }

        var type = sources.Select(source => source.Name("record_type")).FirstOrDefault(name => name is not null) ?? adder.RecordType;
        if (type == Time)
        {
            return SavedGoalRecord.Time;
        }

        return type == Score ? SavedGoalRecord.Score : null;
    }

    private static string? Text(QbToken token) =>
        token.Type is QbTokenType.String or QbTokenType.LocalString ? token.StringValue : null;
}
