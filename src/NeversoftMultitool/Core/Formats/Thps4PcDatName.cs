// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats;

/// <summary>
///     How THPS4 on Windows names its files. The kind is a part of the name, so <c>x.ska</c> is
///     <c>xska.dat</c>; a name longer than 30 characters was cut while it was still <c>x.ska.dat</c>,
///     which leaves <c>xska.da</c>, <c>xska.d</c>, <c>x.ska</c>, <c>x.sk</c> or <c>x.s</c>.
/// </summary>
internal static class Thps4PcDatName
{
    /// <summary>The longest file name the game writes.</summary>
    internal const int LongestName = 30;

    /// <summary>Every kind the Windows game spells this way.</summary>
    internal static readonly string[] Kinds = ["ska", "skin", "mdl", "scn", "tex", "img", "col", "cas"];

    /// <summary>The name the game gives the file <paramref name="stem" />.<paramref name="kind" />.</summary>
    /// <param name="stem">The name without folder or kind.</param>
    /// <param name="kind">The kind without its dot, such as <c>ska</c>.</param>
    internal static string Spell(string stem, string kind)
    {
        var name = stem + "." + kind + ".dat";
        if (name.Length > LongestName)
        {
            name = name[..LongestName].TrimEnd('.');
        }

        // The dot before the kind goes only when something of ".dat" is left after it.
        return name.Length > stem.Length + 1 + kind.Length ? name.Remove(stem.Length, 1) : name;
    }

    /// <summary>The name the game gives a file path such as <c>models/x/x.skin</c>, folders kept.</summary>
    /// <param name="stemPath">The path without its kind, folders separated by either slash.</param>
    /// <param name="kind">The kind without its dot.</param>
    internal static string SpellPath(string stemPath, string kind)
    {
        var folder = stemPath.AsSpan().LastIndexOfAny('/', '\\') + 1;
        return stemPath[..folder] + Spell(stemPath[folder..], kind);
    }

    /// <summary>
    ///     The stem when <paramref name="fileName" /> is the game's name for a file of <paramref name="kind" />,
    ///     whole or cut, else null. A cut that left no letter of the kind says nothing about it.
    /// </summary>
    internal static string? StemOf(string fileName, string kind)
    {
        var name = Path.GetFileName(fileName);
        var whole = kind + ".dat";
        if (name.Length > whole.Length && name.EndsWith(whole, StringComparison.OrdinalIgnoreCase))
        {
            // name.kind.dat is a different family (the next-gen dictionaries), not this spelling.
            return name[^(whole.Length + 1)] == '.' ? null : name[..^whole.Length];
        }

        if (name.Length is not (LongestName - 1 or LongestName))
        {
            return null;
        }

        for (var length = 1; length < name.Length; length++)
        {
            var stem = name[..length];
            if (stem.Length + whole.Length + 1 > LongestName && Spell(stem, kind).Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return stem;
            }
        }

        return null;
    }

    /// <summary>Whether the name is the game's name for a file of <paramref name="kind" />, whole or cut.</summary>
    internal static bool Names(string fileName, string kind) => StemOf(fileName, kind) is not null;

    /// <summary>
    ///     Whether the name is the game's name for a file of <paramref name="kind" /> and of no other kind.
    ///     A cut such as <c>x.s</c> could be an animation, a skin or a level scene.
    /// </summary>
    internal static bool NamesOnly(string fileName, string kind)
    {
        if (!Names(fileName, kind))
        {
            return false;
        }

        foreach (var other in Kinds)
        {
            if (other != kind && Names(fileName, other))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    ///     The name of the file of <paramref name="kind" /> that shares <paramref name="stem" />, as an ending to
    ///     put after the stem: <c>tex.dat</c> for a short stem, <c>tex.da</c> for one the game cut.
    /// </summary>
    internal static string EndingFor(string stem, string kind)
    {
        var name = Spell(stem, kind);
        return name.Length > stem.Length && name.StartsWith(stem, StringComparison.Ordinal) ? name[stem.Length..] : kind + ".dat";
    }
}
