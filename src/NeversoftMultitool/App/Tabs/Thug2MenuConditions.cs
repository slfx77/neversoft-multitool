// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool;

/// <summary>The runtime state a THUG2 menu schematic is drawn for, tested against the authored branch conditions.</summary>
/// <remarks>A projection of the declarations: a condition it cannot decide is unknown, never guessed.</remarks>
/// <param name="Platform">The platform name: PC, PS2, Xbox or GameCube.</param>
/// <param name="Mode">The game mode script name, such as is_career.</param>
/// <param name="Network">Whether a network game runs.</param>
/// <param name="SplitScreen">Whether a split-screen game runs.</param>
/// <param name="Demo">Whether the build is a demo.</param>
internal readonly record struct Thug2MenuConditions(string Platform, string Mode, bool Network, bool SplitScreen, bool Demo)
{
    private const string ModePrefix = "gamemodeequals ";

    /// <summary>Tests one condition as the reader writes it: <c>if test</c>, or <c>if test / else</c> for the other branch.</summary>
    /// <param name="condition">The condition.</param>
    /// <returns>True or false when decided, otherwise null.</returns>
    internal bool? Test(string condition)
    {
        var parts = condition.ToLowerInvariant().Split(" / ", StringSplitOptions.None);
        if (parts.Length > 2 || (parts.Length == 2 && parts[1] != "else") || !parts[0].StartsWith("if ", StringComparison.Ordinal))
        {
            return null;
        }
        var test = parts[0][3..];
        var negative = test.StartsWith("not ", StringComparison.Ordinal);
        if (negative)
        {
            test = test[4..];
        }
        bool? result = test switch
        {
            "onxbox" or "isxbox" => Platform == "Xbox",
            "isps2" => Platform == "PS2",
            "isngc" => Platform == "GameCube",
            "innetgame" => Network,
            "insplitscreengame" => SplitScreen,
            "inmultiplayergame" => Network || SplitScreen,
            "(demo_build)" => Demo,
            _ when test.StartsWith(ModePrefix, StringComparison.Ordinal) => test[ModePrefix.Length..] == Mode,
            _ => null
        };
        return result ^ negative ^ (parts.Length == 2);
    }

    /// <summary>Whether a call shows: false when any condition fails, null when one is undecided and none fails.</summary>
    /// <param name="call">The menu or item call.</param>
    /// <returns>True when every condition holds.</returns>
    internal bool? Matches(Thug2MenuCall call)
    {
        bool? visible = true;
        foreach (var condition in call.Conditions)
        {
            // A false condition hides the row even when another is unknown.
            visible &= Test(condition);
        }
        return visible;
    }
}
