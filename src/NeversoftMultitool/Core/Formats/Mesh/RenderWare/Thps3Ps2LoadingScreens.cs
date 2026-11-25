// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using T = NeversoftMultitool.Core.Formats.Qb.QbTokenType;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Joins the stock single-player loading-screen call to its literal, non-career artwork.</summary>
internal static class Thps3Ps2LoadingScreens
{
    private static readonly uint Proper = Key.HashLower("DisplayProperLoadingScreen");
    private static readonly uint LevelScreens = Key.HashLower("LevelLoadingScreens");
    private static readonly uint GotParam = Key.HashLower("GotParam");
    private static readonly uint Career = Key.HashLower("IsCareerMode");
    private static readonly uint Display = Key.HashLower("DisplayLoadingScreen");

    internal static Dictionary<uint, string> Read(QbFile qb, IReadOnlyDictionary<uint, (int Start, int End)> scripts)
    {
        var pictures = new Dictionary<uint, string>();
        if (!scripts.TryGetValue(Proper, out var wrapper) || !scripts.TryGetValue(LevelScreens, out var screens))
        {
            return pictures;
        }
        var dispatch = Lines(qb, wrapper);
        var last = dispatch.FindLastIndex(line => line is not [{ Type: T.KeywordEndIf }]);
        if (last < 1 || dispatch[last - 1] is not [{ Type: T.KeywordElse }] ||
            dispatch[last] is not [var call, { Type: T.KeywordAllArgs }] || !IsName(call, LevelScreens))
        {
            return pictures;
        }

        var lines = Lines(qb, screens);
        var seen = new HashSet<uint>();
        for (var i = 0; i < lines.Count;)
        {
            var first = i++;
            var depth = 1;
            while (i < lines.Count && depth > 0)
            {
                var type = lines[i++][0].Type;
                if (type == T.KeywordIf)
                {
                    depth++;
                }
                if (type == T.KeywordEndIf)
                {
                    depth--;
                }
            }
            if (depth != 0 || lines[first] is not [{ Type: T.KeywordIf }, var got, { Type: T.Name } argument] || !IsName(got, GotParam))
            {
                return [];
            }
            var picture = (i - first) switch
            {
                3 => Image(lines[first + 1]),
                7 when lines[first + 1] is [{ Type: T.KeywordIf }, var condition] && IsName(condition, Career) &&
                       Image(lines[first + 2]) is not null && lines[first + 3] is [{ Type: T.KeywordElse }] &&
                       lines[first + 5] is [{ Type: T.KeywordEndIf }] => Image(lines[first + 4]),
                _ => null
            };
            if (!seen.Add(argument.NameChecksum))
            {
                pictures.Remove(argument.NameChecksum);
            }
            else if (picture != null)
            {
                pictures.Add(argument.NameChecksum, picture);
            }
        }
        return pictures;
    }

    internal static string? ForLoad(QbFile qb, (int Start, int End) script, IReadOnlyDictionary<uint, string> pictures)
    {
        if (pictures.Count == 0)
        {
            return null;
        }
        uint? argument = null;
        var depth = 0;
        foreach (var line in Lines(qb, script))
        {
            if (IsName(line[0], Proper))
            {
                if (depth != 0 || argument.HasValue || line is not [_, { Type: T.Name } value])
                {
                    return null;
                }
                argument = value.NameChecksum;
            }
            if (line[0].Type == T.KeywordIf)
            {
                depth++;
            }
            if (line[0].Type == T.KeywordEndIf)
            {
                depth--;
            }
        }
        return argument is { } key && pictures.TryGetValue(key, out var path) ? path : null;
    }

    private static string? Image(QbToken[] line)
    {
        if (line is not [var display, { Type: T.String, StringValue: { } text }] || !IsName(display, Display))
        {
            return null;
        }
        var path = text.Replace('\\', '/');
        return path.Split('/') is [var directory, var name] && directory.Equals("images", StringComparison.OrdinalIgnoreCase)
            && name.Length > 4 && name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            && name.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-') ? path : null;
    }

    private static bool IsName(QbToken value, uint key) => value.Type == T.Name && value.NameChecksum == key;

    private static List<QbToken[]> Lines(QbFile qb, (int Start, int End) script)
    {
        var lines = new List<QbToken[]>();
        var start = script.Start;
        for (var index = start; index <= script.End; index++)
        {
            if (index != script.End && qb.Tokens[index].Type is not (T.EndOfLine or T.EndOfLineNumber))
            {
                continue;
            }
            if (index > start)
            {
                lines.Add(qb.Tokens.GetRange(start, index - start).ToArray());
            }
            start = index + 1;
        }
        return lines;
    }
}
