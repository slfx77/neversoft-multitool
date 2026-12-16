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
    private const int Logic = 2;
    private const int Comparison = 3;

    private readonly QbScriptValues _values = new(runner.Global);
    private int _at;
    private int _brackets;

    internal QbTokenType First => tokens.Span[0].Type;

    private bool AtEnd => _at >= tokens.Length;

    private QbToken Current => tokens.Span[_at];

    /// <summary>Performs a line that is an assignment or a call.</summary>
    internal void Perform()
    {
        // A variable that stands first gets a value, or holds the name of what is called.
        var isVariable = First == QbTokenType.Arg;
        _at = isVariable ? 1 : 0;
        var name = Take(QbTokenType.Name).NameChecksum;
        if (Accept(QbTokenType.Equals))
        {
            if (Expression(allowCall: false) is { } value)
            {
                locals.Set(name, value);
            }
        }
        else if (Accept(QbTokenType.Colon))
        {
            // A command for another object changes nothing for the one that runs the script.
            return;
        }
        else if (!isVariable)
        {
            runner.Call(name, Arguments(), locals, script);
        }
        else if (locals.Value(name) is uint called)
        {
            runner.Call(called, Arguments(), locals, script);
        }
        else
        {
            throw Bad("A variable names nothing to call.");
        }

        End();
    }

    /// <summary>The answer of the condition after the first word.</summary>
    internal bool Condition()
    {
        _at = 1;
        var answer = Truth(Expression(allowCall: true));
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

    /// <summary>The parameters after the first word.</summary>
    internal QbScriptParameters Rest()
    {
        _at = 1;
        var rest = Arguments();
        End();
        return rest;
    }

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
                // A structure without a name gives its fields, whether it is written there or only named.
                var unnamed = Operand(allowCall: false);
                if (_values.Fields(unnamed) is { } fields)
                {
                    arguments.Append(fields);
                }
                else if (unnamed is not null)
                {
                    arguments.Add(unnamed);
                }

                break;
        }
    }

    private object? Expression(bool allowCall, int weakest = 1)
    {
        var value = Operand(allowCall);
        while (!AtEnd && Strength(Current.Type) is var strength && strength >= weakest)
        {
            var operation = Current.Type;
            _at++;
            // What a value is compared with is a value too.
            value = Combine(operation, value, Expression(allowCall && strength <= Logic, strength + 1));
        }

        return value;
    }

    private static int Strength(QbTokenType operation) => operation switch
    {
        QbTokenType.Or or QbTokenType.KeywordOr => 1,
        QbTokenType.And or QbTokenType.KeywordAnd => Logic,
        QbTokenType.Equals or QbTokenType.LessThan or QbTokenType.LessThanEqual or QbTokenType.GreaterThan
            or QbTokenType.GreaterThanEqual => Comparison,
        QbTokenType.Add or QbTokenType.Minus => 4,
        QbTokenType.Multiply or QbTokenType.Divide => 5,
        _ => 0
    };

    private object? Combine(QbTokenType operation, object? value, object? other) => operation switch
    {
        QbTokenType.Equals => Equals(value, other) || (Number(value) is { } left && left == Number(other)),
        QbTokenType.Or or QbTokenType.KeywordOr => Truth(value) | Truth(other),
        QbTokenType.And or QbTokenType.KeywordAnd => Truth(value) & Truth(other),
        QbTokenType.LessThan => Number(value) < Number(other),
        QbTokenType.LessThanEqual => Number(value) <= Number(other),
        QbTokenType.GreaterThan => Number(value) > Number(other),
        QbTokenType.GreaterThanEqual => Number(value) >= Number(other),
        _ => (operation, value, other) switch
        {
            (QbTokenType.Add, int a, int b) => a + b,
            (QbTokenType.Minus, int a, int b) => a - b,
            (QbTokenType.Multiply, int a, int b) => a * b,
            (QbTokenType.Add, _, _) when Number(value) is { } a && Number(other) is { } b => a + b,
            (QbTokenType.Minus, _, _) when Number(value) is { } a && Number(other) is { } b => a - b,
            (QbTokenType.Multiply, _, _) when Number(value) is { } a && Number(other) is { } b => a * b,
            (QbTokenType.Divide, _, _) when Number(value) is { } a && Number(other) is { } b and not 0 => a / b,
            _ => throw Bad($"The operation '{operation}' has no values it can work with.")
        }
    };

    private object? Operand(bool allowCall)
    {
        var value = Plain(allowCall);
        if (allowCall && Accept(QbTokenType.Colon))
        {
            // What another object would answer is not known.
            Take(QbTokenType.Name);
            Arguments();
            return false;
        }

        while (_brackets > 0 && !AtEnd)
        {
            if (Accept(QbTokenType.Dot))
            {
                var name = Accept(QbTokenType.Arg) ? locals.Value(Take(QbTokenType.Name).NameChecksum) as uint? : Take(QbTokenType.Name).NameChecksum;
                value = name is { } field ? _values.Fields(value)?.Value(field) : null;
            }
            else if (Accept(QbTokenType.StartArray))
            {
                value = Number(Operand(allowCall: false)) is { } index ? _values.Items(value)?.ElementAtOrDefault((int)index) : null;
                Take(QbTokenType.EndArray);
            }
            else
            {
                break;
            }
        }

        return value;
    }

    private object? Plain(bool allowCall)
    {
        var token = Current;
        _at++;
        switch (token.Type)
        {
            case QbTokenType.KeywordNot:
                return !Truth(Operand(allowCall));
            case QbTokenType.OpenParenth:
                _brackets++;
                var value = Expression(allowCall);
                _brackets--;
                Take(QbTokenType.CloseParenth);
                return value;
            case QbTokenType.StartStruct:
                var fields = Arguments();
                Take(QbTokenType.EndStruct);
                return fields;
            case QbTokenType.StartArray:
                var items = new QbStructBuffer.Array();
                while (!Accept(QbTokenType.EndArray))
                {
                    items.Elements.Add(Operand(allowCall: false));
                }

                return items;
            case QbTokenType.Arg:
                return locals.Value(Take(QbTokenType.Name).NameChecksum);
            case QbTokenType.KeywordAllArgs:
                var all = new QbScriptParameters();
                all.Append(locals);
                return all;
            case QbTokenType.Name when allowCall && !Precedes(QbTokenType.Colon) && runner.Knows(token.NameChecksum):
                return runner.Call(token.NameChecksum, Arguments(), locals, script);
            case QbTokenType.Name:
                return _brackets > 0 ? _values.Plain(token.NameChecksum) : token.NameChecksum;
            case QbTokenType.KeywordRandomRange or QbTokenType.KeywordRandomRange2:
                return InRange(Take(QbTokenType.Pair));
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

    // Two whole numbers give a whole number.
    private object InRange(QbToken range)
    {
        var (from, to) = (range.FloatX, range.FloatY);
        if (float.IsInteger(from) && float.IsInteger(to))
        {
            return (int)from + (int)((to - from + 1) * runner.Draw());
        }

        return from + ((to - from) * runner.Draw());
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

    private bool Precedes(QbTokenType type) => !AtEnd && Current.Type == type;

    private bool Accept(QbTokenType type)
    {
        if (!Precedes(type))
        {
            return false;
        }

        _at++;
        return true;
    }

    private QbToken Take(QbTokenType type)
    {
        if (!Precedes(type))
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
