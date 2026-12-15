// SPDX-License-Identifier: 0BSD

using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Reads one line of a running script: its condition, its assignment, or its call.</summary>
/// <param name="runner">Runs the calls in it.</param>
/// <param name="script">The script the line belongs to.</param>
/// <param name="tokens">The line.</param>
/// <param name="locals">The parameters of the running script.</param>
internal sealed class QbScriptLine(QbScriptRunner runner, QbScriptBody script, ReadOnlyMemory<QbToken> tokens,
    QbScriptParameters locals)
{
    private int _at;

    internal QbTokenType First => tokens.Span[0].Type;

    private bool AtEnd => _at >= tokens.Length;

    private QbToken Current => tokens.Span[_at];

    /// <summary>Performs a line that is an assignment or a call.</summary>
    internal void Perform()
    {
        if (First == QbTokenType.Arg)
        {
            _at = 1;
            var name = Take(QbTokenType.Name).NameChecksum;
            Take(QbTokenType.Equals);
            if (Expression() is { } value)
            {
                locals.Set(name, value);
            }
        }
        else
        {
            var name = Take(QbTokenType.Name).NameChecksum;
            runner.Call(name, Arguments(), locals, script);
        }

        End();
    }

    /// <summary>The answer of the condition after the first word.</summary>
    internal bool Condition()
    {
        _at = 1;
        var answer = Truth(Expression());
        End();
        return answer;
    }

    /// <summary>The value after the first word.</summary>
    internal object? Value()
    {
        _at = 1;
        var value = Operand(allowCall: false);
        End();
        return value;
    }

    /// <summary>The number after the first word.</summary>
    internal int Count() => Value() as int? ?? throw Bad("A loop has no fixed number of turns.");

    /// <summary>The parameters that follow, up to the end of the line or the closing bracket.</summary>
    internal QbScriptParameters Arguments()
    {
        var arguments = new QbScriptParameters();
        while (!AtEnd && Current.Type is not (QbTokenType.CloseParenth or QbTokenType.EndStruct
                   or QbTokenType.Or or QbTokenType.And or QbTokenType.KeywordOr or QbTokenType.KeywordAnd))
        {
            Argument(arguments);
        }

        return arguments;
    }

    private void Argument(QbScriptParameters arguments)
    {
        switch (Current.Type)
        {
            case QbTokenType.KeywordAllArgs:
                _at++;
                arguments.Append(locals);
                break;
            case QbTokenType.StartStruct:
                // Brackets around a call's parameters only group them.
                _at++;
                arguments.Append(Arguments());
                Take(QbTokenType.EndStruct);
                break;
            case QbTokenType.Name when _at + 1 < tokens.Length && tokens.Span[_at + 1].Type == QbTokenType.Equals:
                var name = Current.NameChecksum;
                _at += 2;
                // A parameter that gets its value from one the caller does not have is left out.
                if (Operand(allowCall: false) is { } value)
                {
                    arguments.Set(name, value);
                }

                break;
            default:
                switch (Operand(allowCall: false))
                {
                    case uint flag:
                        arguments.Flag(flag);
                        break;
                    case string text:
                        arguments.AddText(text);
                        break;
                    case null:
                        break;
                    default:
                        throw Bad("A call has a number without a name.");
                }

                break;
        }
    }

    private object? Expression()
    {
        var value = Operand(allowCall: true);
        while (!AtEnd && Current.Type != QbTokenType.CloseParenth)
        {
            var operation = Current.Type;
            _at++;
            var other = Operand(allowCall: true);
            value = operation switch
            {
                QbTokenType.Equals => Equals(value, other) || (Number(value) is { } left && left == Number(other)),
                QbTokenType.Or or QbTokenType.KeywordOr => Truth(value) | Truth(other),
                QbTokenType.And or QbTokenType.KeywordAnd => Truth(value) & Truth(other),
                QbTokenType.LessThan => Number(value) < Number(other),
                QbTokenType.LessThanEqual => Number(value) <= Number(other),
                QbTokenType.GreaterThan => Number(value) > Number(other),
                QbTokenType.GreaterThanEqual => Number(value) >= Number(other),
                QbTokenType.Add when value is int a && other is int b => a + b,
                QbTokenType.Minus when value is int a && other is int b => a - b,
                _ => throw Bad($"The operation '{operation}' is not known.")
            };
        }

        return value;
    }

    private object? Operand(bool allowCall)
    {
        var token = Current;
        _at++;
        switch (token.Type)
        {
            case QbTokenType.KeywordNot:
                return !Truth(Operand(allowCall));
            case QbTokenType.OpenParenth:
                var value = Expression();
                Take(QbTokenType.CloseParenth);
                return value;
            case QbTokenType.Arg:
                return locals.Value(Take(QbTokenType.Name).NameChecksum);
            case QbTokenType.Name when allowCall && runner.Knows(token.NameChecksum):
                return runner.Call(token.NameChecksum, Arguments(), locals, script);
            case QbTokenType.Name:
                return token.NameChecksum;
            case QbTokenType.Integer:
                return token.IntValue;
            case QbTokenType.Float:
                return token.FloatValue;
            case QbTokenType.String or QbTokenType.LocalString:
                return token.StringValue;
            case QbTokenType.Pair:
                return new Vector2(token.FloatX, token.FloatY);
            case QbTokenType.Vector:
                return new Vector3(token.FloatX, token.FloatY, token.FloatZ);
            default:
                throw Bad($"The word '{token.Type}' is not known here.");
        }
    }

    private static bool Truth(object? value) => value switch
    {
        bool answer => answer,
        int number => number != 0,
        float number => number != 0,
        _ => false
    };

    private static float? Number(object? value) => value switch
    {
        int number => number,
        float number => number,
        _ => null
    };

    private QbToken Take(QbTokenType type)
    {
        if (AtEnd || Current.Type != type)
        {
            throw Bad($"'{type}' is missing.");
        }

        return tokens.Span[_at++];
    }

    private void End()
    {
        if (!AtEnd)
        {
            throw Bad($"The word '{Current.Type}' is left over.");
        }
    }

    private InvalidDataException Bad(string detail) => script.Source.Bad($"A script line cannot be run. {detail}");
}
