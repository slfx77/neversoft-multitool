// SPDX-License-Identifier: 0BSD

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

/// <summary>Turns a few lines of script text into a script file, so a test can show the script it runs.</summary>
internal static class QbSource
{
    private static readonly Dictionary<string, QbTokenType> Words = new()
    {
        ["="] = QbTokenType.Equals,
        ["{"] = QbTokenType.StartStruct,
        ["}"] = QbTokenType.EndStruct,
        ["["] = QbTokenType.StartArray,
        ["]"] = QbTokenType.EndArray,
        ["("] = QbTokenType.OpenParenth,
        [")"] = QbTokenType.CloseParenth,
        ["+"] = QbTokenType.Add,
        ["|"] = QbTokenType.Or,
        ["&"] = QbTokenType.And,
        ["script"] = QbTokenType.KeywordScript,
        ["endscript"] = QbTokenType.KeywordEndScript,
        ["if"] = QbTokenType.KeywordIf,
        ["else"] = QbTokenType.KeywordElse,
        ["endif"] = QbTokenType.KeywordEndIf,
        ["begin"] = QbTokenType.KeywordBegin,
        ["repeat"] = QbTokenType.KeywordRepeat,
        ["break"] = QbTokenType.KeywordBreak,
        ["return"] = QbTokenType.KeywordReturn,
        ["switch"] = QbTokenType.KeywordSwitch,
        ["case"] = QbTokenType.KeywordCase,
        ["default"] = QbTokenType.KeywordDefault,
        ["endswitch"] = QbTokenType.KeywordEndSwitch,
        ["NOT"] = QbTokenType.KeywordNot,
        ["<...>"] = QbTokenType.KeywordAllArgs
    };

    /// <summary>Reads a script. Words stand apart.</summary>
    internal static Thps3ProQb Read(string text) =>
        new(new QbFile { FileName = "test.qb", Tokens = Tokenize(text) }, CancellationToken.None);

    /// <summary>The script as a game's file holds it.</summary>
    internal static byte[] Bytes(string text)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        foreach (var token in Tokenize(text))
        {
            writer.Write((byte)token.Type);
            switch (token.Type)
            {
                case QbTokenType.Name:
                    writer.Write(token.NameChecksum);
                    break;
                case QbTokenType.Integer:
                    writer.Write(token.IntValue);
                    break;
                case QbTokenType.Float:
                    writer.Write(token.FloatValue);
                    break;
                case QbTokenType.Vector:
                    writer.Write(token.FloatX);
                    writer.Write(token.FloatY);
                    writer.Write(token.FloatZ);
                    break;
                case QbTokenType.String:
                    writer.Write(token.StringValue!.Length + 1);
                    writer.Write(Encoding.ASCII.GetBytes(token.StringValue + "\0"));
                    break;
            }
        }

        writer.Write((byte)QbTokenType.EndOfFile);
        writer.Flush();
        return stream.ToArray();
    }

    private static List<QbToken> Tokenize(string text)
    {
        var tokens = new List<QbToken>();
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            tokens.AddRange(Regex.Matches(line, "\"[^\"]*\"|\\S+", RegexOptions.None, TimeSpan.FromSeconds(1))
                .SelectMany(word => Tokens(word.Value)));
            tokens.Add(new QbToken { Type = QbTokenType.EndOfLine });
        }

        return tokens;
    }

    private static IEnumerable<QbToken> Tokens(string word)
    {
        if (Words.TryGetValue(word, out var type))
        {
            return [new QbToken { Type = type }];
        }

        if (word[0] == '<')
        {
            return [new QbToken { Type = QbTokenType.Arg }, Name(word[1..].TrimEnd('>'))];
        }

        if (word[0] == '"')
        {
            return [new QbToken { Type = QbTokenType.String, StringValue = word.Trim('"') }];
        }

        // A vector is one word: (1,0,2.5).
        if (word[0] == '(' && word[1..^1].Split(',') is [var x, var y, var z])
        {
            return
            [
                new QbToken
                {
                    Type = QbTokenType.Vector,
                    FloatX = float.Parse(x, CultureInfo.InvariantCulture),
                    FloatY = float.Parse(y, CultureInfo.InvariantCulture),
                    FloatZ = float.Parse(z, CultureInfo.InvariantCulture)
                }
            ];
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
