// SPDX-License-Identifier: 0BSD

using System.Globalization;
using System.Text;
using static NeversoftMultitool.Core.Formats.Qb.QbTokenType;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Writes the tokens of a script as text, with one line for every line of the script.</summary>
/// <param name="file">The script.</param>
internal sealed class QbScriptWriter(QbFile file)
{
    private static readonly Dictionary<QbTokenType, string> Operators = new()
    {
        [QbTokenType.Equals] = " = ",
        [SameAs] = " == ",
        [Dot] = ".",
        [Comma] = ", ",
        [Minus] = " - ",
        [Add] = " + ",
        [Divide] = " / ",
        [Multiply] = " * ",
        [LessThan] = " < ",
        [LessThanEqual] = " <= ",
        [GreaterThan] = " > ",
        [GreaterThanEqual] = " >= ",
        [Or] = " | ",
        [And] = " & ",
        [Xor] = " ^ ",
        [ShiftLeft] = " << ",
        [ShiftRight] = " >> ",
        [KeywordAnd] = " AND ",
        [KeywordOr] = " OR ",
        [Colon] = ":",
        [CloseParenth] = ")"
    };

    // A block's lines stand one step further to the right. Some words end one block and begin the next.
    private static readonly Dictionary<QbTokenType, (string Word, bool Ends, bool Begins)> Blocks = new()
    {
        [KeywordScript] = ("script", false, true),
        [KeywordEndScript] = ("endscript", true, false),
        [KeywordIf] = ("if", false, true),
        [KeywordElse] = ("else", true, true),
        [KeywordElseIf] = ("elseif", true, true),
        [KeywordEndIf] = ("endif", true, false),
        [KeywordBegin] = ("begin", false, true),
        [KeywordRepeat] = ("repeat", true, false),
        [KeywordSwitch] = ("switch", false, true),
        [KeywordCase] = ("case", true, true),
        [KeywordDefault] = ("default", true, true),
        [KeywordEndSwitch] = ("endswitch", true, false)
    };

    private readonly StringBuilder _text = new();

    // Whether an open bracket moves the lines in it to the right. Several that open on one line move them once.
    private readonly Stack<bool> _brackets = new();
    private int _blocks;
    private bool _hasOpened;

    private bool IsAtLineStart => _text.Length == 0 || _text[^1] == '\n';

    /// <summary>Writes a range of the file's tokens.</summary>
    /// <param name="start">The first token.</param>
    /// <param name="end">The token after the last one.</param>
    internal string Write(int start, int end)
    {
        var tokens = file.Tokens;
        end = Math.Min(end, tokens.Count);
        var choices = new QbRandomChoices(tokens, start, end);
        for (var i = start; i < end; i++)
        {
            var token = tokens[i];
            WriteMark(choices.Before(i));

            // A sectioned file's scripts follow each other without a line end between them.
            if (i > 0 && _text.Length > 0 && tokens[i - 1].Type == KeywordEndScript &&
                token.Type is not (EndOfLine or EndOfLineNumber or EndOfFile))
            {
                EndLine();
            }

            if (token.RandomItemCount > 0)
            {
                WriteRandom(token, choices.Knows(i));
            }
            else
            {
                WriteToken(token, i > start && tokens[i - 1].Type == Arg);
            }
        }

        if (end > start && end < tokens.Count)
        {
            WriteMark(choices.Before(end) with { Weight = 0 });
        }

        return _text.ToString();
    }

