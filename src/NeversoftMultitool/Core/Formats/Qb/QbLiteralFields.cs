// SPDX-License-Identifier: 0BSD

using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>The fields that stand directly in a struct written in a script, also inside a function, without running it.</summary>
/// <remarks>A field's value is its first word, so a text, a number or a name is complete and anything longer is only marked.</remarks>
internal sealed class QbLiteralFields
{
    private readonly Dictionary<uint, QbToken> _values = [];
    private readonly HashSet<uint> _flags = [];

    private QbLiteralFields()
    {
    }

    /// <summary>Reads a struct.</summary>
    /// <param name="tokens">The script.</param>
    /// <param name="start">Where the struct's opening bracket stands.</param>
    /// <returns>The fields, or null when no struct starts there or it has no end.</returns>
    internal static QbLiteralFields? TryRead(IReadOnlyList<QbToken> tokens, int start)
    {
        if (start >= tokens.Count || tokens[start].Type != QbTokenType.StartStruct)
        {
            return null;
        }

        var fields = new QbLiteralFields();
        for (var i = start + 1; i < tokens.Count;)
        {
            switch (tokens[i].Type)
            {
                case QbTokenType.EndStruct:
                    return fields;
                case QbTokenType.Name when Next(tokens, i) is var equals && At(tokens, equals) == QbTokenType.Equals:
                    var value = Next(tokens, equals);
                    if (value >= tokens.Count)
                    {
                        return null;
                    }

                    fields._values.TryAdd(tokens[i].NameChecksum, tokens[value]);
                    i = After(tokens, value);
                    break;
                case QbTokenType.Name:
                    fields._flags.Add(tokens[i].NameChecksum);
                    i++;
                    break;
                default:
                    i = After(tokens, i);
                    break;
            }
        }

        return null;
    }

    /// <summary>The first place from an index on that is not a line break.</summary>
    internal static int Next(IReadOnlyList<QbToken> tokens, int index)
    {
        do
        {
            index++;
        }
        while (At(tokens, index) is QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber);

        return index;
    }

    internal string? Text(string name) =>
        Find(name) is { Type: QbTokenType.String or QbTokenType.LocalString } token ? token.StringValue : null;

    internal uint? Name(string name) => Find(name) is { Type: QbTokenType.Name } token ? token.NameChecksum : null;

    internal int? Integer(string name) => Find(name) is { Type: QbTokenType.Integer } token ? token.IntValue : null;

    internal bool Flag(string name) => _flags.Contains(QbChecksum.HashLower(name));

    private QbToken? Find(string name) => _values.GetValueOrDefault(QbChecksum.HashLower(name));

    private static QbTokenType? At(IReadOnlyList<QbToken> tokens, int index) => index < tokens.Count ? tokens[index].Type : null;

    // Steps over one word, or over everything between two brackets.
    private static int After(IReadOnlyList<QbToken> tokens, int index)
    {
        var depth = 0;
        for (; index < tokens.Count; index++)
        {
            switch (tokens[index].Type)
            {
                case QbTokenType.StartStruct or QbTokenType.StartArray or QbTokenType.OpenParenth or QbTokenType.KeywordScript:
                    depth++;
                    break;
                case QbTokenType.EndStruct or QbTokenType.EndArray or QbTokenType.CloseParenth or QbTokenType.KeywordEndScript:
                    depth--;
                    break;
            }

            if (depth <= 0)
            {
                return index + 1;
            }
        }

        return index;
    }
}
