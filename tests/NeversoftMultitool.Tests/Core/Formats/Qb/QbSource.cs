// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

/// <summary>Turns a few lines of script text into a script file, so a test can show the script it runs.</summary>
internal static class QbSource
{
    private static readonly Dictionary<string, QbTokenType> Words = new()
    {
        ["="] = QbTokenType.Equals, ["{"] = QbTokenType.StartStruct, ["}"] = QbTokenType.EndStruct,
        ["["] = QbTokenType.StartArray, ["]"] = QbTokenType.EndArray, ["("] = QbTokenType.OpenParenth,
        [")"] = QbTokenType.CloseParenth, ["+"] = QbTokenType.Add, ["|"] = QbTokenType.Or, ["&"] = QbTokenType.And,
        ["script"] = QbTokenType.KeywordScript, ["endscript"] = QbTokenType.KeywordEndScript, ["if"] = QbTokenType.KeywordIf,
        ["else"] = QbTokenType.KeywordElse, ["endif"] = QbTokenType.KeywordEndIf, ["begin"] = QbTokenType.KeywordBegin,
        ["repeat"] = QbTokenType.KeywordRepeat, ["break"] = QbTokenType.KeywordBreak, ["return"] = QbTokenType.KeywordReturn,
        ["switch"] = QbTokenType.KeywordSwitch, ["case"] = QbTokenType.KeywordCase, ["default"] = QbTokenType.KeywordDefault,
        ["endswitch"] = QbTokenType.KeywordEndSwitch, ["NOT"] = QbTokenType.KeywordNot, ["<...>"] = QbTokenType.KeywordAllArgs
    };

    /// <summary>Reads a script. Words stand apart, and a text holds no blanks.</summary>
    internal static Thps3ProQb Read(string text)
    {
        var tokens = new List<QbToken>();
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            tokens.AddRange(line.Split(' ', StringSplitOptions.RemoveEmptyEntries).SelectMany(Tokens));
            tokens.Add(new QbToken { Type = QbTokenType.EndOfLine });
        }

        return new Thps3ProQb(new QbFile { FileName = "test.qb", Tokens = tokens }, CancellationToken.None);
    }

    private static IEnumerable<QbToken> Tokens(string word)
    {
        if (Words.TryGetValue(word, out var type))
        {
            return [new QbToken { Type = type }];
        }

        if (word[0] == '<')
        {
            return [new QbToken { Type = QbTokenType.Arg }, Name(word[1..])];
        }

        if (word[0] == '"')
        {
            return [new QbToken { Type = QbTokenType.String, StringValue = word.Trim('"') }];
        }

        if (int.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
        {
            return [new QbToken { Type = QbTokenType.Integer, IntValue = integer }];
        }

        return float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? [new QbToken { Type = QbTokenType.Float, FloatValue = number }]
            : [Name(word)];
    }

    private static QbToken Name(string name) => new() { Type = QbTokenType.Name, NameChecksum = QbChecksum.HashLower(name) };
}