    private void WriteToken(QbToken token, bool isArgument)
    {
        if (Operators.TryGetValue(token.Type, out var between))
        {
            StartLine();
            _text.Append(between);
            return;
        }

        if (Blocks.TryGetValue(token.Type, out var block))
        {
            _blocks = Math.Max(0, _blocks - (block.Ends ? 1 : 0));
            WriteWord(block.Word);
            _blocks += block.Begins ? 1 : 0;
            return;
        }

        switch (token.Type)
        {
            case EndOfFile or ChecksumName or Jump or DebugInfo:
                break;
            case EndOfLine or EndOfLineNumber:
                EndLine();
                break;
            case Name or QbTokenType.Enum or RuntimeCFunction or RuntimeMemberFunction:
                WriteWord(file.ResolveName(token.NameChecksum) + (isArgument ? ">" : string.Empty));
                break;
            case StartStruct:
                Open("{ ");
                break;
            case EndStruct:
                Close(" }");
                break;
            case StartArray:
                Open("[ ");
                break;
            case EndArray:
                Close(" ]");
                break;
            default:
                WriteWord(Spell(token));
                break;
        }
    }

    private static string Spell(QbToken token) => token.Type switch
    {
        Arg => "<",
        OpenParenth => "(",
        Integer => token.IntValue.ToString(CultureInfo.InvariantCulture),
        HexInteger => $"0x{token.HexValue:X8}",
        Float => Number(token.FloatValue),
        QbTokenType.String => $"\"{Escape(token.StringValue)}\"",
        LocalString => $"'{Escape(token.StringValue).Replace("'", "\\'", StringComparison.Ordinal)}'",
        QbTokenType.Vector => $"({Number(token.FloatX)}, {Number(token.FloatY)}, {Number(token.FloatZ)})",
        Pair => $"({Number(token.FloatX)}, {Number(token.FloatY)})",
        KeywordReturn => "return",
        KeywordBreak => "break",
        KeywordAllArgs => "<...>",
        KeywordNot => "NOT",
        KeywordRandomRange or KeywordRandomRange2 => "RandomRange",
        _ => $"[{QbTokenInfo.GetTokenName(token.Type)}]"
    };

    // The game's own scripts have an @ before every choice, and its weight when it is not 1.
    private void WriteRandom(QbToken token, bool hasChoices)
    {
        var word = token.Type switch
        {
            KeywordRandom2 => "Random2",
            KeywordRandomNoRepeat => "RandomNoRepeat",
            KeywordRandomPermute => "RandomPermute",
            _ => "Random"
        };
        if (hasChoices)
        {
            Open(word + "(");
        }
        else
        {
            WriteWord($"{word}({token.RandomItemCount.ToString(CultureInfo.InvariantCulture)})");
        }
    }

    private void WriteMark(QbRandomChoices.Mark mark)
    {
        for (var i = 0; i < mark.Ends; i++)
        {
            Close(")");
        }

        if (mark.Weight > 0)
        {
            WriteWord(mark.Weight == 1 ? "@" : $"@*{mark.Weight.ToString(CultureInfo.InvariantCulture)}");
        }
    }

    private void Open(string bracket)
    {
        WriteWord(bracket);
        _brackets.Push(!_hasOpened);
        _hasOpened = true;
    }

    private void Close(string bracket)
    {
        if (_brackets.TryPop(out var hasMoved) && hasMoved)
        {
            _hasOpened = false;
        }

        if (IsAtLineStart || _text[^1] == ' ')
        {
            bracket = bracket.TrimStart();
        }

        StartLine();
        _text.Append(bracket);
    }

    private void WriteWord(string word)
    {
        if (IsAtLineStart)
        {
            StartLine();
        }
        else if (_text[^1] is not (' ' or '(' or '<' or '.' or ':'))
        {
            _text.Append(' ');
        }

        _text.Append(word);
    }

    private void StartLine()
    {
        if (IsAtLineStart)
        {
            _text.Append('\t', _blocks + _brackets.Count(static moves => moves));
        }
    }

    private void EndLine()
    {
        var length = _text.Length;
        while (length > 0 && _text[length - 1] is ' ' or '\t')
        {
            length--;
        }

        _text.Length = length;
        _text.AppendLine();
        _hasOpened = false;
    }

    private static string Number(float value) => value.ToString("G", CultureInfo.InvariantCulture);

    private static string Escape(string? text) => (text ?? string.Empty)
        .Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal);
}
